using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shanyraq.Core;

/// <summary>One chat line. <see cref="FromTeacher"/> is false for lines written by the student.</summary>
public sealed record ChatMessage(string Id, DateTimeOffset At, bool FromTeacher, string Text)
{
    public static string NewId() => Guid.NewGuid().ToString("N")[..16];

    public JsonObject ToJson() => new() { ["id"] = Id, ["at"] = At.ToUnixTimeMilliseconds(), ["from"] = FromTeacher ? "t" : "s", ["text"] = Text };

    public static ChatMessage? FromJson(JsonNode? n) => n is JsonObject o && Json.Str(o["text"]).Length > 0
        ? new ChatMessage(Json.Str(o["id"]), DateTimeOffset.FromUnixTimeMilliseconds((long)Json.Double(o["at"], 0)), Json.Str(o["from"]) != "s", Json.Str(o["text"]))
        : null;
}

/// <summary>Chat protocol helpers shared by both sides (see PROTOCOL.md, "Chat").</summary>
public static class ChatWire
{
    /// <summary>Capability name advertised in the "here" reply.</summary>
    public const string Cap = "chat";

    /// <summary>Teacher's preferred listening port for student → teacher chat lines (any port works, it is advertised).</summary>
    public const int TeacherPort = 50507;

    public const int MaxChars = 1000;

    public static string Clip(string text)
    {
        text = text.Trim();
        return text.Length > MaxChars ? text[..MaxChars] : text;
    }

    /// <summary>Student → teacher header: signed like every request, plus cmd "chat", pc, id, text.</summary>
    public static byte[] StudentHeader(string cab, string pw, int pc, string id, string text, long? ts = null)
    {
        var h = new JsonObject { ["cmd"] = "chat", ["pc"] = pc, ["id"] = id, ["text"] = Clip(text) };
        return Frames.Header(Signer.Seal(h, cab, pw, ts));
    }

    /// <summary>
    /// Connects to the teacher's chat port and delivers one line; true when the teacher answered "OK".
    /// With <paramref name="acceptTeacher"/> the line goes over <see cref="SecureChannel"/> and only to a teacher whose
    /// verified key it accepts (otherwise false, nothing sent); null = v1 plaintext.
    /// </summary>
    public static async Task<bool> PushAsync(IPEndPoint teacher, string cab, string pw, int pc, string id, string text, Func<TeacherProof, bool>? acceptTeacher = null, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(4));
        using var c = new TcpClient { NoDelay = true };
        await c.ConnectAsync(teacher, cts.Token).ConfigureAwait(false);
        Stream ns = c.GetStream();
        if (acceptTeacher is not null)
        {
            var ch = await SecureChannel.ConnectAsync(ns, null, cts.Token).ConfigureAwait(false);
            ns = ch;
            if (ch.Teacher is null || !acceptTeacher(ch.Teacher)) { await ch.DisposeAsync().ConfigureAwait(false); return false; }
        }
        await using var _ = ns;
        await ns.WriteAsync(StudentHeader(cab, pw, pc, id, text), cts.Token).ConfigureAwait(false);
        var buf = new byte[8];
        var got = 0;
        while (got < 2)
        {
            var n = await ns.ReadAsync(buf.AsMemory(got), cts.Token).ConfigureAwait(false);
            if (n == 0) break;
            got += n;
        }
        return got >= 2 && buf[0] == 'O' && buf[1] == 'K';
    }
}

/// <summary>A chat line that arrived at the teacher. <see cref="Ip"/> is the connection's source address.</summary>
public sealed record IncomingChat(string Ip, int Pc, string Id, string Text);

/// <summary>
/// Teacher-side TCP listener for student → teacher chat lines. Binds <see cref="ChatWire.TeacherPort"/>,
/// or any free port if that one is taken; the port in use is advertised to students.
/// </summary>
/// <remarks>v2 students connect over <see cref="SecureChannel"/> (this side proves <paramref name="identity"/>, default
/// <see cref="TeacherIdentity.Current"/>); v1 agents' plaintext header lines are still accepted.</remarks>
public sealed class ChatListener(Func<(string Cab, string Pw)> credentials, int port = ChatWire.TeacherPort, TeacherIdentity? identity = null) : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _tcp;
    private readonly ReplayGuard _replay = new();
    private Task? _loop;

    public event Action<IncomingChat>? Received;

    public int Port => ((IPEndPoint?)_tcp?.LocalEndpoint)?.Port ?? 0;

    public void Start()
    {
        try { _tcp = Listen(port); }
        catch (SocketException) when (port != 0) { _tcp = Listen(0); }
        _loop = Task.Run(Loop);
    }

    private static TcpListener Listen(int p)
    {
        var l = new TcpListener(IPAddress.Any, p);
        l.Start(16);
        return l;
    }

    private async Task Loop()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _tcp!.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }
            _ = Task.Run(() => HandleAsync(c, ct));
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken stop)
    {
        using var _ = client;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            Stream ns = client.GetStream();
            var line = await new FrameReader(ns, 8192).ReadLineAsync(16 * 1024, cts.Token).ConfigureAwait(false);
            if (line is null) return;
            if (SecureChannel.IsHello(line))
            {
                ns = await SecureChannel.AcceptAsync(ns, line, identity ?? TeacherIdentity.Current, cts.Token).ConfigureAwait(false);
                line = await new FrameReader(ns, 8192).ReadLineAsync(16 * 1024, cts.Token).ConfigureAwait(false);
                if (line is null) return;
            }
            await using var _ns = ns;
            if (Frames.ParseHeader(line) is not { } h) return;
            var (cab, pw) = credentials();
            if (Json.Str(h["cmd"]) != "chat" || !Signer.VerifyRequest(h, cab, pw, _replay))
            {
                await ns.WriteAsync(Wire.No, cts.Token).ConfigureAwait(false);
                return;
            }
            var text = ChatWire.Clip(Json.Str(h["text"]));
            if (text.Length == 0) { await ns.WriteAsync(Wire.No, cts.Token).ConfigureAwait(false); return; }
            var ip = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.MapToIPv4().ToString();
            var id = Json.Str(h["id"]);
            Received?.Invoke(new IncomingChat(ip, Json.Int(h["pc"], 0), id.Length > 0 ? id : ChatMessage.NewId(), text));
            await ns.WriteAsync(Wire.Ack, cts.Token).ConfigureAwait(false);
        }
        catch { }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _tcp?.Stop();
        try { await (_loop ?? Task.CompletedTask).ConfigureAwait(false); } catch { }
        _cts.Dispose();
    }
}

/// <summary>
/// Per cabinet + PC chat history as JSON lines (one <see cref="ChatMessage"/> per line).
/// Keeps the last <see cref="Limit"/> messages: the file is rewritten when it grows past Limit + Slack lines.
/// A null directory keeps everything in memory (demo mode).
/// </summary>
public sealed class ChatHistory(string? directory, int limit = 200, int slack = 50)
{
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Dictionary<string, List<ChatMessage>> _cache = [];
    private readonly object _lock = new();

    public int Limit => limit;

    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Shanyraq", "chat");

    public string? PathOf(string cab, int pc) => directory is null ? null : Path.Combine(directory, SafeName(cab), $"pc-{pc:00}.jsonl");

    public static string SafeName(string s)
    {
        var b = new StringBuilder();
        foreach (var c in s.Trim()) b.Append(Path.GetInvalidFileNameChars().Contains(c) || c == '.' ? '_' : c);
        return b.Length == 0 ? "_" : b.ToString();
    }

    public IReadOnlyList<ChatMessage> Load(string cab, int pc)
    {
        lock (_lock) { var l = Get(cab, pc); return [.. l.Skip(Math.Max(0, l.Count - limit))]; }
    }

    /// <summary>Appends unless a message with the same id is already stored. Returns false for duplicates.</summary>
    public bool Append(string cab, int pc, ChatMessage m)
    {
        lock (_lock)
        {
            var list = Get(cab, pc);
            if (m.Id.Length > 0 && list.Any(x => x.Id == m.Id)) return false;
            list.Add(m);
            if (PathOf(cab, pc) is not { } path) { if (list.Count > limit) list.RemoveRange(0, list.Count - limit); return true; }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (list.Count > limit + slack)
                {
                    list.RemoveRange(0, list.Count - limit);
                    var tmp = path + ".tmp";
                    File.WriteAllLines(tmp, list.Select(Line));
                    File.Move(tmp, path, overwrite: true);
                }
                else File.AppendAllText(path, Line(m) + "\n");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return true;
        }
    }

    private static string Line(ChatMessage m) => m.ToJson().ToJsonString(Relaxed);

    private List<ChatMessage> Get(string cab, int pc)
    {
        var key = cab + "|" + pc;
        if (_cache.TryGetValue(key, out var list)) return list;
        list = [];
        if (PathOf(cab, pc) is { } path && File.Exists(path))
        {
            try
            {
                foreach (var line in File.ReadLines(path))
                {
                    try { if (ChatMessage.FromJson(JsonNode.Parse(line)) is { } m) list.Add(m); } catch (JsonException) { }
                }
            }
            catch (IOException) { }
            if (list.Count > limit) list.RemoveRange(0, list.Count - limit);
        }
        _cache[key] = list;
        return list;
    }
}
