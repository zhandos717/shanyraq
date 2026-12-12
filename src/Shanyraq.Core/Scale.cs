namespace Shanyraq.Core;

/// <summary>
/// How the teacher refreshes thumbnails for many PCs: only cards on screen are fetched, the number of parallel
/// requests grows with them (6–24), every PC's refresh interval grows with the class size, and small cards get
/// smaller frames.
/// </summary>
public static class ThumbPolicy
{
    public static int Concurrency(int visible) => Math.Clamp(visible / 4, 6, 24);

    /// <summary>Seconds between two refreshes of the same PC: 2 s up to 24 online PCs, then +1 s per 25, at most 12 s.</summary>
    public static double Interval(int online) => Math.Min(12, 2 + Math.Max(0, online - 24) / 25.0);

    /// <summary>Request parameters for a card of <paramref name="cardWidth"/> device-independent pixels.</summary>
    public static (bool Small, int W, int Q, int Decode) Frame(double cardWidth) =>
        cardWidth < 200 ? (false, 320, 50, 240) : cardWidth < 300 ? (true, 640, 60, 360) : (false, 960, 65, 520);
}

/// <summary>Wall view paging: tiles per page and the default speed/quality preset for a number of screens.</summary>
public static class WallPolicy
{
    public const int PageSize = 30;

    /// <summary>Index into <see cref="Presets.Speeds"/> (0 light … 2 fast) for the screens on one page.</summary>
    public static int SpeedFor(int screens) => screens <= 6 ? 2 : screens <= 16 ? 1 : 0;

    public static int Pages(int screens) => Math.Max(1, (screens + PageSize - 1) / PageSize);

    /// <summary>Index into <see cref="Presets.TileQuality"/> (0 light, 1 medium, 2 high).</summary>
    public static int QualityFor(int screens) => screens <= 9 ? 2 : screens <= 20 ? 1 : 0;
}

/// <summary>Outcome of a command sent to many PCs.</summary>
public sealed record BulkResult<T>(int Total, IReadOnlyList<T> Ok, IReadOnlyList<T> Failed);

public static class Bulk
{
    /// <summary>Default number of PCs contacted at the same time.</summary>
    public const int Concurrency = 32;

    /// <summary>
    /// Runs <paramref name="op"/> for every item with at most <paramref name="concurrency"/> in flight; reports
    /// (done, total) after each item. Exceptions count as failures.
    /// </summary>
    public static async Task<BulkResult<T>> RunAsync<T>(IReadOnlyList<T> items, Func<T, CancellationToken, Task<bool>> op,
        IProgress<(int Done, int Total)>? progress = null, int concurrency = Concurrency, CancellationToken ct = default)
    {
        var ok = new List<T>();
        var failed = new List<T>();
        var done = 0;
        using var gate = new SemaphoreSlim(Math.Max(1, concurrency));
        await Task.WhenAll(items.Select(async item =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            bool success;
            try { success = await op(item, ct).ConfigureAwait(false); }
            catch { success = false; }
            finally { gate.Release(); }
            lock (ok) (success ? ok : failed).Add(item);
            progress?.Report((Interlocked.Increment(ref done), items.Count));
        })).ConfigureAwait(false);
        return new BulkResult<T>(items.Count, ok, failed);
    }
}

/// <summary>A PC whose thumbnail the teacher keeps fresh (implemented by the teacher's card view model).</summary>
public interface IThumbItem
{
    string Ip { get; }
    bool CanSkipUnchanged { get; }
    /// <summary>Tag and request parameters of the frame currently shown (null = none).</summary>
    string? FrameTag { get; set; }
    string? FrameKey { get; set; }
    DateTime FrameAt { get; set; }
}

/// <summary>Counters of one refresh round.</summary>
public sealed record ThumbRound(int Due, int Fetched, int Unchanged, int Failed, long Bytes, TimeSpan Elapsed);

/// <summary>One refresh round over the cards on screen, following <see cref="ThumbPolicy"/>.</summary>
public static class ThumbScheduler
{
    /// <summary>
    /// Fetches every item of <paramref name="visible"/> whose frame is older than the interval for <paramref name="online"/>
    /// PCs (oldest first), with bounded parallelism; agents with cap "nc" skip the transfer when nothing changed.
    /// <paramref name="onFrame"/> gets each new JPEG (on a pool thread) with the width to decode it to.
    /// </summary>
    public static async Task<ThumbRound> RunRoundAsync(TeacherClient client, IReadOnlyList<IThumbItem> visible, int online, double cardWidth,
        Action<IThumbItem, byte[], int> onFrame, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var now = DateTime.UtcNow;
        var interval = TimeSpan.FromSeconds(ThumbPolicy.Interval(online));
        var due = visible.Where(v => now - v.FrameAt >= interval).OrderBy(v => v.FrameAt).ToList();
        var (small, w, q, decode) = ThumbPolicy.Frame(cardWidth);
        var key = $"{small}/{w}/{q}";
        int fetched = 0, unchanged = 0, failed = 0;
        long bytes = 0;
        await Bulk.RunAsync(due, async (item, token) =>
        {
            var ifTag = item.CanSkipUnchanged && item.FrameKey == key ? item.FrameTag : null;
            (byte[]? Data, bool Unchanged) r;
            try { r = await client.GetScreenIfChangedAsync(item.Ip, small, w, q, ifTag, token).ConfigureAwait(false); }
            catch (Exception) when (!token.IsCancellationRequested) { r = (null, false); }
            var (data, same) = r;
            item.FrameAt = DateTime.UtcNow;
            if (same) { Interlocked.Increment(ref unchanged); return true; }
            if (data is null) { Interlocked.Increment(ref failed); return false; }
            Interlocked.Increment(ref fetched);
            Interlocked.Add(ref bytes, data.Length);
            (item.FrameTag, item.FrameKey) = (Frames.Tag(data), key);
            onFrame(item, data, decode);
            return true;
        }, null, ThumbPolicy.Concurrency(visible.Count), ct).ConfigureAwait(false);
        return new ThumbRound(due.Count, fetched, unchanged, failed, bytes, sw.Elapsed);
    }
}
