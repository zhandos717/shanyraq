using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Shanyraq.Core;

/// <summary>Windows app light/dark preference (Settings → Personalization → Colors).</summary>
[SupportedOSPlatform("windows")]
public static class SystemTheme
{
    public static bool AppsUseLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v != 0;
        }
        catch { return false; }
    }

    /// <summary>The user's Windows accent colour as 0xRRGGBB (Settings → Personalization → Colors); Windows default blue if unknown.</summary>
    public static int AccentRgb()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (k?.GetValue("AccentColor") is int abgr) // stored as 0xAABBGGRR
                return (abgr & 0xFF) << 16 | (abgr >> 8 & 0xFF) << 8 | (abgr >> 16 & 0xFF);
        }
        catch { }
        return 0x0078D4;
    }
}