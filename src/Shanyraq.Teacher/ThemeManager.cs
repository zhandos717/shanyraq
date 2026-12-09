using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

/// <summary>Swaps the palette dictionary (Themes/*.xaml, all with the same keys) at runtime.</summary>
public static class ThemeManager
{
    public sealed record Theme(string Id, string Name, string? File);

    public const string Default = "shanyraq";

    public static readonly Theme[] All =
    [
        new("shanyraq", "Шаңырақ", "Shanyraq"),
        new("kiiz", "Киіз", "Kiiz"),
        new("tun", "Түн", "Tun"),
        new("dala", "Дала", "Dala"),
        new("system", "Жүйе", null), // follows Windows: Шаңырақ when dark, Киіз when light
    ];

    public static string Current { get; private set; } = Default;

    public static bool IsDark => Application.Current.Resources["IsDark"] is true;

    static ThemeManager()
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (Current == "system" && e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
                Application.Current.Dispatcher.BeginInvoke(() => Apply("system"));
        };
    }

    public static Theme Find(string? id) => All.FirstOrDefault(t => t.Id == id) ?? All[0];

    /// <summary>The concrete palette file for a theme id ("system" resolves to a light or dark palette).</summary>
    private static string FileOf(string id) => Find(id) is { File: { } f } ? f : SystemTheme.AppsUseLight() ? "Kiiz" : "Shanyraq";

    public static ResourceDictionary Palette(string id) => new() { Source = new Uri($"pack://application:,,,/Themes/{FileOf(id)}.xaml") };

    public static void Apply(string? id)
    {
        Current = Find(id).Id;
        Application.Current.Resources.MergedDictionaries[0] = Palette(Current);
        foreach (Window w in Application.Current.Windows) UpdateTitleBar(w);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>DWMWA_USE_IMMERSIVE_DARK_MODE (20) matching the palette (affects the frame and shadow).</summary>
    public static void UpdateTitleBar(Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero) return;
        var dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(h, 20, ref dark, sizeof(int));
    }
}
