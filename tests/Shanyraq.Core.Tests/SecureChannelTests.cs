using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Shanyraq.Core;

namespace Shanyraq.Core.Tests;

internal static class TestSetup
{
    /// <summary>Tests never touch %LOCALAPPDATA%\Shanyraq\teacher.key.</summary>
    [ModuleInitializer]
    internal static void Init() => TeacherIdentity.Current = TeacherIdentity.CreateEphemeral("TEST-DEFAULT");
}

/// <summary>Version 2 transport: handshake, records, teacher proof.</summary>
public class SecureChannelTests
{
    /// <summary>Wraps a stream; once <see cref="Flip"/> is set, the last byte of every write is inverted.</summary>
    private sealed class TamperStream(Stream inner) : Stream
    {
        public bool Flip;
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => inner.ReadAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().Wait();
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            if (!Flip || buffer.Length == 0) return inner.WriteAsync(buffer, ct);
            var copy = buffer.ToArray();
            copy[^1] ^= 0xFF;
            return inner.WriteAsync(copy, ct);
        }
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>Loopback pair: client = teacher (sends proof), server = student (verifies it).</summary>
    private static async Task<(SecureChannel Teacher, SecureChannel Student, TamperStream Wire, Action Cleanup)> PairAsync(TeacherIdentity id)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)l.LocalEndpoint).Port);
        var s = await l.AcceptTcpClientAsync();
        l.Stop();
        var wire = new TamperStream(c.GetStream());
        var accept = Task.Run(async () =>
        {
            var reader = new FrameReader(s.GetStream());
            var hello = (await reader.ReadLineAsync())!;
            Assert.True(SecureChannel.IsHello(hello));
            return await SecureChannel.AcceptAsync(s.GetStream(), hello, null);
        });
        var teacher = await SecureChannel.ConnectAsync(wire, id);
        var student = await accept;
        return (teacher, student, wire, () => { c.Dispose(); s.Dispose(); });
    }

    [Fact]
    public async Task Handshake_round_trip_both_directions_and_large_writes()
    {
        var id = TeacherIdentity.CreateEphemeral("ROOM-214");
        var (t, st, _, cleanup) = await PairAsync(id);
        try
        {
            Assert.Null(t.Teacher);
            Assert.Equal((id.PublicKeyBase64, id.Fingerprint, "ROOM-214"), (st.Teacher!.Pk, st.Teacher.Fp, st.Teacher.Name));
            Assert.Equal(16, id.Fingerprint.Length);
            Assert.Matches("^[0-9A-F]{4} [0-9A-F]{4} [0-9A-F]{4} [0-9A-F]{4}$", TeacherTrust.Grouped(id.Fingerprint));

            var big = RandomNumberGenerator.GetBytes(300_000); // several 64 KiB records
            var send = t.WriteAsync(big).AsTask();
            var got = new byte[big.Length];
            Assert.Equal(big.Length, await new FrameReader(st).ReadExactAsync(got));
            await send;
            Assert.Equal(big, got);

            await st.WriteAsync("OK 5\nhello"u8.ToArray());
            var r = new FrameReader(t);
            Assert.Equal("OK 5", Encoding.ASCII.GetString((await r.ReadLineAsync())!));
            var five = new byte[5];
            Assert.Equal(5, await r.ReadExactAsync(five));
            Assert.Equal("hello", Encoding.ASCII.GetString(five));
        }
        finally { cleanup(); }
    }

    [Fact]
    public async Task Tampered_record_is_rejected()
    {
        var (t, st, wire, cleanup) = await PairAsync(TeacherIdentity.CreateEphemeral());
        try
        {
            wire.Flip = true;
            await t.WriteAsync("{\"cmd\":\"lock\"}\n"u8.ToArray());
            await Assert.ThrowsAsync<IOException>(async () => await new FrameReader(st).ReadExactAsync(new byte[16]));
        }
        finally { cleanup(); }
    }

    [Fact]
    public void Proof_with_a_substituted_key_is_rejected()
    {
        var real = TeacherIdentity.CreateEphemeral("A");
        var other = TeacherIdentity.CreateEphemeral("B");
        var msg = SecureChannel.ProofMessage("cepk", "sepk");
        byte[] Proof(string tpk, byte[] sig) => Encoding.UTF8.GetBytes(new JsonObject { ["tpk"] = tpk, ["tsig"] = Convert.ToBase64String(sig), ["name"] = "A" }.ToJsonString());

        Assert.NotNull(SecureChannel.VerifyProof(Proof(real.PublicKeyBase64, real.Sign(msg)), "cepk", "sepk"));
        Assert.Null(SecureChannel.VerifyProof(Proof(other.PublicKeyBase64, real.Sign(msg)), "cepk", "sepk"));  // key swapped
        Assert.Null(SecureChannel.VerifyProof(Proof(real.PublicKeyBase64, real.Sign(msg)), "cepk", "other")); // another session
        Assert.Null(SecureChannel.VerifyProof("{\"tpk\":\"!!\",\"tsig\":\"\"}"u8.ToArray(), "cepk", "sepk"));
    }

    [Fact]
    public void Plaintext_header_is_not_a_hello()
    {
        var h = new TeacherClient("214", "secret").Header("lock");
        Assert.False(SecureChannel.IsHello(h[..^1]));
        Assert.True(SecureChannel.IsHello("{\"v\":2,\"epk\":\"x\"}"u8.ToArray()));
    }

    [Fact]
    public void Identity_survives_reload()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "teacher.key");
        var a = TeacherIdentity.LoadOrCreate(path, "PC");
        var b = TeacherIdentity.LoadOrCreate(path, "PC");
        Assert.Equal(a.PublicKeyBase64, b.PublicKeyBase64);
        Assert.DoesNotContain("PRIVATE", File.ReadAllText(path));
    }
}

/// <summary>Teacher pinning and encrypted commands/chat between TeacherClient, StudentServer and ChatListener.</summary>
public class PinningTests
{
    private sealed class Host : IStudentHost
    {
        public readonly List<string> Messages = [];
        public readonly List<(string Fp, string Name)> PendingSeen = [];
        public string Cabinet => "214";
        public string Password => "secret";
        public int Pc => 4;
        public bool PolicyActive => false;
        public string SaveDirectory => Path.GetTempPath();
        public string ActiveWindowTitle() => "";
        public void FileReceived(string path) { }
        public Task<byte[]> CaptureScreenAsync(bool small, int width, int quality) => Task.FromResult(Array.Empty<byte>());
        public IReadOnlyList<AppInfo> ListApps() => [];
        public int Kill(IReadOnlyList<int> pids, IReadOnlyList<string> names) => 0;
        public void SetPolicy(bool on, List<string> ban) { }
        public void ShowMessage(string text) { lock (Messages) Messages.Add(text); }
        public int Input(JsonArray events) => 0;
        public void Power(string cmd) { }
        public void TeacherPending(string fingerprint, string name) { lock (PendingSeen) PendingSeen.Add((fingerprint, name)); }
    }

    private static TeacherClient Teacher(StudentServer s, TeacherIdentity id) => new("214", "secret", s.TcpPort, s.UdpPort) { Identity = id };

    [Fact]
    public async Task First_teacher_is_pinned_unknown_one_waits_until_allowed()
    {
        var host = new Host();
        await using var server = new StudentServer(host, 0, 0);
        server.Start();
        var a = TeacherIdentity.CreateEphemeral("A-PC");
        var b = TeacherIdentity.CreateEphemeral("B-PC");

        var here = Assert.Single(await Teacher(server, a).ScanAsync(TimeSpan.FromSeconds(0.4), IPAddress.Loopback));
        Assert.True(here.CanEncrypt);
        Assert.Equal(Wire.Version, here.Version);

        // wrong password: refused, nothing pinned
        Assert.False(await new TeacherClient("214", "wrong", server.TcpPort, server.UdpPort) { Identity = a }.MessageAsync("127.0.0.1", "x"));
        Assert.Empty(server.Trust.Trusted);

        // trust on first use
        Assert.True(await Teacher(server, a).MessageAsync("127.0.0.1", "бірінші"));
        Assert.Equal(a.PublicKeyBase64, Assert.Single(server.Trust.Trusted).Pk);

        // a second teacher with the right password is refused and becomes pending
        var tb = Teacher(server, b);
        var waiting = new List<string>();
        tb.AwaitingApproval += ip => waiting.Add(ip);
        Assert.False(await tb.MessageAsync("127.0.0.1", "екінші"));
        Assert.False(await tb.SendCommandAsync("127.0.0.1", "lock"));
        Assert.Equal(["127.0.0.1", "127.0.0.1"], waiting);
        Assert.Equal((b.Fingerprint, "B-PC"), (server.Trust.Pending!.Fp, server.Trust.Pending.Name));
        Assert.Equal((b.Fingerprint, "B-PC"), Assert.Single(host.PendingSeen)); // notified once
        Assert.Equal(["бірінші"], host.Messages);

        // allowing it on the student PC
        Assert.False(server.Trust.AllowPending(a.Fingerprint));
        Assert.True(server.Trust.AllowPending(b.Fingerprint));
        Assert.Null(server.Trust.Pending);
        Assert.True(await tb.MessageAsync("127.0.0.1", "екінші"));
        Assert.Equal(2, server.Trust.Trusted.Count);

        // removing A: it is no longer accepted
        Assert.True(server.Trust.Remove(a.PublicKeyBase64));
        Assert.False(await Teacher(server, a).MessageAsync("127.0.0.1", "үшінші"));
        Assert.Equal(a.Fingerprint, server.Trust.Pending!.Fp);
        Assert.Equal(["бірінші", "екінші"], host.Messages);
    }

    [Fact]
    public async Task Plaintext_connection_to_v2_student_is_dropped()
    {
        var host = new Host();
        await using var server = new StudentServer(host, 0, 0);
        server.Start();
        var c = new TeacherClient("214", "secret", server.TcpPort, server.UdpPort);
        using var raw = new TcpClient();
        await raw.ConnectAsync(IPAddress.Loopback, server.TcpPort);
        var ns = raw.GetStream();
        await ns.WriteAsync(c.Header("msg", new JsonObject { ["text"] = "plain" }));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Equal(0, await ns.ReadAsync(new byte[16], cts.Token)); // closed without an answer
        Assert.Empty(host.Messages);
        Assert.Empty(server.Trust.Trusted);
    }

    [Fact]
    public async Task V2_teacher_still_controls_a_v1_agent_in_plaintext()
    {
        var host = new Host();
        await using var server = new StudentServer(host, 0, 0) { Legacy = true };
        server.Start();
        var c = Teacher(server, TeacherIdentity.CreateEphemeral());
        var here = Assert.Single(await c.ScanAsync(TimeSpan.FromSeconds(0.4), IPAddress.Loopback));
        Assert.False(here.CanEncrypt);
        Assert.True(c.LegacyPeers.ContainsKey("127.0.0.1"));
        Assert.True(await c.MessageAsync("127.0.0.1", "ескі агент"));
        Assert.True(await c.SendCommandAsync("127.0.0.1", "lock"));
        Assert.Equal(["ескі агент"], host.Messages);

        // the v1 agent's plaintext chat push is still accepted by the v2 listener
        var incoming = new List<IncomingChat>();
        await using var listener = new ChatListener(() => ("214", "secret"), 0, TeacherIdentity.CreateEphemeral());
        listener.Received += m => { lock (incoming) incoming.Add(m); };
        listener.Start();
        c.ChatPort = listener.Port;
        await c.ScanAsync(TimeSpan.FromSeconds(0.3), IPAddress.Loopback);
        var sent = await server.SendChatAsync("ескі чат");
        Assert.True(server.Delivered(sent.Id));
        Assert.Equal("ескі чат", Assert.Single(incoming).Text);
    }

    [Fact]
    public async Task Chat_push_goes_encrypted_and_only_to_a_pinned_teacher()
    {
        var host = new Host();
        await using var server = new StudentServer(host, 0, 0);
        server.Start();
        var a = TeacherIdentity.CreateEphemeral("A");
        var incoming = new List<IncomingChat>();
        var listener = new ChatListener(() => ("214", "secret"), 0, a);
        listener.Received += m => { lock (incoming) incoming.Add(m); };
        listener.Start();
        var c = Teacher(server, a);
        c.ChatPort = listener.Port;
        await c.ScanAsync(TimeSpan.FromSeconds(0.4), IPAddress.Loopback);

        // nobody pinned yet: the line waits in the outbox
        var early = await server.SendChatAsync("ерте");
        Assert.False(server.Delivered(early.Id));

        Assert.True(await c.MessageAsync("127.0.0.1", "pin")); // pins A
        var line = await server.SendChatAsync("сәлем");
        Assert.True(server.Delivered(line.Id));
        Assert.Equal(["ерте", "сәлем"], incoming.Select(m => m.Text));

        // a listener proving another key with the right password gets nothing
        await listener.DisposeAsync();
        var rogueGot = new List<IncomingChat>();
        await using var rogue = new ChatListener(() => ("214", "secret"), 0, TeacherIdentity.CreateEphemeral("ROGUE"));
        rogue.Received += m => { lock (rogueGot) rogueGot.Add(m); };
        rogue.Start();
        c.ChatPort = rogue.Port;
        await c.ScanAsync(TimeSpan.FromSeconds(0.3), IPAddress.Loopback);
        var kept = await server.SendChatAsync("құпия");
        Assert.False(server.Delivered(kept.Id));
        Assert.Empty(rogueGot);
    }

    [Fact]
    public void Trust_is_saved_in_the_student_config()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "c.json");
        File.WriteAllText(path, "{\"student\": {\"cab\": \"214\", \"pc\": 3, \"pw\": \"p\"}}");
        var cfg = ShanyraqConfig.Load(path);
        var trust = cfg.LoadTrust();
        trust.Changed += cfg.SaveTrust;
        var a = TeacherIdentity.CreateEphemeral("A");
        var b = TeacherIdentity.CreateEphemeral("B");
        Assert.Equal(TrustResult.PinnedNow, trust.Admit(new TeacherProof(a.PublicKeyBase64, a.Fingerprint, "A")));
        Assert.Equal(TrustResult.Pending, trust.Admit(new TeacherProof(b.PublicKeyBase64, b.Fingerprint, "B")));
        Assert.Equal(TrustResult.StillPending, trust.Admit(new TeacherProof(b.PublicKeyBase64, b.Fingerprint, "B")));

        cfg.Update(_ => cfg.Student = new("214", 5, "p2")); // the settings dialog keeps the teachers
        var again = ShanyraqConfig.Load(path);
        Assert.Equal(new ShanyraqConfig.StudentSettings("214", 5, "p2"), again.Student);
        var loaded = again.LoadTrust();
        Assert.Equal(("A", a.Fingerprint), (loaded.Trusted.Single().Name, loaded.Trusted.Single().Fp));
        Assert.Equal(b.PublicKeyBase64, loaded.Pending!.Pk);
        Assert.Equal(TrustResult.Trusted, loaded.Admit(new TeacherProof(a.PublicKeyBase64, a.Fingerprint, "A")));
    }
}
