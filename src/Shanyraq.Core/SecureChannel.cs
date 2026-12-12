using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shanyraq.Core;

/// <summary>
/// Teacher's long-term ECDsa P-256 key. Students pin its public key (see <see cref="TeacherTrust"/>).
/// Stored as PKCS#8 in %LOCALAPPDATA%\Shanyraq\teacher.key, DPAPI (CurrentUser) protected on Windows.
/// </summary>
public sealed class TeacherIdentity
{
    private readonly ECDsa _key;

    public TeacherIdentity(ECDsa key, string name)
    {
        if (key.KeySize != 256) throw new ArgumentException("P-256 key expected", nameof(key));
        _key = key;
        Name = name;
        PublicKey = key.ExportSubjectPublicKeyInfo();
        PublicKeyBase64 = Convert.ToBase64String(PublicKey);
        Fingerprint = TeacherTrust.FingerprintOf(PublicKey);
    }

    /// <summary>Teacher PC name sent in the proof (shown to students).</summary>
    public string Name { get; }
    /// <summary>SubjectPublicKeyInfo (DER).</summary>
    public byte[] PublicKey { get; }
    public string PublicKeyBase64 { get; }
    /// <summary>First 16 hex chars of SHA-256(SPKI), see <see cref="TeacherTrust.Grouped"/> for display.</summary>
    public string Fingerprint { get; }

    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shanyraq", "teacher.key");

    /// <summary>A fresh key that is never stored (tests, demo).</summary>
    public static TeacherIdentity CreateEphemeral(string name = "TEST") => new(ECDsa.Create(ECCurve.NamedCurves.nistP256), name);

    private static readonly object Gate = new();
    private static TeacherIdentity? _current;

    /// <summary>The identity used when none is given: loaded or created at <see cref="DefaultPath"/> on first use. Settable for tests.</summary>
    public static TeacherIdentity Current
    {
        get { lock (Gate) return _current ??= LoadOrCreate(DefaultPath); }
        set { lock (Gate) _current = value; }
    }

    /// <summary>Reads the key file, or creates a new key and writes it (unreadable file: replaced).</summary>
    public static TeacherIdentity LoadOrCreate(string path, string? name = null)
    {
        name ??= Environment.MachineName;
        try
        {
            if (File.Exists(path))
            {
                var key = ECDsa.Create();
                key.ImportPkcs8PrivateKey(Unprotect(File.ReadAllBytes(path)), out _);
                if (key.KeySize == 256) return new TeacherIdentity(key, name);
            }
        }
        catch (CryptographicException) { }
        catch (IOException) { }
        var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, Protect(fresh.ExportPkcs8PrivateKey()));
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (CryptographicException) { }
        return new TeacherIdentity(fresh, name);
    }

    private static byte[] Protect(byte[] data) =>
        OperatingSystem.IsWindows() ? ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser) : data;

    private static byte[] Unprotect(byte[] data) =>
        OperatingSystem.IsWindows() ? ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser) : data;

    private static readonly byte[] Entropy = "shanyraq teacher key"u8.ToArray();

    /// <summary>ECDsa P-256 / SHA-256 signature in IEEE P1363 form (r || s).</summary>
    public byte[] Sign(byte[] data) => _key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
}

/// <summary>A teacher key presented in a handshake and verified against the session (Fp = <see cref="TeacherTrust.FingerprintOf"/>).</summary>
public sealed record TeacherProof(string Pk, string Fp, string Name);

/// <summary>
/// Version 2 transport (PROTOCOL.md, "Version 2"): ephemeral ECDH P-256 handshake, HKDF-SHA256 keys per direction,
/// AES-256-GCM records, and a signed proof of the teacher's long-term key. The old protocol runs unchanged on top.
/// </summary>
public sealed class SecureChannel : Stream
{
    public const int Version = 2;
    /// <summary>Capability advertised in "here": the agent speaks (and requires) the encrypted channel.</summary>
    public const string Cap = "enc";
    public const int MaxRecord = 1 << 20;
    public const int WriteChunk = 64 * 1024;
    private const int TagSize = 16;
    private const int MaxHelloBytes = 1024;

    private readonly Stream _inner;
    private readonly AesGcm _send, _recv;
    private ulong _sendCounter, _recvCounter;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private byte[] _plain = [];
    private int _plainPos;
    private bool _eof, _broken;

    /// <summary>The verified teacher on the other side (null when this side is the teacher).</summary>
    public TeacherProof? Teacher { get; private set; }

    private SecureChannel(Stream inner, byte[] sendKey, byte[] recvKey)
    {
        _inner = inner;
        _send = new AesGcm(sendKey, TagSize);
        _recv = new AesGcm(recvKey, TagSize);
    }

    /// <summary>True for a first line {"v":2,...} (the client hello of this channel).</summary>
    public static bool IsHello(byte[] line)
    {
        try { return JsonNode.Parse(line) is JsonObject o && Json.Int(o["v"], 0) == Version && o["epk"] is not null; }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// Client side: sends the hello, reads the server's, derives keys. <paramref name="self"/> is set when this side is
    /// the teacher (it then sends its proof); otherwise the server must be a teacher and its proof is read and verified.
    /// </summary>
    public static async Task<SecureChannel> ConnectAsync(Stream inner, TeacherIdentity? self, CancellationToken ct = default)
    {
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var mine = Convert.ToBase64String(ecdh.ExportSubjectPublicKeyInfo());
        await inner.WriteAsync(Hello(mine), ct).ConfigureAwait(false);
        var line = await ReadLineAsync(inner, ct).ConfigureAwait(false) ?? throw new IOException("handshake: no reply");
        var theirs = ParseHello(line);
        var ch = Derive(inner, ecdh, mine, theirs, client: true);
        await ch.FinishAsync(self, mine, theirs, ct).ConfigureAwait(false);
        return ch;
    }

    /// <summary>
    /// Server side, given the client's hello line already read from <paramref name="inner"/> (see <see cref="IsHello"/>).
    /// </summary>
    public static async Task<SecureChannel> AcceptAsync(Stream inner, byte[] helloLine, TeacherIdentity? self, CancellationToken ct = default)
    {
        var theirs = ParseHello(helloLine);
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var mine = Convert.ToBase64String(ecdh.ExportSubjectPublicKeyInfo());
        await inner.WriteAsync(Hello(mine), ct).ConfigureAwait(false);
        var ch = Derive(inner, ecdh, theirs, mine, client: false);
        await ch.FinishAsync(self, theirs, mine, ct).ConfigureAwait(false);
        return ch;
    }

    private static byte[] Hello(string epk) => Frames.Header(new JsonObject { ["v"] = Version, ["epk"] = epk });

    private static string ParseHello(byte[] line)
    {
        JsonObject? o;
        try { o = JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { o = null; }
        if (o is null || Json.Int(o["v"], 0) != Version || Json.Str(o["epk"]).Length is 0 or > 512) throw new IOException("handshake: bad hello");
        return Json.Str(o["epk"]);
    }

    private static SecureChannel Derive(Stream inner, ECDiffieHellman mine, string clientEpk, string serverEpk, bool client)
    {
        byte[] secret;
        try
        {
            using var peer = ECDiffieHellman.Create();
            peer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(client ? serverEpk : clientEpk), out _);
            if (peer.KeySize != 256) throw new IOException("handshake: P-256 key expected");
            secret = mine.DeriveRawSecretAgreement(peer.PublicKey);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { throw new IOException("handshake: bad key", ex); }
        var salt = SHA256.HashData([.. Encoding.ASCII.GetBytes(clientEpk), .. Encoding.ASCII.GetBytes(serverEpk)]);
        var c2s = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, salt, "shanyraq2 c2s"u8.ToArray());
        var s2c = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, salt, "shanyraq2 s2c"u8.ToArray());
        CryptographicOperations.ZeroMemory(secret);
        return client ? new SecureChannel(inner, c2s, s2c) : new SecureChannel(inner, s2c, c2s);
    }

    /// <summary>The message the teacher signs: binds its key to both ephemeral keys of this session.</summary>
    public static byte[] ProofMessage(string clientEpk, string serverEpk) => Encoding.UTF8.GetBytes("shanyraq2-teacher|" + clientEpk + "|" + serverEpk);

    private async Task FinishAsync(TeacherIdentity? self, string clientEpk, string serverEpk, CancellationToken ct)
    {
        if (self is not null)
        {
            var proof = new JsonObject
            {
                ["tpk"] = self.PublicKeyBase64,
                ["tsig"] = Convert.ToBase64String(self.Sign(ProofMessage(clientEpk, serverEpk))),
                ["name"] = self.Name,
            };
            await WriteRecordAsync(Json.Utf8(proof), ct).ConfigureAwait(false);
            return;
        }
        var data = await ReadRecordAsync(ct).ConfigureAwait(false) ?? throw new IOException("handshake: no teacher proof");
        Teacher = VerifyProof(data, clientEpk, serverEpk) ?? throw new IOException("handshake: teacher proof rejected");
    }

    /// <summary>Checks a proof record; null if the key or signature is invalid.</summary>
    public static TeacherProof? VerifyProof(byte[] json, string clientEpk, string serverEpk)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            var spki = Convert.FromBase64String(Json.Str(o["tpk"]));
            var sig = Convert.FromBase64String(Json.Str(o["tsig"]));
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(spki, out var read);
            if (read != spki.Length || key.KeySize != 256) return null;
            if (!key.VerifyData(ProofMessage(clientEpk, serverEpk), sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return null;
            var name = Json.Str(o["name"]);
            return new TeacherProof(Convert.ToBase64String(spki), TeacherTrust.FingerprintOf(spki), name.Length > 64 ? name[..64] : name);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException) { return null; }
    }

    /// <summary>Reads a "\n"-terminated line byte by byte (handshake only, so nothing past it is consumed).</summary>
    private static async Task<byte[]?> ReadLineAsync(Stream s, CancellationToken ct)
    {
        var buf = new List<byte>(256);
        var one = new byte[1];
        while (buf.Count < MaxHelloBytes)
        {
            if (await s.ReadAsync(one, ct).ConfigureAwait(false) == 0) return null;
            if (one[0] == '\n') return [.. buf];
            buf.Add(one[0]);
        }
        return null;
    }

    // ------------------------------------------------------------------ records
    private static void Nonce(Span<byte> nonce, ulong counter)
    {
        nonce[..4].Clear();
        BinaryPrimitives.WriteUInt64BigEndian(nonce[4..], counter);
    }

    private async Task WriteRecordAsync(ReadOnlyMemory<byte> plain, CancellationToken ct)
    {
        if (_broken) throw new IOException("secure channel closed");
        if (_sendCounter == ulong.MaxValue) { _broken = true; throw new IOException("record counter exhausted"); }
        var rec = new byte[4 + plain.Length + TagSize];
        BinaryPrimitives.WriteInt32BigEndian(rec, plain.Length);
        Span<byte> nonce = stackalloc byte[12];
        Nonce(nonce, _sendCounter++);
        _send.Encrypt(nonce, plain.Span, rec.AsSpan(4, plain.Length), rec.AsSpan(4 + plain.Length, TagSize), rec.AsSpan(0, 4));
        await _inner.WriteAsync(rec, ct).ConfigureAwait(false);
    }

    /// <summary>Next record's plaintext; null on a clean end of stream (at a record boundary).</summary>
    private async Task<byte[]?> ReadRecordAsync(CancellationToken ct)
    {
        if (_broken) throw new IOException("secure channel closed");
        var head = new byte[4];
        var got = await FillAsync(head, ct).ConfigureAwait(false);
        if (got == 0) return null;
        if (got < 4) throw Fail("truncated record");
        var len = BinaryPrimitives.ReadInt32BigEndian(head);
        if (len < 0 || len > MaxRecord) throw Fail("record too large");
        if (_recvCounter == ulong.MaxValue) throw Fail("record counter exhausted");
        var body = new byte[len + TagSize];
        if (await FillAsync(body, ct).ConfigureAwait(false) < body.Length) throw Fail("truncated record");
        var plain = new byte[len];
        Span<byte> nonce = stackalloc byte[12];
        Nonce(nonce, _recvCounter++);
        try { _recv.Decrypt(nonce, body.AsSpan(0, len), body.AsSpan(len, TagSize), plain, head); }
        catch (CryptographicException) { throw Fail("record authentication failed"); }
        return plain;
    }

    private IOException Fail(string why)
    {
        _broken = true;
        try { _inner.Dispose(); } catch { }
        return new IOException(why);
    }

    private async Task<int> FillAsync(Memory<byte> buf, CancellationToken ct)
    {
        var got = 0;
        while (got < buf.Length)
        {
            var n = await _inner.ReadAsync(buf[got..], ct).ConfigureAwait(false);
            if (n == 0) break;
            got += n;
        }
        return got;
    }

    // ------------------------------------------------------------------ Stream
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Flush() => _inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => _inner.FlushAsync(ct);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (buffer.Length == 0) return 0;
        while (_plainPos >= _plain.Length)
        {
            if (_eof) return 0;
            var rec = await ReadRecordAsync(ct).ConfigureAwait(false);
            if (rec is null) { _eof = true; return 0; }
            (_plain, _plainPos) = (rec, 0);
        }
        var n = Math.Min(buffer.Length, _plain.Length - _plainPos);
        _plain.AsMemory(_plainPos, n).CopyTo(buffer);
        _plainPos += n;
        return n;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var i = 0; i < buffer.Length; i += WriteChunk)
                await WriteRecordAsync(buffer.Slice(i, Math.Min(WriteChunk, buffer.Length - i)), ct).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _send.Dispose();
            _recv.Dispose();
            _inner.Dispose();
            _writeLock.Dispose();
        }
        base.Dispose(disposing);
    }
}
