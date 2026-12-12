using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Shanyraq.Core;
using Xunit.Abstractions;

namespace Shanyraq.Core.Tests;

public class CabinetConfigTests
{
    private static string TempConfig(string json)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "c.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Old_teacher_config_becomes_one_cabinet_with_its_known_pcs()
    {
        var c = ShanyraqConfig.Load(TempConfig("{\"teacher\": {\"cab\": \"214\", \"pw\": \"p\"}, \"known\": {\"10.0.0.5\": {\"pc\": 5, \"mac\": \"aa\"}}, \"x\": 1}"));
        var cab = Assert.Single(c.Cabinets);
        Assert.Equal(("214", "p"), (cab.Cab, cab.Pw));
        Assert.Empty(cab.Sections);
        Assert.Equal((5, "aa"), cab.Known["10.0.0.5"]);
        Assert.Null(c.Root["cabinets"]); // nothing written until a cabinet is saved
    }

    [Fact]
    public void Sections_round_trip_and_unknown_keys_survive()
    {
        var path = TempConfig("{\"teacher\": {\"cab\": \"214\", \"pw\": \"p\"}, \"license\": \"L\"}");
        var c = ShanyraqConfig.Load(path);
        c.SaveCabinet(new CabinetConfig("214", "p") { Sections = [new("1-топ", "#0078D4", [3, 1, 2, 2])] });
        c.SaveCabinet(new CabinetConfig("215", "q"));
        // a newer version adds a key to a cabinet entry: it must be kept by our next save
        ((JsonObject)((JsonArray)c.Root["cabinets"]!)[0]!)["future"] = "keep";
        c.Save();

        var again = ShanyraqConfig.Load(path);
        again.SaveCabinet(new CabinetConfig("214", "p2") { Sections = [new("1-топ", "#0078D4", [1, 2, 3]), new("A", "", [9])] });
        var stored = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("L", Json.Str(stored["license"]));
        Assert.Equal("keep", Json.Str(stored["cabinets"]![0]!["future"]));
        var cabs = ShanyraqConfig.Load(path).Cabinets;
        Assert.Equal(["214", "215"], cabs.Select(x => x.Cab));
        Assert.Equal("p2", cabs[0].Pw);
        Assert.Equal([1, 2, 3], cabs[0].Sections[0].Pcs.Order());
        Assert.Equal("A", cabs[0].Sections[1].Name);

        again.RemoveCabinet("215");
        Assert.Single(ShanyraqConfig.Load(path).Cabinets);
    }

    [Fact]
    public void Broken_section_entries_are_skipped()
    {
        var c = ShanyraqConfig.Load(TempConfig("{\"cabinets\": [{\"cab\": \"1\", \"pw\": \"p\", \"sections\": [{\"name\": \"\"}, 5, {\"name\": \"B\", \"pcs\": [\"4\", -1, \"x\"]}]}, {\"pw\": \"no cab\"}]}"));
        var s = Assert.Single(Assert.Single(c.Cabinets).Sections);
        Assert.Equal("B", s.Name);
        Assert.Equal([4], s.Pcs);
    }

    [Fact]
    public void Role_and_scan_ranges_are_stored()
    {
        var path = TempConfig("{}");
        var c = ShanyraqConfig.Load(path);
        Assert.Null(c.Role);
        c.Update(_ => { c.Role = "student"; c.ScanRanges = ["10.0.6.0/24"]; });
        var again = ShanyraqConfig.Load(path);
        Assert.Equal("student", again.Role);
        Assert.Equal(["10.0.6.0/24"], again.ScanRanges);
        again.Root["role"] = "admin";
        Assert.Null(again.Role);
    }
}

public class RangeTests
{
    [Fact]
    public void Ip_ranges_expand()
    {
        Assert.Equal(254, IpRanges.Expand(["10.0.6.0/24"]).Count);
        Assert.Equal("10.0.6.1", IpRanges.Expand(["10.0.6.77/24"])[0].ToString());
        Assert.Equal(["10.0.7.10", "10.0.7.11", "10.0.7.12"], IpRanges.Expand(["10.0.7.10-12"]).Select(a => a.ToString()));
        Assert.Equal(3, IpRanges.Expand(["10.0.7.10-10.0.7.12", "10.0.7.11"]).Count);
        Assert.Single(IpRanges.Expand(["192.168.5.9"]));
        Assert.Equal(IpRanges.MaxAddresses, IpRanges.Expand(["10.0.0.0/16"]).Count);
        Assert.False(IpRanges.IsValid(["10.0.0.0/8"], out var bad));
        Assert.Equal("10.0.0.0/8", bad);
        Assert.False(IpRanges.TryParse("10.0.0.300", out _));
        Assert.False(IpRanges.TryParse("10.0.0.9-3", out _));
        Assert.Equal(["a", "b"], IpRanges.Split(" a,\nb ;"));
    }

    [Fact]
    public void Pc_ranges_parse_and_format()
    {
        Assert.Equal([1, 2, 3, 4, 5, 9], PcRanges.Parse("1–5, 9")!);
        Assert.Equal([3, 4], PcRanges.Parse("4 3 3")!);
        Assert.Equal([7, 8], PcRanges.Parse("7-8")!);
        Assert.Null(PcRanges.Parse("5-1"));
        Assert.Null(PcRanges.Parse("a"));
        Assert.Null(PcRanges.Parse(""));
        Assert.Equal("1–3, 5, 9–10", PcRanges.Format([10, 9, 5, 1, 2, 3]));
    }
}

public class RoleTests
{
    [Fact]
    public void Command_line_saved_role_and_old_configs_decide_the_role()
    {
        Assert.Equal("student", Roles.Resolve(["student"], "teacher", true, false));
        Assert.Equal("teacher", Roles.Resolve(["teacher", "--tray"], "student", false, true));
        Assert.Equal("student", Roles.Resolve(["--config", "x.json", "--no-autostart", "--quiet"], null, false, false)); // old agent command line
        Assert.Equal("teacher", Roles.Resolve(["--demo"], "student", false, true));
        Assert.Equal("teacher", Roles.Resolve(["--tray"], "teacher", false, false));
        Assert.Equal("student", Roles.Resolve([], null, false, true)); // old agent config, new exe
        Assert.Equal("teacher", Roles.Resolve([], null, true, false)); // old teacher config
        Assert.Null(Roles.Resolve([], null, false, false)); // first run: ask
        Assert.Null(Roles.Resolve([], null, true, true)); // both configured, nothing saved: ask
        Assert.Null(Roles.Resolve(["--screenshot", "a.png", "--view", "role"], "teacher", true, false));
    }

    [Fact]
    public void Beacon_parsing_and_role_suggestion()
    {
        var p = Beacon.TeacherPacket("214", "T-PC", "id1");
        var t = Beacon.Parse(p, "10.0.0.2")!;
        Assert.Equal(("214", Wire.Version, "T-PC", "id1", "10.0.0.2"), (t.Cab, t.Version, t.Host, t.Id, t.Ip));
        Assert.Null(Beacon.Parse("{\"t\":\"here\",\"cab\":\"214\"}"u8, "x"));
        Assert.Null(Beacon.Parse("{\"t\":\"teacher\",\"cab\":\"\"}"u8, "x"));
        Assert.Null(Beacon.Parse("not json"u8, "x"));
        Assert.True(Beacon.IsWho(Beacon.WhoPacket));
        Assert.Null(TeacherFinder.SuggestRole([]));
        Assert.Equal("student", TeacherFinder.SuggestRole([t]));
        Assert.Equal("215", TeacherFinder.SuggestCabinet([t, t with { Cab = "215", Id = "a" }, t with { Cab = "215", Id = "b" }]));
    }

    [Fact]
    public async Task Finder_hears_a_teacher_beacon_and_its_answer_to_who()
    {
        int port = FreeUdpPort(), port2 = FreeUdpPort();
        // beacon announces to the finder's port; the finder asks "who" at the beacon's port
        await using var beacon = new TeacherBeacon(() => "214", port, new IPEndPoint(IPAddress.Loopback, port2));
        await using var finder = new TeacherFinder(port2, new IPEndPoint(IPAddress.Loopback, port));
        var found = new TaskCompletionSource<TeacherSeen>();
        finder.Found += t => found.TrySetResult(t);
        finder.Start();
        beacon.Start();
        var t = await found.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("214", t.Cab);
        Assert.Equal(beacon.Id, t.Id);
        Assert.Equal(Roles.Student, TeacherFinder.SuggestRole(finder.Teachers));
    }

    [Fact]
    public async Task Student_server_ignores_teacher_beacons_and_who()
    {
        await using var server = new StudentServer(new LoadHost(1), 0, 0, IPAddress.Loopback);
        server.Start();
        using var s = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        foreach (var packet in new[] { Beacon.TeacherPacket("load", "T", "x"), Beacon.WhoPacket })
            await s.SendAsync(packet, new IPEndPoint(IPAddress.Loopback, server.UdpPort));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await s.ReceiveAsync(cts.Token));
        // still answers a real discover
        var found = await new TeacherClient("load", "pw", server.TcpPort, server.UdpPort).ScanAsync(TimeSpan.FromSeconds(1), IPAddress.Loopback);
        Assert.Single(found);
        Assert.True(found[0].CanSkipUnchanged);
    }

    internal static int FreeUdpPort()
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)s.LocalEndPoint!).Port;
    }
}

/// <summary>A student whose screen is a fixed ~20 KB "JPEG" that changes when <see cref="Changed"/> is called.</summary>
internal sealed class LoadHost(int pc) : IStudentHost
{
    private byte[] _frame = Frame(pc, 0);
    private int _version;
    public string Cabinet => "load";
    public string Password => "pw";
    public int Pc => pc;
    public bool PolicyActive => false;
    public string SaveDirectory => Path.GetTempPath();
    public string ActiveWindowTitle() => "Word";
    public void FileReceived(string path) { }
    public Task<byte[]> CaptureScreenAsync(bool small, int width, int quality) => Task.FromResult(_frame);
    public IReadOnlyList<AppInfo> ListApps() => [];
    public int Kill(IReadOnlyList<int> pids, IReadOnlyList<string> names) => 0;
    public void SetPolicy(bool on, List<string> ban) { }
    public void ShowMessage(string text) { }
    public int Input(JsonArray events) => 0;
    public void Power(string cmd) { }
    public void Changed() => _frame = Frame(pc, ++_version);
    private static byte[] Frame(int pc, int v) { var b = new byte[20_000]; new Random(pc * 1000 + v).NextBytes(b); return b; }
}

internal sealed class ThumbItem(string ip, bool canSkip) : IThumbItem
{
    public string Ip { get; } = ip;
    public bool CanSkipUnchanged { get; } = canSkip;
    public string? FrameTag { get; set; }
    public string? FrameKey { get; set; }
    public DateTime FrameAt { get; set; } = DateTime.MinValue;
}

/// <summary>
/// 200 in-process students on 127.0.0.2…127.0.0.201 (all loopback on Windows), on private ports: discovery by unicast
/// sweep (the "other subnets" path), thumbnail rounds with the adaptive policy, the "unchanged" shortcut, and a bulk command.
/// </summary>
public class LoadTests(ITestOutputHelper output)
{
    private const int N = 200;

    [Fact]
    public async Task Two_hundred_students_are_discovered_and_refreshed()
    {
        int tcp = FreeTcpPort(), udp = RoleTests.FreeUdpPort();
        var hosts = Enumerable.Range(1, N).Select(i => new LoadHost(i)).ToList();
        var servers = new List<StudentServer>();
        try
        {
            for (var i = 0; i < N; i++)
            {
                var srv = new StudentServer(hosts[i], tcp, udp, IPAddress.Parse($"127.0.0.{i + 2}"));
                srv.Start();
                servers.Add(srv);
            }
            var client = new TeacherClient("load", "pw", tcp, udp);
            var sweep = IpRanges.Expand(["127.0.0.2-201"]);

            var sw = Stopwatch.StartNew();
            var found = await client.ScanAsync(sweep, broadcast: false, TimeSpan.FromSeconds(1.5));
            var firstReply = sw.Elapsed;
            Assert.Equal(N, found.Count);
            Assert.Equal(Enumerable.Range(1, N), found.Select(f => f.Pc).Order());
            output.WriteLine($"discovery: {found.Count} students answered one sweep of {sweep.Count} addresses (listen window 1.5 s)");

            // all 200 cards "on screen": worst case for the thumbnail loop
            var items = found.Select(f => (IThumbItem)new ThumbItem(f.Ip, f.CanSkipUnchanged)).ToList();
            var frames = 0;
            var r1 = await ThumbScheduler.RunRoundAsync(client, items, N, 232, (_, _, _) => Interlocked.Increment(ref frames));
            output.WriteLine($"thumbs round 1: {r1.Fetched} fetched, {r1.Failed} failed, {r1.Bytes / 1024} KB in {r1.Elapsed.TotalMilliseconds:F0} ms (concurrency {ThumbPolicy.Concurrency(N)}, interval {ThumbPolicy.Interval(N):F1} s)");
            Assert.Equal(N, r1.Fetched);
            Assert.Equal(N, frames);

            foreach (var it in items) it.FrameAt = DateTime.MinValue; // due again
            for (var i = 0; i < 20; i++) hosts[i].Changed();
            var r2 = await ThumbScheduler.RunRoundAsync(client, items, N, 232, (_, _, _) => { });
            output.WriteLine($"thumbs round 2 (20 changed): {r2.Fetched} fetched, {r2.Unchanged} unchanged, {r2.Bytes / 1024} KB in {r2.Elapsed.TotalMilliseconds:F0} ms");
            Assert.Equal(20, r2.Fetched);
            Assert.Equal(N - 20, r2.Unchanged);

            var r3 = await ThumbScheduler.RunRoundAsync(client, items, N, 232, (_, _, _) => { });
            Assert.Equal(0, r3.Due); // interval not over yet

            sw.Restart();
            var done = 0;
            var bulk = await Bulk.RunAsync(found, (f, ct) => client.MessageAsync(f.Ip, "test", ct), new Progress<(int Done, int Total)>(p => done = Math.Max(done, p.Done)));
            output.WriteLine($"bulk message to {N}: {bulk.Ok.Count} ok, {bulk.Failed.Count} failed in {sw.ElapsedMilliseconds} ms");
            Assert.Equal(N, bulk.Ok.Count);
            Assert.True(r1.Elapsed < TimeSpan.FromSeconds(10), "first thumbnail round too slow");
            Assert.True(firstReply < TimeSpan.FromSeconds(3));
        }
        finally
        {
            await Task.WhenAll(servers.Select(s => s.DisposeAsync().AsTask()));
        }
    }

    [Fact]
    public void Policies_scale_with_the_class()
    {
        Assert.Equal(6, ThumbPolicy.Concurrency(10));
        Assert.Equal(24, ThumbPolicy.Concurrency(300));
        Assert.Equal(2, ThumbPolicy.Interval(20));
        Assert.Equal(10, ThumbPolicy.Interval(224));
        Assert.Equal(12, ThumbPolicy.Interval(1000));
        Assert.Equal(320, ThumbPolicy.Frame(160).W);
        Assert.True(ThumbPolicy.Frame(232).Small);
        Assert.Equal(8, WallPolicy.Pages(240));
        Assert.Equal(0, WallPolicy.SpeedFor(30));
        Assert.Equal(2, WallPolicy.SpeedFor(4));
    }

    [Fact]
    public async Task Bulk_limits_parallelism_and_reports_failures()
    {
        var inFlight = 0;
        var peak = 0;
        var reports = 0;
        var r = await Bulk.RunAsync(Enumerable.Range(0, 100).ToList(), async (i, _) =>
        {
            var now = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref peak, now);
            await Task.Delay(5);
            Interlocked.Decrement(ref inFlight);
            if (i % 10 == 0) throw new IOException();
            return i % 10 != 1;
        }, new SyncProgress(() => Interlocked.Increment(ref reports)), concurrency: 8);
        Assert.True(peak <= 8);
        Assert.Equal(80, r.Ok.Count);
        Assert.Equal(20, r.Failed.Count);
        Assert.Equal(100, reports);
    }

    private sealed class SyncProgress(Action a) : IProgress<(int, int)> { public void Report((int, int) value) => a(); }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
    }

    private static int FreeTcpPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }
}
