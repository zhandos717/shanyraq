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

    /// <summary>Builds a signed object {cab, ts, sig, ...} (property order preserved).</summary>
    public static JsonObject Signed(string cabinet, string password, long? ts = null)
    {
        var t = ts ?? Wire.UnixNow();
        return new JsonObject { ["cab"] = cabinet, ["ts"] = t, ["sig"] = Sign(password, cabinet, t) };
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
