using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Shanyraq.Core;

namespace Shanyraq.Core.Tests;

public class SigningTests
{
    // Vectors computed with the bundled Python 3 running the exact sign() from synyp_zhelisi.py:
    //   hmac.new(pw.encode(), f"{cab}|{ts}".encode(), hashlib.sha256).hexdigest()
    [Theory]
    [InlineData("secret", "214", 1700000000L, "36489f82883b85ab0ccdbf0788ed9d06a2d4854bcb352c6a8fbb27d1447f40f4")]
    [InlineData("Құпия-сөз", "Кабинет 7", 1765280000L, "3287ebb5f997651129a2bd68f72ad9dab6ed4d22a99ce892cb155730ce6d0777")]
    public void Sign_matches_python(string pw, string cab, long ts, string expected) =>
        Assert.Equal(expected, Signer.Sign(pw, cab, ts));

    [Fact]
    public void Verify_accepts_python_formatted_header()
    {
        // json.dumps() output of the Python teacher: spaces after separators, ensure_ascii escapes.
        var line = "{\"cab\": \"\\u041a\\u0430\\u0431\\u0438\\u043d\\u0435\\u0442 7\", \"ts\": 1765280000, \"sig\": \"3287ebb5f997651129a2bd68f72ad9dab6ed4d22a99ce892cb155730ce6d0777\", \"cmd\": \"msg\", \"text\": \"\\u0421\\u04d9\\u043b\\u0435\\u043c\"}";
        var h = Frames.ParseHeader(Encoding.ASCII.GetBytes(line))!;
        Assert.True(Signer.Verify(h, "Кабинет 7", "Құпия-сөз", now: 1765280030));
        Assert.Equal("Сәлем", Json.Str(h["text"]));
    }

    [Fact]
    public void Verify_rejects_skew_wrong_cab_and_wrong_password()
    {
        var h = Signer.Signed("214", "secret", 1700000000);
        Assert.True(Signer.Verify(Reparse(h), "214", "secret", now: 1700000059.9));
        Assert.False(Signer.Verify(Reparse(h), "214", "secret", now: 1700000060));
        Assert.False(Signer.Verify(Reparse(h), "214", "secret", now: 1699999940));
        Assert.False(Signer.Verify(Reparse(h), "215", "secret", now: 1700000000));
        Assert.False(Signer.Verify(Reparse(h), "214", "other", now: 1700000000));
    }

    private static JsonObject Reparse(JsonObject o) => (JsonObject)JsonNode.Parse(o.ToJsonString())!;
}

public class FramingTests
{
    [Fact]
    public void Header_is_single_ascii_line_and_round_trips()
    {
        var c = new TeacherClient("Кабинет 7", "pw");
        var bytes = c.Header("file", new JsonObject { ["name"] = "сурет.png", ["size"] = 12345 });
        Assert.Equal((byte)'\n', bytes[^1]);
        Assert.Equal(1, bytes.Count(b => b == '\n'));
        Assert.All(bytes, b => Assert.True(b < 128)); // non-ASCII escaped like Python ensure_ascii
        var h = Frames.ParseHeader(bytes[..^1])!;
        Assert.Equal("file", Json.Str(h["cmd"]));
        Assert.Equal("сурет.png", Json.Str(h["name"]));
        Assert.Equal(12345, Json.Int(h["size"], 0));
        Assert.True(Signer.Verify(h, "Кабинет 7", "pw"));
    }

    [Fact]
    public async Task FrameReader_keeps_bytes_after_newline()
    {
        var payload = Enumerable.Range(0, 200_000).Select(i => (byte)i).ToArray();
        var ms = new MemoryStream([.. Encoding.ASCII.GetBytes("{\"a\":1}\n"), .. payload]);
        var r = new FrameReader(ms, 1024);
        Assert.Equal("{\"a\":1}", Encoding.ASCII.GetString((await r.ReadLineAsync())!));
        var dst = new MemoryStream();
        Assert.Equal(payload.Length, await r.CopyToAsync(dst, payload.Length));
        Assert.Equal(payload, dst.ToArray());
    }

    [Fact]
    public async Task Blob_round_trip()
    {
        var data = Encoding.UTF8.GetBytes("[{\"pid\": 1, \"name\": \"блокнот\", \"title\": \"x\"}]");
        var r = new FrameReader(new MemoryStream(Frames.Blob(data)));
        var line = (await r.ReadLineAsync())!;
        Assert.Equal(data.Length, Frames.ParseBlobLine(line));
        var buf = new byte[data.Length];
        Assert.Equal(data.Length, await r.ReadExactAsync(buf));
        Assert.Equal(data, buf);
        Assert.Equal(-1, Frames.ParseBlobLine("NO"u8.ToArray()));
        Assert.Equal(-1, Frames.ParseBlobLine("OK"u8.ToArray()));
    }

    [Fact]
    public void Name_rules_match_python()
    {
        Assert.Equal(["steam", "discord"], AppNames.NormalizeBanList(["Steam.EXE", @"C:\x\discord.exe", "steam", "explorer", " ", "python"]));
        Assert.Equal("a.txt", StudentServer.AppNames_SafeName("../../a.txt"));
        var dir = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(dir, "a.txt"), "");
        File.WriteAllText(Path.Combine(dir, "a (1).txt"), "");
        Assert.Equal(Path.Combine(dir, "a (2).txt"), StudentServer.UniquePath(Path.Combine(dir, "a.txt")));
    }

    [Fact]
    public void Config_preserves_unknown_keys()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "c.json");
        File.WriteAllText(path, "{\"license\": \"X\", \"student\": {\"cab\": \"214\", \"pc\": 3, \"pw\": \"p\"}}");
        var c = ShanyraqConfig.Load(path);
        Assert.Equal(new ShanyraqConfig.StudentSettings("214", 3, "p"), c.Student);
        c.Policy = (true, ["steam"]);
        c.Save();
        var again = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("X", Json.Str(again["license"]));
        Assert.True(ShanyraqConfig.Load(path).Policy.On);
    }

    [Fact]
    public void Config_migrates_from_legacy_file()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        string legacy = Path.Combine(dir, ".synyp_zhelisi.json"), path = Path.Combine(dir, ".shanyraq.json");
        File.WriteAllText(legacy, "{\"teacher\": {\"cab\": \"214\", \"pw\": \"p\"}, \"blocklist\": [\"steam\"]}");
        var c = ShanyraqConfig.Load(path, legacy);
        Assert.Equal("214", c.Teacher!.Cab);
        c.Enforce = true;
        c.Save();
        Assert.True(File.Exists(path));
        Assert.DoesNotContain("enforce", File.ReadAllText(legacy)); // legacy file untouched
        Assert.Equal(["steam"], ShanyraqConfig.Load(path, legacy).Blocklist);
    }
}

/// <summary>C# teacher client ↔ C# student server over loopback with a fake host.</summary>
public class LoopbackTests
{
    private sealed class FakeHost : IStudentHost
    {
        public string Cabinet => "214";
        public string Password => "secret";
        public int Pc => 7;
        public bool PolicyActive { get; set; }
        public string SaveDirectory { get; } = Directory.CreateTempSubdirectory().FullName;
        public string? LastMessage, LastFile, LastPower;
        public JsonArray? LastEvents;
        public string ActiveWindowTitle() => "Блокнот";
        public void FileReceived(string path) => LastFile = path;
        public Task<byte[]> CaptureScreenAsync(bool small, int w, int q) => Task.FromResult(Encoding.ASCII.GetBytes($"{small}:{w}:{q}"));
        public IReadOnlyList<AppInfo> ListApps() => [new(42, "notepad", "Блокнот")];
        public int Kill(IReadOnlyList<int> pids, IReadOnlyList<string> names) => pids.Count + names.Count;
        public void SetPolicy(bool on, List<string> ban) => PolicyActive = on && ban.Count > 0;
        public void ShowMessage(string text) => LastMessage = text;
        public int Input(JsonArray events) { LastEvents = events; return events.Count; }
        public void Power(string cmd) => LastPower = cmd;
    }

    [Fact]
    public async Task All_commands_round_trip()
    {
        var host = new FakeHost();
        await using var server = new StudentServer(host, 0, 0);
        server.Start();
        var c = new TeacherClient("214", "secret", server.TcpPort, server.UdpPort);
        const string ip = "127.0.0.1";

        var found = await c.ScanAsync(TimeSpan.FromSeconds(0.5), IPAddress.Loopback);
        var s = Assert.Single(found);
        Assert.Equal(7, s.Pc);
        Assert.Equal("Блокнот", s.App);
        Assert.Equal("0.9", s.Version);

        Assert.Empty(await new TeacherClient("214", "wrong", server.TcpPort, server.UdpPort).ScanAsync(TimeSpan.FromSeconds(0.3), IPAddress.Loopback));
        Assert.Null(await new TeacherClient("214", "wrong", server.TcpPort, server.UdpPort).GetAppsAsync(ip));

        Assert.Equal("False:960:50", Encoding.ASCII.GetString((await c.GetScreenAsync(ip, false, 960, 50))!));
        Assert.Equal("True:1280:70", Encoding.ASCII.GetString((await c.GetScreenAsync(ip, true))!));
        Assert.Equal("Блокнот", Assert.Single((await c.GetAppsAsync(ip))!).Title);
        Assert.Equal(3, await c.KillAsync(ip, [1, 2], ["x"]));
        Assert.True(await c.PolicyAsync(ip, true, ["Steam.exe"]));
        Assert.True(host.PolicyActive);
        Assert.True(await c.MessageAsync(ip, new string('ә', 700)));
        Assert.Equal(600, host.LastMessage!.Length);
        Assert.Equal(2, await c.InputAsync(ip, [new JsonObject { ["t"] = "move", ["x"] = 0.5, ["y"] = 0.5 }, new JsonObject { ["t"] = "char", ["c"] = "ә" }]));
        Assert.True(await c.SendCommandAsync(ip, "lock"));
        await Task.Delay(100);
        Assert.Equal("lock", host.LastPower);

        var src = Path.Combine(Directory.CreateTempSubdirectory().FullName, "тапсырма.bin");
        var bytes = new byte[300_000];
        Random.Shared.NextBytes(bytes);
        await File.WriteAllBytesAsync(src, bytes);
        Assert.True(await c.SendFileAsync(ip, src));
        Assert.True(await c.SendFileAsync(ip, src));
        await Task.Delay(100);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(host.SaveDirectory, "тапсырма.bin")));
        Assert.True(File.Exists(Path.Combine(host.SaveDirectory, "тапсырма (1).bin")));
    }
}
