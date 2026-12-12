using System.Buffers;
using System.Text;
using System.Text.Json.Nodes;

namespace Shanyraq.Core;

/// <summary>
/// Buffered reader for the TCP framing: a "\n"-terminated line followed by raw bytes.
/// Bytes read past the newline are kept and served to the payload reads.
/// </summary>
public sealed class FrameReader(Stream stream, int bufferSize = 64 * 1024)
{
    private readonly byte[] _buf = new byte[bufferSize];
    private int _start, _end;

    public Stream Stream => stream;

    /// <summary>Reads a line including the terminating '\n' (returned without it). Null if the stream ended before '\n'.</summary>
    public async Task<byte[]?> ReadLineAsync(int maxBytes = Wire.MaxHeaderBytes, CancellationToken ct = default)
    {
        var line = new ArrayBufferWriter<byte>(256);
        while (true)
        {
            var span = _buf.AsSpan(_start, _end - _start);
            var nl = span.IndexOf((byte)'\n');
            if (nl >= 0)
            {
                line.Write(span[..nl]);
                _start += nl + 1;
                return line.WrittenSpan.ToArray();
            }
            line.Write(span);
            _start = _end = 0;
            if (line.WrittenCount >= maxBytes) return null;
            var n = await stream.ReadAsync(_buf.AsMemory(), ct).ConfigureAwait(false);
            if (n == 0) return null;
            _end = n;
        }
    }

    /// <summary>Reads up to destination.Length bytes, using buffered bytes first. 0 = end of stream.</summary>
    public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken ct = default)
    {
        if (_end > _start)
        {
            var n = Math.Min(destination.Length, _end - _start);
            _buf.AsMemory(_start, n).CopyTo(destination);
            _start += n;
            return n;
        }
        return await stream.ReadAsync(destination, ct).ConfigureAwait(false);
    }

    /// <summary>Fills the whole destination; returns the number of bytes read (less on early EOF).</summary>
    public async Task<int> ReadExactAsync(Memory<byte> destination, CancellationToken ct = default)
    {
        var got = 0;
        while (got < destination.Length)
        {
            var n = await ReadAsync(destination[got..], ct).ConfigureAwait(false);
            if (n == 0) break;
            got += n;
        }
        return got;
    }

    /// <summary>Copies exactly <paramref name="count"/> bytes to <paramref name="target"/>; returns bytes copied.</summary>
    public async Task<long> CopyToAsync(Stream target, long count, CancellationToken ct = default, Action? onChunk = null)
    {
        var tmp = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            long got = 0;
            while (got < count)
            {
                var n = await ReadAsync(tmp.AsMemory(0, (int)Math.Min(tmp.Length, count - got)), ct).ConfigureAwait(false);
                if (n == 0) break;
                await target.WriteAsync(tmp.AsMemory(0, n), ct).ConfigureAwait(false);
                got += n;
                onChunk?.Invoke();
            }
            return got;
        }
        finally { ArrayPool<byte>.Shared.Return(tmp); }
    }
}

public static class Frames
{
    /// <summary>Header line: compact JSON + "\n" (non-ASCII escaped as \uXXXX).</summary>
    public static byte[] Header(JsonObject header)
    {
        var json = header.ToJsonString(Wire.Compact);
        var bytes = new byte[Encoding.UTF8.GetByteCount(json) + 1];
        Encoding.UTF8.GetBytes(json, bytes);
        bytes[^1] = (byte)'\n';
        return bytes;
    }

    public static JsonObject? ParseHeader(byte[] line)
    {
        try { return JsonNode.Parse(line) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>"OK &lt;size&gt;\n" + data as a single buffer (one send).</summary>
    public static byte[] Blob(ReadOnlySpan<byte> data)
    {
        var head = Encoding.ASCII.GetBytes($"OK {data.Length}\n");
        var buf = new byte[head.Length + data.Length];
        head.CopyTo(buf, 0);
        data.CopyTo(buf.AsSpan(head.Length));
        return buf;
    }

    /// <summary>Parses "OK &lt;size&gt;"; returns -1 if not a valid blob reply.</summary>
    public static long ParseBlobLine(byte[] line)
    {
        var parts = Encoding.ASCII.GetString(line).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && parts[0] == "OK" && long.TryParse(parts[1], out var n) && n >= 0 ? n : -1;
    }

    /// <summary>Capability advertised in "here": the agent understands "if" on "screen" (empty blob = frame unchanged).</summary>
    public const string UnchangedCap = "nc";

    /// <summary>Stable frame tag: 64-bit FNV-1a of the JPEG bytes, lowercase hex.</summary>
    public static string Tag(ReadOnlySpan<byte> data)
    {
        var h = 14695981039346656037UL;
        foreach (var b in data) { h ^= b; h *= 1099511628211UL; }
        return h.ToString("x16");
    }
}
