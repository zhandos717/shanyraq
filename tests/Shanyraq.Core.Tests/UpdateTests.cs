using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Shanyraq.Core;

namespace Shanyraq.Core.Tests;

public class AppVersionTests
{
    [Theory]
    [InlineData("1.2.1", "1.2.0", 1)]
    [InlineData("2.0.0", "1.9.9", 1)]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("v1.2.1", "1.2.1+abcdef", 0)]
    [InlineData("1.10.0", "1.9.0", 1)]
    [InlineData("1.2.1-beta", "1.2.1", -1)]
    [InlineData("1.0.0", "", 1)]
    [InlineData("garbage", "0.0.1", -1)]
    public void Compare(string a, string b, int sign)
    {
        Assert.Equal(sign, Math.Sign(AppVersion.Compare(a, b)));
        Assert.Equal(-sign, Math.Sign(AppVersion.Compare(b, a)));
    }

    [Fact]
    public void Current_has_no_commit_suffix()
    {
        Assert.DoesNotContain("+", AppVersion.Current);
        Assert.True(AppVersion.Compare(AppVersion.Current, "0.0.1") > 0);
        Assert.Equal("1.2.1", AppVersion.Normalize("v1.2.1+0123abc"));
    }
}

public class ReleaseParsingTests
{
    private const string Sample = """
        {"url":"https://api.github.com/repos/zhandos717/shanyraq/releases/1","tag_name":"v1.3.0","name":"v1.3.0","draft":false,"prerelease":false,
         "assets":[
          {"name":"notes.txt","size":10,"browser_download_url":"https://github.com/zhandos717/shanyraq/releases/download/v1.3.0/notes.txt"},
          {"name":"Shanyraq.exe","size":73400320,"digest":"sha256:ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef0123456789",
           "browser_download_url":"https://github.com/zhandos717/shanyraq/releases/download/v1.3.0/Shanyraq.exe"}]}
        """;

    [Fact]
    public void Parses_tag_asset_and_digest()
    {
        var r = ReleaseInfo.Parse(Sample)!;
        Assert.Equal("1.3.0", r.Version);
        Assert.Equal(73400320, r.AssetSize);
        Assert.EndsWith("/v1.3.0/Shanyraq.exe", r.AssetUrl);
        Assert.Equal("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", r.Sha256);
    }

    [Fact]
    public void Missing_digest_asset_or_bad_json()
    {
        var noDigest = Sample.Replace("\"digest\":\"sha256:ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef0123456789\",", "");
        Assert.Null(ReleaseInfo.Parse(noDigest)!.Sha256);
        Assert.Null(ReleaseInfo.Parse(Sample.Replace("\"Shanyraq.exe\"", "\"Other.exe\"")));
        Assert.Null(ReleaseInfo.Parse(Sample.Replace("\"prerelease\":false", "\"prerelease\":true")));
        Assert.Null(ReleaseInfo.Parse("{\"message\":\"Not Found\"}"));
        Assert.Null(ReleaseInfo.Parse("<html>"));
    }
}

public class SelfUpdateSwapTests
{
    private static (string Dir, string Exe, string New) Files()
    {
        var dir = Directory.CreateTempSubdirectory("shanyraq-upd").FullName;
        var exe = Path.Combine(dir, "Shanyraq.exe");
        File.WriteAllText(exe, "old");
        var nw = SelfUpdate.TempPathNextTo(exe);
        File.WriteAllText(nw, "new");
        return (dir, exe, nw);
    }

    [Fact]
    public async Task Swap_moves_new_file_in_and_launches_it()
    {
        var (_, exe, nw) = Files();
        (string Exe, IReadOnlyList<string> Args)? launched = null;
        await SelfUpdate.ApplyAsync(nw, exe, ["student", "--no-autostart"], (e, a) => launched = (e, a));
        Assert.Equal("new", File.ReadAllText(exe));
        Assert.Equal("old", File.ReadAllText(SelfUpdate.OldPath(exe)));
        Assert.False(File.Exists(nw));
        Assert.Equal(exe, launched!.Value.Exe);
        Assert.Equal(["student", "--no-autostart"], launched.Value.Args);
        SelfUpdate.CleanupOld(exe);
        Assert.False(File.Exists(SelfUpdate.OldPath(exe)));
    }

    [Fact]
    public async Task Launch_failure_rolls_back()
    {
        var (_, exe, nw) = Files();
        await Assert.ThrowsAsync<InvalidOperationException>(() => SelfUpdate.ApplyAsync(nw, exe, [], (_, _) => throw new InvalidOperationException("no")));
        Assert.Equal("old", File.ReadAllText(exe));
        Assert.False(File.Exists(SelfUpdate.OldPath(exe)));
    }

    [Fact]
    public async Task Missing_new_file_leaves_exe_alone()
    {
        var (_, exe, nw) = Files();
        File.Delete(nw);
        await Assert.ThrowsAsync<FileNotFoundException>(() => SelfUpdate.ApplyAsync(nw, exe, [], (_, _) => { }));
        Assert.Equal("old", File.ReadAllText(exe));
    }

    [Fact]
    public async Task Verify_checks_size_mz_and_digest()
    {
        var dir = Directory.CreateTempSubdirectory("shanyraq-ver").FullName;
        var f = Path.Combine(dir, "a.tmp");
        var bytes = new byte[4096];
        RandomNumberGenerator.Fill(bytes);
        bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
        await File.WriteAllBytesAsync(f, bytes);
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Assert.Null(await SelfUpdate.VerifyAsync(f, bytes.Length, sha, minSize: 1000));
        Assert.Null(await SelfUpdate.VerifyAsync(f, bytes.Length, null, minSize: 1000));
        Assert.NotNull(await SelfUpdate.VerifyAsync(f, bytes.Length, new string('0', 64), minSize: 1000));
        Assert.NotNull(await SelfUpdate.VerifyAsync(f, bytes.Length, sha)); // < 10 MB
        bytes[0] = 0;
        await File.WriteAllBytesAsync(f, bytes);
        Assert.NotNull(await SelfUpdate.VerifyAsync(f, bytes.Length, null, minSize: 1000));
    }
}

/// <summary>"update" over loopback: only from a pinned teacher over the encrypted channel, verified, newer.</summary>
public class UpdateCommandTests
{
    private sealed class Host : IStudentHost
    {
        public string Cabinet => "214";
        public string Password => "secret";
        public int Pc => 3;
        public bool PolicyActive => false;
        public string SaveDirectory { get; } = Directory.CreateTempSubdirectory().FullName;
        public string? UpdateDirectory { get; } = Directory.CreateTempSubdirectory("shanyraq-agent").FullName;
        public (string Path, string Ver)? Received;
        public byte[]? ReceivedBytes;
        public string ActiveWindowTitle() => "";
        public void FileReceived(string path) { }
        public Task<byte[]> CaptureScreenAsync(bool small, int width, int quality) => Task.FromResult(Array.Empty<byte>());
        public IReadOnlyList<AppInfo> ListApps() => [];
        public int Kill(IReadOnlyList<int> pids, IReadOnlyList<string> names) => 0;
        public void SetPolicy(bool on, List<string> ban) { }
        public void ShowMessage(string text) { }
        public int Input(JsonArray events) => 0;
        public void Power(string cmd) { }
        public void UpdateReceived(string newExePath, string version)
        {
            // stands in for SelfUpdate.ApplyAsync + exit: the test process keeps running
            ReceivedBytes = File.ReadAllBytes(newExePath);
            Received = (newExePath, version);
        }
    }

    private static string FakeExe(bool mz = true)
    {
        var bytes = new byte[200_000];
        RandomNumberGenerator.Fill(bytes);
        if (mz) { bytes[0] = (byte)'M'; bytes[1] = (byte)'Z'; } else bytes[0] = (byte)'X';
        var p = Path.Combine(Directory.CreateTempSubdirectory("shanyraq-src").FullName, "Shanyraq.exe");
        File.WriteAllBytes(p, bytes);
        return p;
    }

    private static TeacherTrust PinnedTo(TeacherIdentity id) =>
        new([new TrustedTeacher(id.PublicKeyBase64, id.Fingerprint, "T", DateTimeOffset.UtcNow)]);

    private static async Task<(Host Host, StudentServer Server, TeacherClient Client)> StartAsync(TeacherTrust trust, TeacherIdentity id, bool legacy = false)
    {
        var host = new Host();
        var server = new StudentServer(host, 0, 0, IPAddress.Loopback, trust) { OwnVersion = "1.2.0", Legacy = legacy };
        server.Start();
        var client = new TeacherClient("214", "secret", server.TcpPort, server.UdpPort) { Identity = id };
        var found = Assert.Single(await client.ScanAsync(TimeSpan.FromSeconds(0.5), IPAddress.Loopback));
        Assert.Equal("1.2.0", found.AppVersion);
        Assert.Equal(!legacy, found.CanUpdate);
        return (host, server, client);
    }

    [Fact]
    public async Task Pinned_teacher_with_valid_newer_exe_is_accepted()
    {
        var id = TeacherIdentity.CreateEphemeral("T");
        var (host, server, client) = await StartAsync(PinnedTo(id), id);
        await using var _ = server;
        var exe = FakeExe();
        Assert.True(await client.UpdateAsync("127.0.0.1", exe, "1.3.0"));
        for (var i = 0; i < 50 && host.Received is null; i++) await Task.Delay(20);
        Assert.Equal("1.3.0", host.Received!.Value.Ver);
        Assert.Equal(File.ReadAllBytes(exe), host.ReceivedBytes);
        Assert.Equal(Path.GetFullPath(host.UpdateDirectory!), Path.GetDirectoryName(host.Received.Value.Path));
    }

    [Fact]
    public async Task Bad_hash_old_version_and_non_exe_are_refused()
    {
        var id = TeacherIdentity.CreateEphemeral("T");
        var (host, server, client) = await StartAsync(PinnedTo(id), id);
        await using var _ = server;
        var exe = FakeExe();
        Assert.False(await client.UpdateAsync("127.0.0.1", exe, "1.3.0", sha256: new string('a', 64)));
        Assert.False(await client.UpdateAsync("127.0.0.1", exe, "1.2.0"));
        Assert.False(await client.UpdateAsync("127.0.0.1", exe, "1.1.9"));
        Assert.False(await client.UpdateAsync("127.0.0.1", FakeExe(mz: false), "1.3.0"));
        await Task.Delay(100);
        Assert.Null(host.Received);
        Assert.Empty(Directory.GetFiles(host.UpdateDirectory!)); // temp files cleaned up
    }

    [Fact]
    public async Task Unpinned_teacher_is_refused()
    {
        var pinned = TeacherIdentity.CreateEphemeral("PINNED");
        var other = TeacherIdentity.CreateEphemeral("OTHER");
        var (host, server, client) = await StartAsync(PinnedTo(pinned), other);
        await using var _ = server;
        Assert.False(await client.UpdateAsync("127.0.0.1", FakeExe(), "1.3.0"));

        // nothing pinned yet: trust on first use pins the key, but never for an update
        var (host2, server2, client2) = await StartAsync(new TeacherTrust(), other);
        await using var __ = server2;
        Assert.False(await client2.UpdateAsync("127.0.0.1", FakeExe(), "1.3.0"));
        await Task.Delay(100);
        Assert.Null(host.Received);
        Assert.Null(host2.Received);
    }

    [Fact]
    public async Task Plaintext_agent_never_takes_an_update()
    {
        var id = TeacherIdentity.CreateEphemeral("T");
        var (host, server, client) = await StartAsync(PinnedTo(id), id, legacy: true);
        await using var _ = server;
        // the client refuses to send in plaintext; force it through to check the agent side too
        Assert.False(await client.UpdateAsync("127.0.0.1", FakeExe(), "1.3.0"));
        client.LegacyPeers.Clear();
        bool forced;
        try { forced = await client.UpdateAsync("127.0.0.1", FakeExe(), "1.3.0"); } catch (Exception) { forced = false; }
        Assert.False(forced);
        var raw = new TeacherClient("214", "secret", server.TcpPort, server.UdpPort) { LegacyPeers = new() { ["127.0.0.1"] = 0 } };
        Assert.Null(await raw.GetBlobAsync("127.0.0.1", "update", new JsonObject { ["size"] = 10, ["sha256"] = new string('a', 64), ["ver"] = "9.0.0" }));
        await Task.Delay(100);
        Assert.Null(host.Received);
    }
}
