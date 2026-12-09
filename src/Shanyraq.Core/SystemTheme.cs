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
}
