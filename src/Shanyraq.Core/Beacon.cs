using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Shanyraq.Core;

/// <summary>What a teacher announces about itself (unsigned: it only preselects UI, it grants nothing).</summary>
public sealed record TeacherSeen(string Cab, string Version, string Host, string Id, string Ip);

/// <summary>
/// Teacher presence on the LAN, UDP port 50508 (see PROTOCOL.md §2b). The teacher broadcasts
/// {"t":"teacher","cab":"214","ver":"0.9","host":"PC-NAME","id":"…"} every 2 s and answers {"t":"who"} with the same
/// datagram (unicast), so a computer that is being set up learns within seconds whether a teacher is already running.
/// Students (port 50506) never see these datagrams; they would ignore them anyway (they only answer "discover").
/// </summary>
public static class Beacon
{
    public const int Port = 50508;
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    public static byte[] TeacherPacket(string cab, string host, string id) => Json.Utf8(new JsonObject
    {
        ["t"] = "teacher", ["cab"] = cab, ["ver"] = Wire.Version, ["host"] = host, ["id"] = id,
    });

    public static readonly byte[] WhoPacket = Json.Utf8(new JsonObject { ["t"] = "who" });

    public static TeacherSeen? Parse(ReadOnlySpan<byte> data, string sourceIp)
    {
        try
        {
            if (JsonNode.Parse(data) is not JsonObject o || Json.Str(o["t"]) != "teacher") return null;
            var cab = Json.Str(o["cab"]).Trim();
            if (cab.Length == 0 || cab.Length > 64) return null;
            return new TeacherSeen(cab, Json.Str(o["ver"], "?"), Json.Str(o["host"]), Json.Str(o["id"]), sourceIp);
        }
        catch { return null; }
    }

    public static bool IsWho(ReadOnlySpan<byte> data)
    {
        try { return JsonNode.Parse(data) is JsonObject o && Json.Str(o["t"]) == "who"; }
        catch { return false; }
    }

    internal static Socket Bind(int port)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
        s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        try { s.Bind(new IPEndPoint(IPAddress.Any, port)); }
        catch (SocketException) { s.Bind(new IPEndPoint(IPAddress.Any, 0)); } // still hears unicast replies to "who"
        return s;
    }

    internal static string Source(EndPoint ep) => ep is IPEndPoint ip ? (ip.Address.IsIPv4MappedToIPv6 ? ip.Address.MapToIPv4() : ip.Address).ToString() : "";
}

/// <summary>Teacher side: announces the active cabinet and notes other teachers (for the "same cabinet" warning).</summary>
public sealed class TeacherBeacon(Func<string> cabinet, int port = Beacon.Port, IPEndPoint? target = null) : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, (TeacherSeen Seen, DateTime At)> _others = [];
    private Socket? _socket;
    private Task? _send, _recv;

    public string Id { get; } = Guid.NewGuid().ToString("N")[..12];

    /// <summary>Other teachers heard within the last 10 s.</summary>
    public IReadOnlyList<TeacherSeen> Others
    {
        get { lock (_others) return _others.Values.Where(v => DateTime.UtcNow - v.At < TimeSpan.FromSeconds(10)).Select(v => v.Seen).ToList(); }
    }

    public void Start()
    {
        _socket = Beacon.Bind(port);
        _send = Task.Run(SendLoop);
        _recv = Task.Run(ReceiveLoop);
    }

    private byte[] Packet() => Beacon.TeacherPacket(cabinet(), Environment.MachineName, Id);

    private async Task SendLoop()
    {
        var to = target ?? new IPEndPoint(IPAddress.Broadcast, port);
        using var timer = new PeriodicTimer(Beacon.Interval);
        do
        {
            try { await _socket!.SendToAsync(Packet(), to, _cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { } // no network yet
        }
        while (await Next(timer).ConfigureAwait(false));
    }

    private async Task<bool> Next(PeriodicTimer t)
    {
        try { return await t.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }
    }

    private async Task ReceiveLoop()
    {
        var buf = new byte[2048];
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var r = await _socket!.ReceiveFromAsync(buf, new IPEndPoint(IPAddress.Any, 0), _cts.Token).ConfigureAwait(false);
                var data = buf.AsSpan(0, r.ReceivedBytes);
                if (Beacon.IsWho(data))
                    await _socket.SendToAsync(Packet(), r.RemoteEndPoint, _cts.Token).ConfigureAwait(false);
                else if (Beacon.Parse(data, Beacon.Source(r.RemoteEndPoint)) is { } t && t.Id != Id)
                    lock (_others) _others[t.Id] = (t, DateTime.UtcNow);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _socket?.Dispose();
        try { await Task.WhenAll(_send ?? Task.CompletedTask, _recv ?? Task.CompletedTask).ConfigureAwait(false); } catch { }
        _cts.Dispose();
    }
}

/// <summary>Setup side: listens for teacher beacons and asks "who" now and then; <see cref="Found"/> fires once per teacher.</summary>
public sealed class TeacherFinder(int port = Beacon.Port, IPEndPoint? askTarget = null) : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, TeacherSeen> _seen = [];
    private Socket? _socket;
    private Task? _ask, _recv;

    public event Action<TeacherSeen>? Found;

    public IReadOnlyList<TeacherSeen> Teachers { get { lock (_seen) return [.. _seen.Values]; } }

    public void Start()
    {
        _socket = Beacon.Bind(port);
        _recv = Task.Run(ReceiveLoop);
        _ask = Task.Run(AskLoop);
    }

    private async Task AskLoop()
    {
        var to = askTarget ?? new IPEndPoint(IPAddress.Broadcast, port);
        for (var i = 0; i < 30 && !_cts.IsCancellationRequested; i++)
        {
            try { await _socket!.SendToAsync(Beacon.WhoPacket, to, _cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { }
            try { await Task.Delay(TimeSpan.FromSeconds(i < 3 ? 1 : 3), _cts.Token).ConfigureAwait(false); } catch { break; }
        }
    }

    private async Task ReceiveLoop()
    {
        var buf = new byte[2048];
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var r = await _socket!.ReceiveFromAsync(buf, new IPEndPoint(IPAddress.Any, 0), _cts.Token).ConfigureAwait(false);
                if (Beacon.Parse(buf.AsSpan(0, r.ReceivedBytes), Beacon.Source(r.RemoteEndPoint)) is not { } t) continue;
                bool fresh;
                lock (_seen) { fresh = !_seen.ContainsKey(t.Id + t.Cab); _seen[t.Id + t.Cab] = t; }
                if (fresh) Found?.Invoke(t);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { }
        }
    }

    /// <summary>Which role to preselect: "student" as soon as any teacher was heard, otherwise none.</summary>
    public static string? SuggestRole(IReadOnlyCollection<TeacherSeen> heard) => heard.Count > 0 ? "student" : null;

    /// <summary>The cabinet to prefill for a student: the one most teachers announce (ties: first heard).</summary>
    public static string? SuggestCabinet(IReadOnlyList<TeacherSeen> heard) =>
        heard.GroupBy(t => t.Cab).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _socket?.Dispose();
        try { await Task.WhenAll(_ask ?? Task.CompletedTask, _recv ?? Task.CompletedTask).ConfigureAwait(false); } catch { }
        _cts.Dispose();
    }
}

/// <summary>Which role a start of Shanyraq.exe runs as.</summary>
public static class Roles
{
    public const string Teacher = "teacher", Student = "student";

    private static readonly string[] StudentFlags = ["--screenshot-chat", "--echo-chat", "--tcp-port", "--udp-port", "--save-dir", "--quiet", "--no-autostart", "--cab"];
    private static readonly string[] TeacherFlags = ["--demo", "--selftest-tray"];

    /// <summary>
    /// "student" / "teacher" from the command line (role word, then role-specific flags), else the saved role, else the
    /// role implied by an older config that has settings for only one side; null means "ask" (role chooser).
    /// "--view role" always asks (screenshot of the chooser).
    /// </summary>
    public static string? Resolve(IReadOnlyList<string> args, string? saved, bool hasTeacher, bool hasStudent)
    {
        if (Opt(args, "--view") == "role") return null;
        if (args.Contains(Student)) return Student;
        if (args.Contains(Teacher)) return Teacher;
        if (args.Any(StudentFlags.Contains)) return Student;
        if (args.Any(TeacherFlags.Contains) || args.Contains("--screenshot")) return Teacher;
        if (saved is Teacher or Student) return saved;
        if (hasStudent != hasTeacher) return hasStudent ? Student : Teacher;
        return null;
    }

    public static string? Opt(IReadOnlyList<string> args, string name)
    {
        for (var i = 0; i + 1 < args.Count; i++) if (args[i] == name) return args[i + 1];
        return null;
    }
}
