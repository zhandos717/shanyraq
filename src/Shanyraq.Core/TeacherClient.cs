using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Shanyraq.Core;

/// <summary>Teacher side of the protocol: discovery and per-command TCP requests.</summary>
public sealed class TeacherClient(string cabinet, string password, int tcpPort = Wire.TcpPort, int udpPort = Wire.UdpPort)
{
    public string Cabinet { get; } = cabinet;
    public string Password { get; } = password;

    /// <summary>Port of the teacher's <see cref="ChatListener"/> (0 = no chat): advertised as "rp" in discover/chat requests.</summary>
    public int ChatPort { get; set; }

    /// <summary>Advertised as "sc": students may start a chat.</summary>
    public bool StudentsMayWrite { get; set; } = true;

    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Key proven to students over <see cref="SecureChannel"/> (null = <see cref="TeacherIdentity.Current"/>).</summary>
    public TeacherIdentity? Identity { get; init; }

    /// <summary>
    /// Addresses whose last "here" lacked cap "enc" (v1.x agents): commands to them stay plaintext. Every other address
    /// gets the encrypted channel. Share the instance when replacing the client so the knowledge carries over.
    /// </summary>
    public ConcurrentDictionary<string, byte> LegacyPeers { get; init; } = new();

    /// <summary>A student refused a valid request because this teacher's key is not pinned there yet (argument: ip).</summary>
    public event Action<string>? AwaitingApproval;

    /// <summary>Records whether a student speaks the encrypted channel (done by <see cref="ScanAsync(IReadOnlyCollection{IPAddress}, bool, TimeSpan?, CancellationToken)"/>).</summary>
    public void Note(StudentInfo s)
    {
        if (s.CanEncrypt) LegacyPeers.TryRemove(s.Ip, out _);
        else LegacyPeers[s.Ip] = 0;
    }

    // ------------------------------------------------------------- discovery
    public static byte[] DiscoverPacket(string cab, string pw, long? ts = null, int chatPort = 0, bool studentsMayWrite = true)
    {
        var o = new JsonObject { ["t"] = "discover" };
        if (chatPort > 0) { o["rp"] = chatPort; o["sc"] = studentsMayWrite; }
        return Json.Utf8(Signer.Seal(o, cab, pw, ts));
    }

    /// <summary>Broadcasts "discover" (or sends it to <paramref name="target"/>) and collects "here" replies for <paramref name="timeout"/>.</summary>
    public Task<List<StudentInfo>> ScanAsync(TimeSpan? timeout = null, IPAddress? target = null, CancellationToken ct = default) =>
        ScanAsync(target is null ? [] : [target], target is null, timeout, ct);

    /// <summary>
    /// One discovery round: the broadcast (if <paramref name="broadcast"/>) plus a unicast "discover" to every address in
    /// <paramref name="targets"/> (known PCs, configured ranges in other subnets). Replies are deduplicated by address.
    /// </summary>
    public async Task<List<StudentInfo>> ScanAsync(IReadOnlyCollection<IPAddress> targets, bool broadcast, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
        s.Bind(new IPEndPoint(IPAddress.Any, 0));
        s.ReceiveBufferSize = 1 << 20; // hundreds of replies arrive within milliseconds
        var packet = DiscoverPacket(Cabinet, Password, null, ChatPort, StudentsMayWrite);
        var found = new Dictionary<string, StudentInfo>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(1.5));
        var receive = Task.Run(async () =>
        {
            var buf = new byte[4096];
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var r = await s.ReceiveFromAsync(buf, new IPEndPoint(IPAddress.Any, 0), cts.Token).ConfigureAwait(false);
                    var ip = ((IPEndPoint)r.RemoteEndPoint).Address.ToString();
                    if (ParseHere(buf.AsSpan(0, r.ReceivedBytes), ip) is { } info)
                        lock (found) found[ip] = info;
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { /* e.g. ICMP port unreachable for an empty address */ }
            }
        }, CancellationToken.None);
        try
        {
            if (broadcast) await s.SendToAsync(packet, new IPEndPoint(IPAddress.Broadcast, udpPort), ct).ConfigureAwait(false);
            var n = 0;
            foreach (var ip in targets)
            {
                try { await s.SendToAsync(packet, new IPEndPoint(ip, udpPort), ct).ConfigureAwait(false); }
                catch (SocketException) { }
                if (++n % 256 == 0) await Task.Delay(5, ct).ConfigureAwait(false); // spread large sweeps a little
            }
        }
        catch (SocketException) { }
        await receive.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        List<StudentInfo> list;
        lock (found) list = [.. found.Values];
        foreach (var f in list) Note(f);
        return list;
    }

    public static StudentInfo? ParseHere(ReadOnlySpan<byte> data, string sourceIp)
    {
        try
        {
            if (JsonNode.Parse(data) is not JsonObject r || r["pc"] is null) return null;
            return new StudentInfo(Json.Int(r["pc"], 0), sourceIp, Json.Str(r["mac"]), Json.Truthy(r["pol"]), Json.Str(r["app"]), Json.Str(r["ver"], "?"),
                Json.Items(r["caps"]).Select(n => Json.Str(n)).ToList(), Math.Max(0, Json.Int(r["out"], 0)), AppVersion.Normalize(Json.Str(r["av"])));
        }
        catch { return null; }
    }

    // ------------------------------------------------------------- TCP
    public byte[] Header(string cmd, JsonObject? extra = null)
    {
        var h = new JsonObject { ["cmd"] = cmd };
        if (extra is not null)
            foreach (var kv in extra) h[kv.Key] = kv.Value?.DeepClone();
        return Frames.Header(Signer.Seal(h, Cabinet, Password));
    }

    /// <summary>Opens the TCP connection; encrypted unless <paramref name="ip"/> is a known v1 agent (see <see cref="LegacyPeers"/>).</summary>
    private async Task<(TcpClient, Stream)> ConnectAsync(string ip, CancellationToken ct)
    {
        var c = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ConnectTimeout);
        try
        {
            await c.ConnectAsync(IPAddress.Parse(ip), tcpPort, cts.Token).ConfigureAwait(false);
            if (LegacyPeers.ContainsKey(ip)) return (c, c.GetStream());
            return (c, await SecureChannel.ConnectAsync(c.GetStream(), Identity ?? TeacherIdentity.Current, cts.Token).ConfigureAwait(false));
        }
        catch { c.Dispose(); throw; }
    }

    /// <summary>Reads the reply line; raises <see cref="AwaitingApproval"/> for "NO pin".</summary>
    private async Task<byte[]?> ReadReplyLineAsync(string ip, FrameReader reader, CancellationToken ct)
    {
        var line = await reader.ReadLineAsync(256, ct).ConfigureAwait(false);
        if (line is not null && line.AsSpan().SequenceEqual(StudentServer.NotPinned.AsSpan(0, StudentServer.NotPinned.Length - 1)))
            AwaitingApproval?.Invoke(ip);
        return line;
    }

    private async Task<bool> ReadAckAsync(string ip, Stream ns, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var line = await ReadReplyLineAsync(ip, new FrameReader(ns, 256), cts.Token).ConfigureAwait(false);
        return line is { Length: >= 2 } && line[0] == 'O' && line[1] == 'K';
    }

    /// <summary>"file" command: header + raw bytes, waits for "OK".</summary>
    public async Task<bool> SendFileAsync(string ip, string path, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var (c, ns) = await ConnectAsync(ip, ct).ConfigureAwait(false);
        using (c)
        await using (ns)
        {
            await using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
            if (f.Length > Wire.MaxFileBytes) return false;
            await ns.WriteAsync(Header("file", new JsonObject { ["name"] = System.IO.Path.GetFileName(path), ["size"] = f.Length }), ct).ConfigureAwait(false);
            var buf = new byte[1 << 16];
            long sent = 0;
            int n;
            while ((n = await f.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await ns.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                sent += n;
                progress?.Report(sent);
            }
            return await ReadAckAsync(ip, ns, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// "update": sends <paramref name="exePath"/> (normally this teacher's own running exe) as version
    /// <paramref name="version"/>; true when the student verified it and is restarting with it. Encrypted channel only.
    /// </summary>
    public async Task<bool> UpdateAsync(string ip, string exePath, string version, string? sha256 = null, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        if (LegacyPeers.ContainsKey(ip)) return false; // never in plaintext
        sha256 ??= await SelfUpdate.Sha256Async(exePath, ct).ConfigureAwait(false);
        try { return await SendUpdateAsync(ip, exePath, version, sha256, progress, ct).ConfigureAwait(false); }
        // a refusing student closes the connection, possibly while we are still writing (reset, not a clean close)
        catch (Exception ex) when (ex is IOException or SocketException) { return false; }
    }

    private async Task<bool> SendUpdateAsync(string ip, string exePath, string version, string sha256, IProgress<long>? progress, CancellationToken ct)
    {
        var (c, ns) = await ConnectAsync(ip, ct).ConfigureAwait(false);
        using (c)
        await using (ns)
        {
            await using var f = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, useAsync: true);
            if (f.Length > SelfUpdate.MaxLanBytes) return false;
            await ns.WriteAsync(Header("update", new JsonObject { ["size"] = f.Length, ["sha256"] = sha256, ["ver"] = version }), ct).ConfigureAwait(false);
            var buf = new byte[1 << 16];
            long sent = 0;
            int n;
            while ((n = await f.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await ns.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                sent += n;
                progress?.Report(sent);
            }
            return await ReadAckAsync(ip, ns, TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Ack-style commands: shutdown, restart, lock.</summary>
    public async Task<bool> SendCommandAsync(string ip, string cmd, CancellationToken ct = default)
    {
        var (c, ns) = await ConnectAsync(ip, ct).ConfigureAwait(false);
        using (c)
        await using (ns)
        {
            await ns.WriteAsync(Header(cmd), ct).ConfigureAwait(false);
            return await ReadAckAsync(ip, ns, TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Blob-style request: returns payload or null (also null for an empty payload).</summary>
    public async Task<byte[]?> GetBlobAsync(string ip, string cmd, JsonObject? extra = null, CancellationToken ct = default) =>
        await GetRawBlobAsync(ip, cmd, extra, ct).ConfigureAwait(false) is { Length: > 0 } data ? data : null;

    /// <summary>Like <see cref="GetBlobAsync"/> but an empty payload is returned as an empty array (null = failure).</summary>
    private async Task<byte[]?> GetRawBlobAsync(string ip, string cmd, JsonObject? extra, CancellationToken ct)
    {
        var (c, ns) = await ConnectAsync(ip, ct).ConfigureAwait(false);
        using (c)
        await using (ns)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(25));
            await ns.WriteAsync(Header(cmd, extra), cts.Token).ConfigureAwait(false);
            var reader = new FrameReader(ns, 16 * 1024);
            var line = await ReadReplyLineAsync(ip, reader, cts.Token).ConfigureAwait(false);
            if (line is null) return null;
            var size = Frames.ParseBlobLine(line);
            if (size == 0) return [];
            if (size < 0 || size > 512L * 1024 * 1024) return null;
            var data = new byte[size];
            return await reader.ReadExactAsync(data, cts.Token).ConfigureAwait(false) == size ? data : null;
        }
    }

    public async Task<JsonNode?> RequestAsync(string ip, string cmd, JsonObject? extra = null, CancellationToken ct = default)
    {
        var data = await GetBlobAsync(ip, cmd, extra, ct).ConfigureAwait(false);
        return data is null ? null : JsonNode.Parse(data);
    }

    // ------------------------------------------------------------- typed helpers
    public Task<byte[]?> GetScreenAsync(string ip, bool small = false, int w = 1280, int q = 70, CancellationToken ct = default) =>
        GetBlobAsync(ip, "screen", new JsonObject { ["small"] = small, ["w"] = w, ["q"] = q }, ct);

    /// <summary>
    /// Screen request that may skip the transfer: for agents with cap "nc", pass the <see cref="Frames.Tag"/> of the frame
    /// you have as <paramref name="ifTag"/>; Unchanged is true when the agent's frame is still the same (Data is null then).
    /// </summary>
    public async Task<(byte[]? Data, bool Unchanged)> GetScreenIfChangedAsync(string ip, bool small, int w, int q, string? ifTag, CancellationToken ct = default)
    {
        var extra = new JsonObject { ["small"] = small, ["w"] = w, ["q"] = q };
        if (ifTag is not null) extra["if"] = ifTag;
        var raw = await GetRawBlobAsync(ip, "screen", extra, ct).ConfigureAwait(false);
        return raw switch
        {
            null => (null, false),
            { Length: 0 } => (null, ifTag is not null),
            _ => (raw, false),
        };
    }

    public async Task<List<AppInfo>?> GetAppsAsync(string ip, CancellationToken ct = default) =>
        await RequestAsync(ip, "procs", null, ct).ConfigureAwait(false) is JsonArray a
            ? a.Select(AppInfo.FromJson).OfType<AppInfo>().ToList()
            : null;

    public async Task<int?> KillAsync(string ip, IEnumerable<int> pids, IEnumerable<string> names, CancellationToken ct = default)
    {
        var r = await RequestAsync(ip, "kill", new JsonObject
        {
            ["pids"] = new JsonArray(pids.Select(p => (JsonNode)p).ToArray()),
            ["names"] = new JsonArray(names.Select(n => (JsonNode)n).ToArray()),
        }, ct).ConfigureAwait(false);
        return r is JsonObject o ? Json.Int(o["killed"], 0) : null;
    }

    public async Task<bool> PolicyAsync(string ip, bool on, IEnumerable<string> names, CancellationToken ct = default) =>
        await RequestAsync(ip, "policy", new JsonObject { ["on"] = on, ["names"] = new JsonArray(names.Select(n => (JsonNode)n).ToArray()) }, ct).ConfigureAwait(false) is not null;

    public async Task<bool> MessageAsync(string ip, string text, CancellationToken ct = default) =>
        await RequestAsync(ip, "msg", new JsonObject { ["text"] = text.Length > Wire.MaxMessageChars ? text[..Wire.MaxMessageChars] : text }, ct).ConfigureAwait(false) is not null;

    /// <summary>Teacher → student chat line ("chat"); true when the student acknowledged it.</summary>
    public async Task<bool> ChatAsync(string ip, string id, string text, CancellationToken ct = default) =>
        await RequestAsync(ip, "chat", ChatExtra(new JsonObject { ["id"] = id, ["text"] = ChatWire.Clip(text) }), ct).ConfigureAwait(false) is not null;

    /// <summary>
    /// Collects chat lines queued on the student ("chatpull"); null on failure. <paramref name="ack"/> lists ids
    /// already stored by the teacher: the student drops those and returns the rest.
    /// </summary>
    public async Task<List<ChatMessage>?> ChatPullAsync(string ip, IEnumerable<string>? ack = null, CancellationToken ct = default) =>
        await RequestAsync(ip, "chatpull", ChatExtra(new JsonObject { ["ack"] = new JsonArray((ack ?? []).Select(a => (JsonNode)a).ToArray()) }), ct).ConfigureAwait(false) is JsonObject o
            ? Json.Items(o["msgs"]).Select(ChatMessage.FromJson).OfType<ChatMessage>().Select(m => m with { FromTeacher = false }).ToList()
            : null;

    private JsonObject ChatExtra(JsonObject o)
    {
        if (ChatPort > 0) { o["rp"] = ChatPort; o["sc"] = StudentsMayWrite; }
        return o;
    }

    /// <summary>Sends input events; returns the number the student accepted, or null.</summary>
    public async Task<int?> InputAsync(string ip, JsonArray events, CancellationToken ct = default) =>
        await RequestAsync(ip, "input", new JsonObject { ["events"] = events }, ct).ConfigureAwait(false) is JsonObject o ? Json.Int(o["ok"], 0) : null;
}
