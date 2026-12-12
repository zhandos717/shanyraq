using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shanyraq.Core;

/// <summary>Protocol constants (see PROTOCOL.md).</summary>
public static class Wire
{
    public const int UdpPort = 50506;
    public const int TcpPort = 50505;

    /// <summary>Wire version reported in discovery. The teacher blocks remote control unless it equals "0.9".</summary>
    public const string Version = "0.9";

    public const int MaxHeaderBytes = 65536;
    public const int MaxClockSkewSeconds = 60;
    public const int MaxMessageChars = 600;
    public const int MaxInputEvents = 80;

    /// <summary>Largest file a student accepts; it also keeps this much free on the disk.</summary>
    public const long MaxFileBytes = 4L << 30;
    public const long MinFreeBytesAfterFile = 1L << 30;

    public static readonly byte[] Ack = "OK\n"u8.ToArray();
    public static readonly byte[] No = "NO\n"u8.ToArray();

    public static long UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public static double UnixNowExact() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    /// <summary>Serializer options accepting spaced separators; non-ASCII is escaped as \uXXXX.</summary>
    public static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };
}

/// <summary>HMAC-SHA256 request signing: hex(HMAC(pw, cab + "|" + ts)).</summary>
public static class Signer
{
    public static string Sign(string password, string cabinet, long ts) => Sign(password, cabinet, ts.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static string Sign(string password, string cabinet, string tsText)
    {
        var key = Encoding.UTF8.GetBytes(password);
        var msg = Encoding.UTF8.GetBytes(cabinet + "|" + tsText);
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, msg));
    }

    /// <summary>
    /// Verifies a request object containing "cab", "ts" and "sig" exactly as described in PROTOCOL.md:
    /// same cabinet, |now - ts| &lt; 60 s, constant-time signature compare.
    /// </summary>
    public static bool Verify(JsonObject request, string cabinet, string password, double? now = null)
    {
        if (request["cab"] is not JsonValue cabNode || cabNode.GetValueKind() != JsonValueKind.String) return false;
        if (cabNode.GetValue<string>() != cabinet) return false;
        if (request["ts"] is not JsonValue tsNode || tsNode.GetValueKind() != JsonValueKind.Number) return false;
        if (request["sig"] is not JsonValue sigNode || sigNode.GetValueKind() != JsonValueKind.String) return false;
        var tsText = tsNode.ToJsonString();
        if (!double.TryParse(tsText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ts)) return false;
        if (Math.Abs((now ?? Wire.UnixNowExact()) - ts) >= Wire.MaxClockSkewSeconds) return false;
        var expected = Encoding.ASCII.GetBytes(Sign(password, cabinet, tsText));
        var actual = Encoding.UTF8.GetBytes(sigNode.GetValue<string>());
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>Builds a signed object {cab, ts, sig, ...} (property order preserved). Legacy form: signs only cab|ts.</summary>
    public static JsonObject Signed(string cabinet, string password, long? ts = null)
    {
        var t = ts ?? Wire.UnixNow();
        return new JsonObject { ["cab"] = cabinet, ["ts"] = t, ["sig"] = Sign(password, cabinet, t) };
    }

    // ------------------------------------------------------------- v2: whole-request signature
    // "sig" alone only proves the sender knew the password at time ts, so a captured header could be replayed
    // with another command for 60 s. "sig2" covers every field of the request plus a random nonce "n";
    // receivers require it and remember nonces (see ReplayGuard). "sig" is still sent so older agents keep working.

    /// <summary>Adds cab, ts, n, sig and sig2 to <paramref name="request"/> (call after all other fields are set).</summary>
    public static JsonObject Seal(JsonObject request, string cabinet, string password, long? ts = null, string? nonce = null)
    {
        var t = ts ?? Wire.UnixNow();
        request.Remove("sig"); request.Remove("sig2");
        request["cab"] = cabinet;
        request["ts"] = t;
        request["n"] = nonce ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        request["sig"] = Sign(password, cabinet, t);
        request["sig2"] = Sign2(password, request);
        return request;
    }

    /// <summary>hex(HMAC(pw, "v2\n" + canonical JSON of the request without sig2)).</summary>
    public static string Sign2(string password, JsonObject request)
    {
        var key = Encoding.UTF8.GetBytes(password);
        var msg = Encoding.UTF8.GetBytes("v2\n" + Canonical(request, "sig2"));
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, msg));
    }

    /// <summary>Keys sorted (ordinal) at every level, no spaces, non-ASCII escaped; numbers as written.</summary>
    public static string Canonical(JsonNode? node, string? skipKey = null)
    {
        var sb = new StringBuilder();
        Write(node, skipKey, sb);
        return sb.ToString();

        static void Write(JsonNode? n, string? skip, StringBuilder sb)
        {
            switch (n)
            {
                case null: sb.Append("null"); break;
                case JsonObject o:
                    sb.Append('{');
                    var first = true;
                    foreach (var kv in o.OrderBy(k => k.Key, StringComparer.Ordinal))
                    {
                        if (kv.Key == skip) continue;
                        if (!first) sb.Append(',');
                        first = false;
                        sb.Append(JsonSerializer.Serialize(kv.Key)).Append(':');
                        Write(kv.Value, null, sb);
                    }
                    sb.Append('}');
                    break;
                case JsonArray a:
                    sb.Append('[');
                    for (var i = 0; i < a.Count; i++) { if (i > 0) sb.Append(','); Write(a[i], null, sb); }
                    sb.Append(']');
                    break;
                case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                    sb.Append(JsonSerializer.Serialize(v.GetValue<string>()));
                    break;
                case JsonValue v when v.GetValueKind() == JsonValueKind.Number:
                    var d = Json.Num(v);
                    sb.Append(d == Math.Floor(d) && Math.Abs(d) < 1e15
                        ? ((long)d).ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : d.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                    break;
                default: sb.Append(n.ToJsonString()); break;
            }
        }
    }

    /// <summary>
    /// Strict check used by every receiver: the legacy checks (cabinet, clock window) plus a valid "sig2" over the
    /// whole request and, when <paramref name="guard"/> is given, a nonce not seen before.
    /// </summary>
    public static bool VerifyRequest(JsonObject request, string cabinet, string password, ReplayGuard? guard = null, double? now = null)
    {
        if (!Verify(request, cabinet, password, now)) return false;
        if (request["sig2"] is not JsonValue s2 || s2.GetValueKind() != JsonValueKind.String) return false;
        if (request["n"] is not JsonValue nv || nv.GetValueKind() != JsonValueKind.String) return false;
        var nonce = nv.GetValue<string>();
        if (nonce.Length is < 8 or > 64) return false;
        var expected = Encoding.ASCII.GetBytes(Sign2(password, request));
        if (!CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(s2.GetValue<string>()))) return false;
        return guard is null || guard.TryUse(nonce, now ?? Wire.UnixNowExact());
    }
}

/// <summary>Remembers nonces for the signature window so a captured request cannot be sent again.</summary>
public sealed class ReplayGuard(int capacity = 100_000)
{
    private readonly Dictionary<string, double> _seen = new(StringComparer.Ordinal);
    private double _nextPrune;

    public bool TryUse(string nonce, double now)
    {
        lock (_seen)
        {
            if (now >= _nextPrune || _seen.Count >= capacity)
            {
                foreach (var k in _seen.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList()) _seen.Remove(k);
                _nextPrune = now + 10;
                if (_seen.Count >= capacity) return false; // flooded: refuse rather than forget
            }
            if (_seen.ContainsKey(nonce)) return false;
            _seen[nonce] = now + 2 * Wire.MaxClockSkewSeconds;
            return true;
        }
    }
}

/// <summary>Lenient JSON field readers mimicking int()/bool() style coercions.</summary>
public static class Json
{
    public static bool Truthy(JsonNode? n) => n switch
    {
        null => false,
        JsonValue v when v.GetValueKind() == JsonValueKind.True => true,
        JsonValue v when v.GetValueKind() == JsonValueKind.False => false,
        JsonValue v when v.GetValueKind() == JsonValueKind.Number => Num(v) != 0,
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>().Length > 0,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        _ => false,
    };

    public static int Int(JsonNode? n, int fallback)
    {
        if (n is not JsonValue v) return fallback;
        return v.GetValueKind() switch
        {
            JsonValueKind.Number => (int)Num(v),
            JsonValueKind.String when int.TryParse(v.GetValue<string>().Trim(), out var i) => i,
            JsonValueKind.True => 1,
            JsonValueKind.False => 0,
            _ => fallback,
        };
    }

    public static double Double(JsonNode? n, double fallback) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? Num(v)
        : n is JsonValue s && s.GetValueKind() == JsonValueKind.String && double.TryParse(s.GetValue<string>(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d
        : fallback;

    public static string Str(JsonNode? n, string fallback = "") => n switch
    {
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        JsonValue v => v.ToJsonString(),
        null => fallback,
        _ => n.ToJsonString(),
    };

    public static double Num(JsonValue v)
    {
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return d;
        return double.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : 0;
    }

    public static IEnumerable<JsonNode?> Items(JsonNode? n) => n is JsonArray a ? a : [];

    public static byte[] Utf8(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString(Wire.Compact));
}

internal static class ObjectExtensions
{
    public static T Also<T>(this T value, Action<T> action) { action(value); return value; }
}
