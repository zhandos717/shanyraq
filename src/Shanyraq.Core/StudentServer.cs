using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Shanyraq.Core;

/// <summary>Side effects of the student agent; the server only does protocol work.</summary>
public interface IStudentHost
{
    string Cabinet { get; }
    string Password { get; }
    int Pc { get; }
    bool PolicyActive { get; }
    string SaveDirectory { get; }
    string ActiveWindowTitle();
    void FileReceived(string path);
    /// <summary>JPEG bytes (empty if capture is impossible).</summary>
    Task<byte[]> CaptureScreenAsync(bool small, int width, int quality);
    IReadOnlyList<AppInfo> ListApps();
    int Kill(IReadOnlyList<int> pids, IReadOnlyList<string> names);
    void SetPolicy(bool on, List<string> ban);
    void ShowMessage(string text);
    int Input(JsonArray events);
    void Power(string cmd);
    void Log(string text) { }
    /// <summary>A chat line from the teacher (cmd "chat").</summary>
    void ChatReceived(ChatMessage message) { }
    /// <summary>File keeping unacknowledged student → teacher lines across restarts (null = memory only).</summary>
    string? OutboxPath => null;
    /// <summary>A teacher key that is not pinned was refused and is now pending (see <see cref="TeacherTrust"/>).</summary>
    void TeacherPending(string fingerprint, string name) { }
    /// <summary>Folder of the running exe, where "update" writes its temp file (null = no self-update, no "upd" cap).</summary>
    string? UpdateDirectory => null;
    /// <summary>A verified newer exe arrived and "OK" was sent: swap it in (<see cref="SelfUpdate.ApplyAsync"/>) and relaunch.</summary>
    void UpdateReceived(string newExePath, string version) { }
}

/// <summary>
/// UDP discovery responder (50506) and TCP command server (50505). TCP is accepted only over <see cref="SecureChannel"/>
/// from a teacher whose key is pinned in <paramref name="trust"/> (in memory when null).
/// </summary>
public sealed class StudentServer(IStudentHost host, int tcpPort = Wire.TcpPort, int udpPort = Wire.UdpPort, IPAddress? bind = null, TeacherTrust? trust = null) : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private Socket? _udp;
    private TcpListener? _tcp;
    private readonly ReplayGuard _replay = new();
    private Task? _udpTask, _tcpTask;
    private string _mac = "";
    private readonly object _chatLock = new();
    private readonly List<ChatMessage> _outbox = [];
    private IPEndPoint? _teacher;
    private DateTime _teacherSeen = DateTime.MinValue;
    private bool _chatAllowed;
    private int _flushing;

    /// <summary>Most outgoing lines kept while the teacher cannot be reached.</summary>
    public const int MaxOutbox = 200;

    /// <summary>Pinned teacher keys.</summary>
    public TeacherTrust Trust { get; } = trust ?? new TeacherTrust();

    /// <summary>Behave like a v1.x agent: plaintext TCP, no pinning, no "enc" cap (interop tests only).</summary>
    public bool Legacy { get; init; }

    /// <summary>Reply to a valid request from a teacher key that is not pinned (v1 teachers read it as a refusal).</summary>
    public static readonly byte[] NotPinned = "NO pin\n"u8.ToArray();

    /// <summary>Version reported as "av" and compared with "update" (default: the running build).</summary>
    public string OwnVersion { get; init; } = AppVersion.Current;

    private bool CanUpdate => !Legacy && host.UpdateDirectory is not null;

    public int TcpPort => ((IPEndPoint?)_tcp?.LocalEndpoint)?.Port ?? tcpPort;
    public int UdpPort => ((IPEndPoint?)_udp?.LocalEndPoint)?.Port ?? udpPort;

    public void Start()
    {
        _mac = Net.LocalMac();
        LoadOutbox();
        _udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _udp.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _udp.Bind(new IPEndPoint(bind ?? IPAddress.Any, udpPort));
        _tcp = new TcpListener(bind ?? IPAddress.Any, tcpPort);
        _tcp.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _tcp.Start(64);
        _udpTask = Task.Run(UdpLoop);
        _tcpTask = Task.Run(TcpLoop);
    }

    // ------------------------------------------------------------------ UDP
    public byte[] HereReply() => Json.Utf8(new JsonObject
    {
        ["t"] = "here",
        ["pc"] = host.Pc,
        ["ip"] = Net.LocalIp(),
        ["mac"] = _mac,
        ["pol"] = host.PolicyActive,
        ["app"] = Truncate(host.ActiveWindowTitle().Trim(), 80),
        ["ver"] = Wire.Version,
        ["av"] = OwnVersion,
        ["caps"] = Legacy ? new JsonArray(ChatWire.Cap, Frames.UnchangedCap)
            : CanUpdate ? new JsonArray(ChatWire.Cap, Frames.UnchangedCap, SecureChannel.Cap, SelfUpdate.Cap)
            : new JsonArray(ChatWire.Cap, Frames.UnchangedCap, SecureChannel.Cap),
    }.Also(o => { var n = OutboxCount; if (n > 0) o["out"] = n; }));

    // ------------------------------------------------------------------ chat
    /// <summary>A teacher with a chat endpoint was heard within the last 2 minutes.</summary>
    public bool TeacherKnown { get { lock (_chatLock) return _teacher is not null && DateTime.UtcNow - _teacherSeen < TimeSpan.FromMinutes(2); } }

    /// <summary>The teacher lets students start a chat (flag "sc" of its latest discover/chat request).</summary>
    public bool ChatAllowed { get { lock (_chatLock) return _chatAllowed; } }

    public int OutboxCount { get { lock (_chatLock) return _outbox.Count; } }

    private void NoteTeacher(IPAddress address, JsonObject m)
    {
        var rp = Json.Int(m["rp"], 0);
        lock (_chatLock)
        {
            if (rp is > 0 and < 65536) (_teacher, _teacherSeen) = (new IPEndPoint(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address, rp), DateTime.UtcNow);
            if (m["sc"] is not null) _chatAllowed = Json.Truthy(m["sc"]);
        }
        if (OutboxCount > 0) _ = FlushAsync();
    }

    /// <summary>
    /// Queues a line for the teacher and tries to push it right away. Returns true if the teacher took it now;
    /// otherwise it stays queued, is retried on the next discover and can be pulled by the teacher ("chatpull").
    /// </summary>
    public async Task<ChatMessage> SendChatAsync(string text)
    {
        var m = new ChatMessage(ChatMessage.NewId(), DateTimeOffset.Now, false, ChatWire.Clip(text));
        lock (_chatLock)
        {
            _outbox.Add(m);
            if (_outbox.Count > MaxOutbox) _outbox.RemoveRange(0, _outbox.Count - MaxOutbox);
            SaveOutbox();
        }
        await FlushAsync().ConfigureAwait(false);
        return m;
    }

    /// <summary>True when <paramref name="id"/> has left the outbox (delivered or pulled).</summary>
    public bool Delivered(string id) { lock (_chatLock) return _outbox.All(x => x.Id != id); }

    private async Task FlushAsync()
    {
        if (Interlocked.Exchange(ref _flushing, 1) == 1) return;
        try
        {
            while (true)
            {
                ChatMessage? next;
                IPEndPoint? to;
                lock (_chatLock) (next, to) = (_outbox.FirstOrDefault(), _teacher);
                if (next is null || to is null) return;
                bool ok;
                try { ok = await ChatWire.PushAsync(to, host.Cabinet, host.Password, host.Pc, next.Id, next.Text, Legacy ? null : p => Trust.IsTrusted(p.Pk)).ConfigureAwait(false); }
                catch (Exception ex) { host.Log("chat push: " + ex.Message); ok = false; }
                if (!ok) return;
                lock (_chatLock) { _outbox.Remove(next); SaveOutbox(); }
            }
        }
        finally { Volatile.Write(ref _flushing, 0); }
    }

    /// <summary>Drops the lines the teacher acknowledged ("ack" ids) and returns all others (at-least-once).</summary>
    private JsonObject Pull(JsonObject h)
    {
        var ack = Json.Items(h["ack"]).Select(n => Json.Str(n)).ToHashSet();
        lock (_chatLock)
        {
            if (_outbox.RemoveAll(m => ack.Contains(m.Id)) > 0) SaveOutbox();
            return new JsonObject { ["msgs"] = new JsonArray(_outbox.Select(m => (JsonNode)m.ToJson()).ToArray()) };
        }
    }

    // called under _chatLock (or before the server starts)
    private void SaveOutbox()
    {
        if (host.OutboxPath is not { } path) return;
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllLines(tmp, _outbox.Select(m => m.ToJson().ToJsonString()));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) { host.Log("outbox save: " + ex.Message); }
    }

    private void LoadOutbox()
    {
        if (host.OutboxPath is not { } path || !File.Exists(path)) return;
        try
        {
            var lines = File.ReadAllLines(path);
            lock (_chatLock)
            {
                _outbox.Clear();
                foreach (var l in lines)
                {
                    try { if (ChatMessage.FromJson(JsonNode.Parse(l)) is { } m) _outbox.Add(m with { FromTeacher = false }); } catch (System.Text.Json.JsonException) { }
                }
                if (_outbox.Count > MaxOutbox) _outbox.RemoveRange(0, _outbox.Count - MaxOutbox);
            }
        }
        catch (Exception ex) { host.Log("outbox load: " + ex.Message); }
    }

    private static string Truncate(string s, int n) => s.Length > n ? s[..n] : s;

    private async Task UdpLoop()
    {
        var buf = new byte[4096];
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var r = await _udp!.ReceiveFromAsync(buf, new IPEndPoint(IPAddress.Any, 0), ct).ConfigureAwait(false);
                if (JsonNode.Parse(buf.AsSpan(0, r.ReceivedBytes)) is JsonObject m
                    && Json.Str(m["t"]) == "discover"
                    && Signer.VerifyRequest(m, host.Cabinet, host.Password, _replay))
                {
                    NoteTeacher(((IPEndPoint)r.RemoteEndPoint).Address, m);
                    await _udp.SendToAsync(HereReply(), r.RemoteEndPoint, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex) { host.Log("udp: " + ex.Message); }
        }
    }

    // ------------------------------------------------------------------ TCP
    private async Task TcpLoop()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _tcp!.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex) { host.Log("accept: " + ex.Message); continue; }
            _ = Task.Run(() => HandleAsync(c, ct));
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken stop)
    {
        using var _ = client;
        client.NoDelay = true;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = cts.Token;
        try
        {
            Stream ns = client.GetStream();
            var reader = new FrameReader(ns);
            var line = await reader.ReadLineAsync(Wire.MaxHeaderBytes, ct).ConfigureAwait(false);
            if (line is null) return;
            TeacherProof? teacher = null;
            if (!Legacy)
            {
                // v2 only: a plaintext first line is dropped without an answer
                if (!SecureChannel.IsHello(line)) { host.Log($"plaintext request from {client.Client.RemoteEndPoint} refused"); return; }
                var ch = await SecureChannel.AcceptAsync(ns, line, null, ct).ConfigureAwait(false);
                (ns, teacher) = (ch, ch.Teacher);
                reader = new FrameReader(ns);
                line = await reader.ReadLineAsync(Wire.MaxHeaderBytes, ct).ConfigureAwait(false);
                if (line is null) return;
            }
            await using var _ns = ns;
            if (Frames.ParseHeader(line) is not { } h) return;
            if (!Signer.VerifyRequest(h, host.Cabinet, host.Password, _replay))
            {
                await ns.WriteAsync(Wire.No, ct).ConfigureAwait(false);
                return;
            }
            var wasPinned = teacher is not null && Trust.IsTrusted(teacher.Pk);
            if (teacher is not null)
            {
                switch (Trust.Admit(teacher))
                {
                    case TrustResult.PinnedNow:
                        host.Log($"teacher {teacher.Name} {TeacherTrust.Grouped(teacher.Fp)} pinned");
                        break;
                    case TrustResult.Pending:
                        host.Log($"teacher {teacher.Name} {TeacherTrust.Grouped(teacher.Fp)} is not pinned: pending");
                        host.TeacherPending(teacher.Fp, teacher.Name);
                        await ns.WriteAsync(NotPinned, ct).ConfigureAwait(false);
                        return;
                    case TrustResult.StillPending:
                        await ns.WriteAsync(NotPinned, ct).ConfigureAwait(false);
                        return;
                }
            }
            var cmd = h["cmd"] is null ? "file" : Json.Str(h["cmd"]);
            host.Log($"cmd {cmd} from {client.Client.RemoteEndPoint}");
            switch (cmd)
            {
                case "update":
                    // only over the channel from a teacher pinned before this request (no trust on first use)
                    if (!wasPinned || !CanUpdate) { await ns.WriteAsync(Wire.No, ct).ConfigureAwait(false); break; }
                    await ReceiveUpdateAsync(h, reader, ns, cts).ConfigureAwait(false);
                    break;
                case "file":
                    await ReceiveFileAsync(h, reader, ns, cts).ConfigureAwait(false);
                    break;
                case "shutdown" or "restart" or "lock":
                    await ns.WriteAsync(Wire.Ack, ct).ConfigureAwait(false);
                    host.Power(cmd);
                    break;
                case "screen":
                    var jpeg = await host.CaptureScreenAsync(Json.Truthy(h["small"]), Json.Int(h["w"], 1280), Json.Int(h["q"], 70)).ConfigureAwait(false);
                    // "if": tag of the frame the teacher already has (cap "nc"): an empty blob then means "unchanged"
                    var unchanged = jpeg.Length > 0 && h["if"] is not null && Json.Str(h["if"]) == Frames.Tag(jpeg);
                    await ns.WriteAsync(Frames.Blob(unchanged ? [] : jpeg), ct).ConfigureAwait(false);
                    break;
                case "procs":
                    var apps = new JsonArray(host.ListApps().Select(a => (JsonNode)a.ToJson()).ToArray());
                    await ns.WriteAsync(Frames.Blob(System.Text.Encoding.UTF8.GetBytes(apps.ToJsonString(RelaxedJson))), ct).ConfigureAwait(false);
                    break;
                case "msg":
                    var text = Json.Str(h["text"]);
                    host.ShowMessage(text.Length > Wire.MaxMessageChars ? text[..Wire.MaxMessageChars] : text);
                    await ReplyJson(ns, new JsonObject { ["ok"] = 1 }, ct).ConfigureAwait(false);
                    break;
                case "chat":
                    NoteTeacher(((IPEndPoint)client.Client.RemoteEndPoint!).Address, h);
                    var line2 = ChatWire.Clip(Json.Str(h["text"]));
                    if (line2.Length > 0)
                    {
                        var id = Json.Str(h["id"]);
                        host.ChatReceived(new ChatMessage(id.Length > 0 ? id : ChatMessage.NewId(), DateTimeOffset.Now, true, line2));
                    }
                    await ReplyJson(ns, new JsonObject { ["ok"] = 1 }, ct).ConfigureAwait(false);
                    break;
                case "chatpull":
                    NoteTeacher(((IPEndPoint)client.Client.RemoteEndPoint!).Address, h);
                    await ReplyJson(ns, Pull(h), ct).ConfigureAwait(false);
                    break;
                case "input":
                    var events = h["events"] as JsonArray ?? [];
                    await ReplyJson(ns, new JsonObject { ["ok"] = host.Input(events) }, ct).ConfigureAwait(false);
                    break;
                case "policy":
                    host.SetPolicy(Json.Truthy(h["on"]), AppNames.NormalizeBanList(Json.Items(h["names"]).Select(n => Json.Str(n))));
                    await ReplyJson(ns, new JsonObject { ["ok"] = 1 }, ct).ConfigureAwait(false);
                    break;
                case "kill":
                    var pids = Json.Items(h["pids"]).Select(n => Json.Int(n, -1)).Where(p => p > 0).ToList();
                    var names = Json.Items(h["names"]).Select(n => Json.Str(n)).ToList();
                    await ReplyJson(ns, new JsonObject { ["killed"] = host.Kill(pids, names) }, ct).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            host.Log("tcp: " + ex.Message);
        }
        catch (Exception ex) { host.Log("handler: " + ex); }
    }

    private static readonly System.Text.Json.JsonSerializerOptions RelaxedJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static ValueTask ReplyJson(Stream ns, JsonObject o, CancellationToken ct) => ns.WriteAsync(Frames.Blob(Json.Utf8(o)), ct);

    private async Task ReceiveFileAsync(JsonObject h, FrameReader reader, Stream ns, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var size = (long)Json.Double(h["size"], -1);
        var name = AppNames_SafeName(Json.Str(h["name"]));
        if (size < 0 || name.Length == 0) return;
        Directory.CreateDirectory(host.SaveDirectory);
        if (!HasRoomFor(host.SaveDirectory, size))
        {
            host.Log($"file {name}: {size} bytes refused (limit or disk space)");
            await ns.WriteAsync(Wire.No, ct).ConfigureAwait(false);
            return;
        }
        var path = UniquePath(Path.Combine(host.SaveDirectory, name));
        long got;
        await using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            got = await reader.CopyToAsync(f, size, ct, () => cts.CancelAfter(TimeSpan.FromSeconds(30))).ConfigureAwait(false);
        if (got == size)
        {
            await ns.WriteAsync(Wire.Ack, ct).ConfigureAwait(false);
            host.FileReceived(path);
        }
        else
        {
            try { File.Delete(path); } catch { }
        }
    }

    private async Task ReceiveUpdateAsync(JsonObject h, FrameReader reader, Stream ns, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var size = (long)Json.Double(h["size"], -1);
        var sha = Json.Str(h["sha256"]).ToLowerInvariant();
        var ver = AppVersion.Normalize(Json.Str(h["ver"]));
        var dir = host.UpdateDirectory!;
        string? why = size is <= 0 or > SelfUpdate.MaxLanBytes ? "size"
            : sha.Length != 64 || !sha.All(Uri.IsHexDigit) ? "sha256"
            : !AppVersion.IsNewer(ver, OwnVersion) ? $"version {ver} is not newer than {OwnVersion}"
            : !HasRoomFor(dir, size) ? "disk space"
            : null;
        if (why is not null)
        {
            host.Log("update refused: " + why);
            await ns.WriteAsync(Wire.No, ct).ConfigureAwait(false);
            return;
        }
        var path = Path.Combine(dir, $"Shanyraq.update-{Guid.NewGuid():N}.tmp");
        var keep = false;
        try
        {
            long got;
            await using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                got = await reader.CopyToAsync(f, size, ct, () => cts.CancelAfter(TimeSpan.FromSeconds(30))).ConfigureAwait(false);
            if (got != size) return;
            cts.CancelAfter(TimeSpan.FromSeconds(60));
            why = !SelfUpdate.LooksLikeExe(path) ? "not an executable"
                : await SelfUpdate.Sha256Async(path, ct).ConfigureAwait(false) != sha ? "SHA-256 mismatch"
                : null;
            if (why is not null)
            {
                host.Log("update refused: " + why);
                await ns.WriteAsync(Wire.No, ct).ConfigureAwait(false);
                return;
            }
            await ns.WriteAsync(Wire.Ack, ct).ConfigureAwait(false);
            await ns.FlushAsync(ct).ConfigureAwait(false);
            keep = true;
        }
        finally
        {
            if (!keep) try { File.Delete(path); } catch { }
        }
        host.Log($"update to {ver} received");
        host.UpdateReceived(path, ver);
    }

    /// <summary>Size limit plus free space left after the file (unknown drive: limit only).</summary>
    public static bool HasRoomFor(string dir, long size, long? free = null)
    {
        if (size > Wire.MaxFileBytes) return false;
        try { free ??= new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace; }
        catch { return true; }
        return free.Value - size >= Wire.MinFreeBytesAfterFile;
    }

    /// <summary>Basename only, with characters invalid on Windows replaced.</summary>
    public static string AppNames_SafeName(string name)
    {
        var s = name.Replace('\\', '/');
        s = s[(s.LastIndexOf('/') + 1)..];
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s is "." or ".." ? "" : s;
    }

    /// <summary>"a.txt" → "a (1).txt" → "a (2).txt" ….</summary>
    public static string UniquePath(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var candidate = path;
        for (var n = 1; File.Exists(candidate); n++) candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
        return candidate;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _tcp?.Stop();
        _udp?.Dispose();
        try { await Task.WhenAll(_udpTask ?? Task.CompletedTask, _tcpTask ?? Task.CompletedTask).ConfigureAwait(false); } catch { }
        _cts.Dispose();
    }
}
