using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Shanyraq.Core;

namespace Shanyraq.Core.Tests;

public class ChatProtocolTests
{
    [Fact]
    public void Student_header_is_signed_and_clipped()
    {
        var bytes = ChatWire.StudentHeader("Кабинет 7", "Құпия-сөз", 7, "abc", "  " + new string('ә', 1500) + " ", 1765280000);
        Assert.All(bytes, b => Assert.True(b < 128));
        var h = Frames.ParseHeader(bytes[..^1])!;
        Assert.Equal("chat", Json.Str(h["cmd"]));
        Assert.Equal(7, Json.Int(h["pc"], 0));
        Assert.Equal("abc", Json.Str(h["id"]));
        Assert.Equal(ChatWire.MaxChars, Json.Str(h["text"]).Length);
        Assert.Equal("3287ebb5f997651129a2bd68f72ad9dab6ed4d22a99ce892cb155730ce6d0777", Json.Str(h["sig"]));
        Assert.True(Signer.Verify(h, "Кабинет 7", "Құпия-сөз", now: 1765280010));
        Assert.False(Signer.Verify(h, "Кабинет 7", "other", now: 1765280010));
    }

    [Fact]
    public void Discover_advertises_reply_port_only_when_listening()
    {
        var plain = JsonNode.Parse(TeacherClient.DiscoverPacket("214", "secret", 1700000000))!.AsObject();
        Assert.Null(plain["rp"]);
        Assert.Null(plain["sc"]);
        var chat = JsonNode.Parse(TeacherClient.DiscoverPacket("214", "secret", 1700000000, 50507, false))!.AsObject();
        Assert.Equal(50507, Json.Int(chat["rp"], 0));
        Assert.False(Json.Truthy(chat["sc"]));
        // the extra keys do not change the signature, so old students still accept the packet
        Assert.Equal(Json.Str(plain["sig"]), Json.Str(chat["sig"]));
        Assert.True(Signer.Verify(chat, "214", "secret", now: 1700000001));
    }

    [Fact]
    public void Here_reply_caps_are_optional()
    {
        var old = TeacherClient.ParseHere("{\"t\": \"here\", \"pc\": 3, \"mac\": \"\", \"pol\": false, \"app\": \"\", \"ver\": \"0.9\"}"u8, "10.0.0.3")!;
        Assert.False(old.CanChat);
        Assert.Equal(0, old.Outbox);
        var nu = TeacherClient.ParseHere("{\"t\":\"here\",\"pc\":3,\"ver\":\"0.9\",\"caps\":[\"chat\",\"future\"],\"out\":2}"u8, "10.0.0.3")!;
        Assert.True(nu.CanChat);
        Assert.Equal(2, nu.Outbox);
    }

    [Fact]
    public void Message_json_round_trip()
    {
        var m = new ChatMessage("id1", DateTimeOffset.FromUnixTimeMilliseconds(1765280000123), false, "Сәлем");
        Assert.Equal(m, ChatMessage.FromJson(JsonNode.Parse(m.ToJson().ToJsonString())));
        Assert.Null(ChatMessage.FromJson(JsonNode.Parse("{\"id\":\"x\",\"text\":\"\"}")));
    }
}

public class ChatHistoryTests
{
    private static ChatMessage M(int i) => new($"m{i}", DateTimeOffset.FromUnixTimeSeconds(1765280000 + i), i % 2 == 0, $"хабар {i}");

    [Fact]
    public void Keeps_last_messages_and_trims_file()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var h = new ChatHistory(dir, limit: 5, slack: 3);
        for (var i = 0; i < 23; i++) Assert.True(h.Append("Кабинет 7", 4, M(i)));
        Assert.Equal(["m18", "m19", "m20", "m21", "m22"], h.Load("Кабинет 7", 4).Select(m => m.Id));
        var path = h.PathOf("Кабинет 7", 4)!;
        Assert.EndsWith("pc-04.jsonl", path);
        Assert.InRange(File.ReadAllLines(path).Length, 5, 8);

        var again = new ChatHistory(dir, limit: 5, slack: 3);
        Assert.Equal(["m18", "m19", "m20", "m21", "m22"], again.Load("Кабинет 7", 4).Select(m => m.Id));
        Assert.Equal("хабар 22", again.Load("Кабинет 7", 4)[^1].Text);
        Assert.Empty(again.Load("Кабинет 7", 5));
        Assert.Empty(again.Load("215", 4));
    }

    [Fact]
    public void Duplicates_are_ignored_and_memory_mode_writes_nothing()
    {
        var h = new ChatHistory(null, limit: 3);
        Assert.True(h.Append("214", 1, M(1)));
        Assert.False(h.Append("214", 1, M(1)));
        for (var i = 2; i < 10; i++) h.Append("214", 1, M(i));
        Assert.Equal(3, h.Load("214", 1).Count);
        Assert.Null(h.PathOf("214", 1));
    }

    [Fact]
    public void Cabinet_names_become_safe_folder_names()
    {
        Assert.Equal("a_b_", ChatHistory.SafeName("a/b?"));
        Assert.Equal("__", ChatHistory.SafeName(".."));
    }
}

/// <summary>Teacher client + chat listener ↔ student server over loopback.</summary>
public class ChatLoopbackTests
{
    private sealed class Host : IStudentHost
    {
        public readonly List<ChatMessage> Got = [];
        public string Cabinet => "214";
        public string Password => "secret";
        public int Pc => 7;
        public bool PolicyActive => false;
        public string SaveDirectory => Path.GetTempPath();
        public string ActiveWindowTitle() => "";
        public void FileReceived(string path) { }
        public Task<byte[]> CaptureScreenAsync(bool small, int width, int quality) => Task.FromResult(Array.Empty<byte>());
        public IReadOnlyList<AppInfo> ListApps() => [];
        public int Kill(IReadOnlyList<int> pids, IReadOnlyList<string> names) => 0;
        public void SetPolicy(bool on, List<string> ban) { }
        public void ShowMessage(string text) { }
        public int Input(JsonArray events) => 0;
        public void Power(string cmd) { }
        public void ChatReceived(ChatMessage message) { lock (Got) Got.Add(message); }
        public string? OutboxPath { get; init; }
    }

    [Fact]
    public async Task Lost_pull_reply_is_redelivered_and_queue_survives_restart()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "outbox.jsonl");
        var host = new Host { OutboxPath = path };
        ChatMessage a, b;
        await using (var first = new StudentServer(host, 0, 0))
        {
            first.Start();
            (a, b) = (await first.SendChatAsync("бірінші"), await first.SendChatAsync("екінші")); // no teacher known: queued
        }
        // agent restart: same outbox file
        await using var server = new StudentServer(host, 0, 0);
        server.Start();
        Assert.Equal(2, server.OutboxCount);
        var c = new TeacherClient("214", "secret", server.TcpPort, server.UdpPort);

        // the teacher's connection dies before it reads the reply
        using (var raw = new TcpClient())
        {
            await raw.ConnectAsync(IPAddress.Loopback, server.TcpPort);
            await raw.GetStream().WriteAsync(c.Header("chatpull", new JsonObject { ["ack"] = new JsonArray() }));
            raw.Client.Close();
        }
        await Task.Delay(200);
        Assert.Equal(2, server.OutboxCount);

        var history = new ChatHistory(null);
        var pulled = (await c.ChatPullAsync("127.0.0.1"))!;
        Assert.Equal([a.Id, b.Id], pulled.Select(m => m.Id));
        Assert.Equal(2, pulled.Count(m => history.Append("214", 7, m)));
        // ack lost too: the next pull returns the same lines, history shows them once
        var again = (await c.ChatPullAsync("127.0.0.1"))!;
        Assert.Equal(0, again.Count(m => history.Append("214", 7, m)));
        Assert.Equal(2, history.Load("214", 7).Count);

        Assert.Empty((await c.ChatPullAsync("127.0.0.1", [a.Id, b.Id]))!);
        Assert.Equal(0, server.OutboxCount);
        Assert.Empty(File.ReadAllLines(path));
    }

    [Fact]
    public async Task Chat_both_directions_and_pull_fallback()
    {
        var host = new Host();
        await using var server = new StudentServer(host, 0, 0);
        server.Start();
        var incoming = new List<IncomingChat>();
        var listener = new ChatListener(() => ("214", "secret"), 0);
        listener.Received += m => { lock (incoming) incoming.Add(m); };
        listener.Start();
        var c = new TeacherClient("214", "secret", server.TcpPort, server.UdpPort) { ChatPort = listener.Port, StudentsMayWrite = false };

        var s = Assert.Single(await c.ScanAsync(TimeSpan.FromSeconds(0.4), IPAddress.Loopback));
        Assert.True(s.CanChat);
        Assert.True(server.TeacherKnown);
        Assert.False(server.ChatAllowed);

        // teacher → student
        Assert.True(await c.ChatAsync("127.0.0.1", "t1", "Сәлем, ПК-07!"));
        Assert.Equal("Сәлем, ПК-07!", Assert.Single(host.Got).Text);
        Assert.True(host.Got[0].FromTeacher);

        // student → teacher, pushed directly
        var sent = await server.SendChatAsync("Жауап: дайынмын");
        Assert.True(server.Delivered(sent.Id));
        var got = Assert.Single(incoming);
        Assert.Equal((7, "Жауап: дайынмын", sent.Id, "127.0.0.1"), (got.Pc, got.Text, got.Id, got.Ip));

        // a listener with another password rejects the line and it stays queued
        await listener.DisposeAsync();
        var wrong = new ChatListener(() => ("214", "other"), 0);
        wrong.Start();
        c.ChatPort = wrong.Port;
        c.StudentsMayWrite = true;
        await c.ScanAsync(TimeSpan.FromSeconds(0.3), IPAddress.Loopback);
        Assert.True(server.ChatAllowed);
        var queued = await server.SendChatAsync("кезекте");
        Assert.False(server.Delivered(queued.Id));
        await wrong.DisposeAsync();

        // the here reply announces it and the teacher pulls it
        var again = Assert.Single(await c.ScanAsync(TimeSpan.FromSeconds(0.3), IPAddress.Loopback));
        Assert.Equal(1, again.Outbox);
        var pulled = Assert.Single((await c.ChatPullAsync("127.0.0.1"))!);
        Assert.Equal((queued.Id, "кезекте", false), (pulled.Id, pulled.Text, pulled.FromTeacher));
        Assert.Single((await c.ChatPullAsync("127.0.0.1"))!); // kept until acknowledged
        Assert.Empty((await c.ChatPullAsync("127.0.0.1", [queued.Id]))!);
        Assert.Equal(0, server.OutboxCount);
    }
}

/// <summary>
/// Shanyraq.exe as a student in --quiet --no-autostart mode with a temporary config and private ports
/// (--echo-chat makes it answer every teacher line through its normal outgoing path).
/// </summary>
public class AgentProcessChatTests
{
    private static string? AgentExe()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        var config = dir.Parent?.Name ?? "Debug"; // ...\bin\<config>\net9.0\
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Shanyraq.sln"))) dir = dir.Parent;
        if (dir is null) return null;
        foreach (var cfg in new[] { config, "Release", "Debug" })
        {
            var p = Path.Combine(dir.FullName, "src", "Shanyraq.App", "bin", cfg, "net9.0-windows", "win-x64", "Shanyraq.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static int FreePort(SocketType type, ProtocolType proto)
    {
        using var s = new Socket(AddressFamily.InterNetwork, type, proto);
        s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)s.LocalEndPoint!).Port;
    }

    [Fact]
    public async Task Agent_exe_chats_both_directions()
    {
        var exe = AgentExe();
        Assert.True(exe is not null, "build src/Shanyraq.App first");
        var tmp = Directory.CreateTempSubdirectory().FullName;
        var cfg = Path.Combine(tmp, "agent.json");
        File.WriteAllText(cfg, "{\"student\": {\"cab\": \"test-cab\", \"pc\": 12, \"pw\": \"test-pw\"}}");
        int tcp = FreePort(SocketType.Stream, ProtocolType.Tcp), udp = FreePort(SocketType.Dgram, ProtocolType.Udp);

        var incoming = new List<IncomingChat>();
        await using var listener = new ChatListener(() => ("test-cab", "test-pw"), 0);
        listener.Received += m => { lock (incoming) incoming.Add(m); };
        listener.Start();
        var c = new TeacherClient("test-cab", "test-pw", tcp, udp) { ChatPort = listener.Port };

        using var p = Process.Start(new ProcessStartInfo(exe!, ["student", "--config", cfg, "--no-autostart", "--quiet", "--echo-chat", "--tcp-port", tcp.ToString(), "--udp-port", udp.ToString(), "--save-dir", tmp])
        { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            StudentInfo? s = null;
            for (var i = 0; i < 40 && s is null; i++)
                s = (await c.ScanAsync(TimeSpan.FromSeconds(0.25), IPAddress.Loopback)).FirstOrDefault();
            Assert.NotNull(s);
            Assert.Equal(12, s!.Pc);
            Assert.True(s.CanChat);

            Assert.True(await c.ChatAsync("127.0.0.1", "q1", "Есеп шықты ма?"));
            for (var i = 0; i < 50 && incoming.Count == 0; i++) await Task.Delay(100);
            var reply = Assert.Single(incoming);
            Assert.Equal(12, reply.Pc);
            Assert.Equal("echo: Есеп шықты ма?", reply.Text);
            Assert.False(File.Exists(Path.Combine(tmp, "agent.json.tmp")));
        }
        finally
        {
            try { p.Kill(); } catch { }
            p.WaitForExit(3000);
        }
    }
}
