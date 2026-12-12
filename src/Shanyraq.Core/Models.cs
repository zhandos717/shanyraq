using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Shanyraq.Core;

/// <summary>A student's "here" reply. <see cref="Ip"/> is the datagram source address.
/// <see cref="Caps"/> lists optional features ("chat"); <see cref="Outbox"/> is the number of chat lines waiting for the teacher; <see cref="AppVersion"/> is the build ("av", empty for older agents).</summary>
public sealed record StudentInfo(int Pc, string Ip, string Mac, bool Policy, string App, string Version, IReadOnlyList<string>? Caps = null, int Outbox = 0, string AppVersion = "")
{
    /// <summary>The agent accepts "update" (teacher sends its own exe).</summary>
    public bool CanUpdate => Caps?.Contains(SelfUpdate.Cap) == true && CanEncrypt;
    public bool CanChat => Caps?.Contains(ChatWire.Cap) == true;
    /// <summary>The agent answers "screen" with an empty blob when the frame is unchanged ("if" tag).</summary>
    public bool CanSkipUnchanged => Caps?.Contains(Frames.UnchangedCap) == true;
    /// <summary>Version 2 agent: commands must go over <see cref="SecureChannel"/>.</summary>
    public bool CanEncrypt => Caps?.Contains(SecureChannel.Cap) == true;
}

public sealed record AppInfo(int Pid, string Name, string Title)
{
    public JsonObject ToJson() => new() { ["pid"] = Pid, ["name"] = Name, ["title"] = Title };

    public static AppInfo? FromJson(JsonNode? n) => n is JsonObject o
        ? new AppInfo(Json.Int(o["pid"], 0), Json.Str(o["name"]), Json.Str(o["title"]))
        : null;
}

/// <summary>Screen presets used by the teacher UI (string key → max width, JPEG quality).</summary>
public static class Presets
{
    public static readonly (string Key, int W, int Q)[] Quality =
    [
        ("QFast", 960, 50),
        ("QMedium", 1280, 70),
        ("QHigh", 1920, 85),
        ("QFull", 0, 92),
    ];

    public static readonly (string Key, double Interval)[] Speeds =
    [
        ("SLight", 0.5),
        ("SMedium", 0.25),
        ("SFast", 0.12),
    ];

    public static readonly (string Key, double Scale, int Q)[] TileQuality =
    [
        ("TLight", 0.9, 40),
        ("TMedium", 1.25, 55),
        ("THigh", 1.8, 70),
    ];
}

/// <summary>Process-name rules shared by kill/policy.</summary>
public static class AppNames
{
    public static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "svchost", "csrss", "winlogon", "lsass", "services", "system", "dwm", "smss",
        "wininit", "python", "pythonw", "applicationframehost", "searchhost", "shellexperiencehost",
        "textinputhost", "startmenuexperiencehost", "runtimebroker", "ctfmon", "sihost", "fontdrvhost",
        "registry", "idle", "securityhealthsystray", "taskhostw",
        // the C# agent itself
        "shanyraq.agent",
    };

    public static string Normalize(string? name)
    {
        var s = (name ?? "").Replace('\\', '/');
        var b = s[(s.LastIndexOf('/') + 1)..].Trim().ToLowerInvariant();
        return b.EndsWith(".exe", StringComparison.Ordinal) ? b[..^4] : b;
    }

    public static List<string> NormalizeBanList(IEnumerable<string?> names) =>
        names.Select(Normalize).Where(n => n.Length > 0 && !Protected.Contains(n)).Distinct().ToList();
}

public static class Net
{
    /// <summary>Primary IPv4: the local address the OS would use to reach 10.255.255.255.</summary>
    public static string LocalIp()
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(new IPEndPoint(IPAddress.Parse("10.255.255.255"), 1));
            return ((IPEndPoint)s.LocalEndPoint!).Address.ToString();
        }
        catch { return "127.0.0.1"; }
    }

    /// <summary>MAC of the NIC owning <see cref="LocalIp"/>, formatted as ("aa:bb:cc:dd:ee:ff").</summary>
    public static string LocalMac()
    {
        try
        {
            var ip = LocalIp();
            NetworkInterface? best = null;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (nic.GetPhysicalAddress().GetAddressBytes().Length != 6) continue;
                if (nic.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == ip)) { best = nic; break; }
                best ??= nic.OperationalStatus == OperationalStatus.Up ? nic : null;
            }
            return best is null ? "" : string.Join(":", best.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("x2")));
        }
        catch { return ""; }
    }

    /// <summary>Wake-on-LAN magic packet to 255.255.255.255 and the /24 broadcast, ports 9 and 7.</summary>
    public static void Wake(string mac)
    {
        var raw = Convert.FromHexString(mac.Replace(":", "").Replace("-", ""));
        if (raw.Length != 6) throw new ArgumentException("bad MAC", nameof(mac));
        var pkt = new byte[6 + 16 * 6];
        pkt.AsSpan(0, 6).Fill(0xFF);
        for (var i = 0; i < 16; i++) raw.CopyTo(pkt, 6 + i * 6);
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
        var dests = new List<string> { "255.255.255.255" };
        var ip = LocalIp();
        if (ip != "127.0.0.1") dests.Add(ip[..ip.LastIndexOf('.')] + ".255");
        foreach (var d in dests)
            foreach (var port in new[] { 9, 7 })
                try { s.SendTo(pkt, new IPEndPoint(IPAddress.Parse(d), port)); } catch { }
    }
}
