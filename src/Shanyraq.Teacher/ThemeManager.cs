using Shanyraq.Core;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Shanyraq.Teacher;

#pragma warning disable WPF0001 // ThemeMode (Fluent) is marked experimental in .NET 9

/// <summary>
/// Windows 11 look: WPF's built-in Fluent theme via <see cref="Application.ThemeMode"/> ("System" follows Windows
/// light/dark; the accent is the user's Windows accent colour), Mica behind main windows, acrylic behind dialogs.
/// </summary>
public static class ThemeManager
{
    public sealed record Theme(string Id, string Key)
    {
        public string Name => L.T(Key);
    }

    public static readonly Theme[] All = [new("system", "ThemeSystem"), new("light", "ThemeLight"), new("dark", "ThemeDark")];

    public static string Current { get; private set; } = "system";

    /// <summary>Unknown ids (also the old palettes: shanyraq, kiiz, tun, dala) map to "system".</summary>
    public static Theme Find(string? id) => All.FirstOrDefault(t => t.Id == id) ?? All[0];

    public static void Apply(string? id)
    {
        Current = Find(id).Id;
        var app = Application.Current;
        app.ThemeMode = Current switch { "light" => ThemeMode.Light, "dark" => ThemeMode.Dark, _ => ThemeMode.System };
        EnsureStyles(app.Resources);
    }

    private static bool _styled;

    /// <summary>Button styles derived from Fluent's (built once: they only reference theme brushes dynamically).</summary>
    private static void EnsureStyles(ResourceDictionary res)
    {
        if (_styled) return;
        _styled = true;
        var glyph = (DataTemplate)res["GlyphContent"];
        var baseStyle = (Style)(res["DefaultButtonStyle"] ?? Application.Current.FindResource(typeof(Button)));
        Style Derived(Style basedOn, params (DependencyProperty P, object V)[] setters)
        {
            var s = new Style(typeof(Button), basedOn);
            s.Setters.Add(new Setter(ContentControl.ContentTemplateProperty, glyph));
            foreach (var (p, v) in setters) s.Setters.Add(new Setter(p, v));
            return s;
        }
        res[typeof(Button)] = Derived(baseStyle);
        res["Primary"] = Derived((Style)res["AccentButtonStyle"]);
        res["Quiet"] = Derived(baseStyle, (Control.BackgroundProperty, Brushes.Transparent), (Control.BorderBrushProperty, Brushes.Transparent));
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>DWMWA_SYSTEMBACKDROP_TYPE: 2 = Mica (main windows), 3 = acrylic (dialogs). No effect before Windows 11 22H2.</summary>
    public static void SetBackdrop(Window w, bool dialog)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero) return;
        var type = dialog ? 3 : 2;
        DwmSetWindowAttribute(h, 38, ref type, sizeof(int));
    }
}
