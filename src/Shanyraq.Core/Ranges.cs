using System.Net;

namespace Shanyraq.Core;

/// <summary>
/// Address ranges the teacher probes with unicast "discover" (PCs in other subnets/VLANs, if routed).
/// Accepted forms, separated by commas, semicolons or new lines:
/// "10.0.6.0/24" (host addresses of the network), "10.0.7.10-10.0.7.90", "10.0.7.10-90", "10.0.8.15".
/// </summary>
public static class IpRanges
{
    /// <summary>At most this many addresses are probed (a /20).</summary>
    public const int MaxAddresses = 4096;

    public static IEnumerable<string> Split(string text) =>
        text.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>True when every entry parses.</summary>
    public static bool IsValid(IEnumerable<string> entries, out string bad)
    {
        foreach (var e in entries)
            if (!TryParse(e, out _)) { bad = e; return false; }
        bad = "";
        return true;
    }

    /// <summary>All addresses of the entries (unparseable ones skipped), without duplicates, capped at <see cref="MaxAddresses"/>.</summary>
    public static List<IPAddress> Expand(IEnumerable<string> entries)
    {
        var seen = new HashSet<uint>();
        var list = new List<IPAddress>();
        foreach (var e in entries)
        {
            if (!TryParse(e, out var r)) continue;
            for (var a = r.First; a <= r.Last && list.Count < MaxAddresses; a++)
            {
                if (seen.Add(a)) list.Add(ToIp(a));
                if (a == uint.MaxValue) break;
            }
        }
        return list;
    }

    public static bool TryParse(string entry, out (uint First, uint Last) range)
    {
        range = default;
        var s = entry.Trim();
        if (s.Length == 0) return false;
        var slash = s.IndexOf('/');
        if (slash > 0)
        {
            if (!TryIp(s[..slash], out var net) || !int.TryParse(s[(slash + 1)..], out var bits) || bits is < 16 or > 32) return false;
            var mask = bits == 32 ? uint.MaxValue : ~(uint.MaxValue >> bits);
            var first = net & mask;
            var last = first | ~mask;
            range = bits >= 31 ? (first, last) : (first + 1, last - 1); // skip network and broadcast addresses
            return true;
        }
        var dash = s.IndexOf('-');
        if (dash > 0)
        {
            if (!TryIp(s[..dash], out var a)) return false;
            var tail = s[(dash + 1)..].Trim();
            uint b;
            if (byte.TryParse(tail, out var lastOctet)) b = (a & 0xFFFFFF00) | lastOctet;
            else if (!TryIp(tail, out b)) return false;
            if (b < a || b - a >= MaxAddresses) return false;
            range = (a, b);
            return true;
        }
        if (!TryIp(s, out var one)) return false;
        range = (one, one);
        return true;
    }

    private static bool TryIp(string s, out uint value)
    {
        value = 0;
        var parts = s.Trim().Split('.');
        if (parts.Length != 4) return false;
        foreach (var p in parts)
        {
            if (!byte.TryParse(p, out var b)) return false;
            value = (value << 8) | b;
        }
        return true;
    }

    private static IPAddress ToIp(uint a) => new([(byte)(a >> 24), (byte)(a >> 16), (byte)(a >> 8), (byte)a]);
}

/// <summary>PC number lists typed by the teacher: "1-15", "1–15, 20, 22-25".</summary>
public static class PcRanges
{
    public static List<int>? Parse(string text)
    {
        var result = new SortedSet<int>();
        foreach (var raw in text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var part = raw.Replace('–', '-').Replace('—', '-');
            var dash = part.IndexOf('-', 1);
            if (dash > 0)
            {
                if (!int.TryParse(part[..dash], out var a) || !int.TryParse(part[(dash + 1)..], out var b) || a < 0 || b < a || b - a > 1000) return null;
                for (var i = a; i <= b; i++) result.Add(i);
            }
            else if (int.TryParse(part, out var n) && n >= 0) result.Add(n);
            else return null;
        }
        return result.Count > 0 ? [.. result] : null;
    }

    /// <summary>Compact text for a list: [1,2,3,5] → "1–3, 5".</summary>
    public static string Format(IEnumerable<int> pcs)
    {
        var list = pcs.Distinct().Order().ToList();
        var parts = new List<string>();
        for (var i = 0; i < list.Count;)
        {
            var j = i;
            while (j + 1 < list.Count && list[j + 1] == list[j] + 1) j++;
            parts.Add(j > i ? $"{list[i]}–{list[j]}" : list[i].ToString());
            i = j + 1;
        }
        return string.Join(", ", parts);
    }
}
