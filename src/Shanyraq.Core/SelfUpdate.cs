using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Shanyraq.Core;

/// <summary>Version of the running Shanyraq build (CI sets it with -p:Version=&lt;tag&gt;; local builds are 1.0.0).</summary>
public static class AppVersion
{
    /// <summary>"1.2.1" — AssemblyInformationalVersion without the "+commit" suffix.</summary>
    public static string Current { get; } = Normalize(
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(AppVersion).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");

    /// <summary>"v1.2.1+abc" → "1.2.1"; blanks → "".</summary>
    public static string Normalize(string? v)
    {
        var s = (v ?? "").Trim();
        if (s.IndexOf('+') is var plus and >= 0) s = s[..plus];
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        return s;
    }

    /// <summary>
    /// Semver-ish compare: numeric dot parts (missing parts are 0), a "-pre" suffix sorts before the release.
    /// Unparsable or empty versions sort lowest. Returns &lt;0, 0, &gt;0.
    /// </summary>
    public static int Compare(string? a, string? b)
    {
        var (na, pa) = Parse(a);
        var (nb, pb) = Parse(b);
        if (na is null || nb is null) return (na is null ? 0 : 1) - (nb is null ? 0 : 1);
        for (var i = 0; i < Math.Max(na.Length, nb.Length); i++)
        {
            var c = (i < na.Length ? na[i] : 0).CompareTo(i < nb.Length ? nb[i] : 0);
            if (c != 0) return c;
        }
        if (pa.Length == 0 || pb.Length == 0) return (pa.Length == 0 ? 1 : 0) - (pb.Length == 0 ? 1 : 0);
        return string.CompareOrdinal(pa, pb);
    }

    /// <summary>True when <paramref name="candidate"/> is strictly newer than <paramref name="than"/>.</summary>
    public static bool IsNewer(string? candidate, string? than) => Compare(candidate, than) > 0;

    private static (long[]? Nums, string Pre) Parse(string? v)
    {
        var s = Normalize(v);
        var pre = "";
        if (s.IndexOf('-') is var dash and >= 0) (s, pre) = (s[..dash], s[(dash + 1)..]);
        if (s.Length == 0) return (null, "");
        var parts = s.Split('.');
        var nums = new long[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out nums[i])) return (null, "");
        return (nums, pre);
    }
}

/// <summary>A GitHub release (only what the updater needs).</summary>
public sealed record ReleaseInfo(string Version, string AssetUrl, long AssetSize, string? Sha256)
{
    /// <summary>
    /// Parses the JSON of GET /repos/{owner}/{repo}/releases/latest; null when it is not a usable release
    /// (no tag, draft/prerelease, or no asset named <paramref name="assetName"/>). <see cref="Sha256"/> comes from the
    /// asset's "digest" ("sha256:&lt;hex&gt;") when GitHub provides it.
    /// </summary>
    public static ReleaseInfo? Parse(string json, string assetName = SelfUpdate.AssetName)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject r) return null;
            if (Json.Truthy(r["draft"]) || Json.Truthy(r["prerelease"])) return null;
            var version = AppVersion.Normalize(Json.Str(r["tag_name"]));
            if (version.Length == 0) return null;
            foreach (var n in Json.Items(r["assets"]))
            {
                if (n is not JsonObject a || !string.Equals(Json.Str(a["name"]), assetName, StringComparison.OrdinalIgnoreCase)) continue;
                var url = Json.Str(a["browser_download_url"]);
                if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
                var digest = Json.Str(a["digest"]);
                string? sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && digest.Length == 7 + 64 ? digest[7..].ToLowerInvariant() : null;
                return new ReleaseInfo(version, url, (long)Json.Double(a["size"], 0), sha);
            }
            return null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }
}

/// <summary>
/// Over-the-air update: the teacher downloads the latest GitHub release, students get the teacher's own exe over the
/// LAN (TCP "update", PROTOCOL.md). The swap renames the running exe to *.old (Windows allows that), moves the new file
/// into place and starts it.
/// </summary>
public static class SelfUpdate
{
    public const string AssetName = "Shanyraq.exe";
    public const string LatestUrl = "https://api.github.com/repos/zhandos717/shanyraq/releases/latest";
    /// <summary>Capability in "here": the agent accepts the "update" command.</summary>
    public const string Cap = "upd";
    /// <summary>A real single-file build is ~70 MB; anything below this is not Shanyraq.exe.</summary>
    public const long MinDownloadBytes = 10L << 20;
    /// <summary>Largest exe a student accepts over the LAN.</summary>
    public const long MaxLanBytes = 300L << 20;

    /// <summary>Starts the new exe (path, arguments). Replaced in tests.</summary>
    public static void DefaultLauncher(string exe, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();
    }

    public static string OldPath(string exe) => exe + ".old";

    /// <summary>Deletes the *.old left by an earlier update (best effort: it may still be locked for a moment).</summary>
    public static void CleanupOld(string? exe)
    {
        if (string.IsNullOrEmpty(exe)) return;
        try { if (File.Exists(OldPath(exe))) File.Delete(OldPath(exe)); } catch { }
    }

    /// <summary>Starts with "MZ" (a Windows executable).</summary>
    public static bool LooksLikeExe(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            Span<byte> b = stackalloc byte[2];
            return f.Read(b) == 2 && b[0] == 'M' && b[1] == 'Z';
        }
        catch { return false; }
    }

    /// <summary>Lowercase hex SHA-256 of a file.</summary>
    public static async Task<string> Sha256Async(string path, CancellationToken ct = default)
    {
        await using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        return Convert.ToHexString(await SHA256.HashDataAsync(f, ct).ConfigureAwait(false)).ToLowerInvariant();
    }

    /// <summary>A fresh temp name next to the exe (same volume, so the final move is a rename).</summary>
    public static string TempPathNextTo(string exe) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(exe))!, $"{Path.GetFileNameWithoutExtension(exe)}.update-{Guid.NewGuid():N}.tmp");

    /// <summary>
    /// Replaces <paramref name="currentExePath"/> with <paramref name="newFilePath"/> and starts it with
    /// <paramref name="restartArgs"/>. The caller exits afterwards. On any failure the original exe is put back and
    /// the exception is rethrown (the new file is left where it was, or deleted if it had already been moved).
    /// </summary>
    public static Task ApplyAsync(string newFilePath, string currentExePath, IReadOnlyList<string> restartArgs, Action<string, IReadOnlyList<string>>? launcher = null)
    {
        launcher ??= DefaultLauncher;
        var exe = Path.GetFullPath(currentExePath);
        var old = OldPath(exe);
        if (!File.Exists(newFilePath)) throw new FileNotFoundException("update file missing", newFilePath);
        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);
        var moved = false;
        try
        {
            File.Move(newFilePath, exe);
            moved = true;
            launcher(exe, restartArgs);
        }
        catch
        {
            try
            {
                if (moved && File.Exists(exe)) File.Delete(exe);
                File.Move(old, exe, overwrite: true);
            }
            catch { }
            throw;
        }
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ GitHub
    public static HttpClient NewHttpClient(TimeSpan? timeout = null)
    {
        var http = new HttpClient { Timeout = timeout ?? TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Shanyraq", AppVersion.Current.Length > 0 ? AppVersion.Current : "0"));
        return http;
    }

    /// <summary>Latest release, or null on any failure (schools are often offline).</summary>
    public static async Task<ReleaseInfo?> CheckLatestAsync(HttpClient? http = null, CancellationToken ct = default)
    {
        try
        {
            using var own = http is null ? NewHttpClient() : null;
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var res = await (http ?? own!).SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            return ReleaseInfo.Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch { return null; }
    }

    /// <summary>
    /// Checks a downloaded file: plausible size, "MZ", and the SHA-256 when the release provides one.
    /// Returns null when fine, otherwise the reason.
    /// </summary>
    public static async Task<string?> VerifyAsync(string path, long expectedSize, string? sha256, long minSize = MinDownloadBytes, CancellationToken ct = default)
    {
        var len = new FileInfo(path).Length;
        if (len < minSize) return $"file too small ({len} bytes)";
        if (expectedSize > 0 && len != expectedSize) return $"size {len} != {expectedSize}";
        if (!LooksLikeExe(path)) return "not an executable";
        if (sha256 is not null && !string.Equals(await Sha256Async(path, ct).ConfigureAwait(false), sha256, StringComparison.OrdinalIgnoreCase)) return "SHA-256 mismatch";
        return null;
    }

    /// <summary>Downloads the release asset next to <paramref name="exe"/> and verifies it; returns the temp file path.</summary>
    public static async Task<string> DownloadAsync(ReleaseInfo release, string exe, IProgress<(long Done, long Total)>? progress = null, CancellationToken ct = default)
    {
        var tmp = TempPathNextTo(exe);
        try
        {
            using var http = NewHttpClient(TimeSpan.FromMinutes(30));
            using var res = await http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            var total = res.Content.Headers.ContentLength ?? release.AssetSize;
            if (total > MaxLanBytes) throw new InvalidDataException("asset too large");
            await using (var src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buf = new byte[1 << 16];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await f.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    done += n;
                    if (done > MaxLanBytes) throw new InvalidDataException("asset too large");
                    progress?.Report((done, total));
                }
            }
            if (await VerifyAsync(tmp, release.AssetSize, release.Sha256, ct: ct).ConfigureAwait(false) is { } why) throw new InvalidDataException(why);
            return tmp;
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }
}
