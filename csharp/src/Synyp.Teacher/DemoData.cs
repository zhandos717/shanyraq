using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Synyp.Core;

namespace Synyp.Teacher;

/// <summary>Fake classroom for --demo (UI preview and screenshots). No network traffic.</summary>
internal static class DemoData
{
    private static readonly string[] Apps_ =
    [
        "Microsoft Word — Шығарма.docx", "Google Chrome — Kundelik.kz", "Scratch 3.0", "PowerPoint — Жоба",
        "Python IDLE — esep.py", "Excel — Кесте", "Paint", "GeoGebra", "Chrome — Wikipedia", "Блокнот", "", "",
    ];

    public static void Fill(Classroom room)
    {
        for (var i = 1; i <= 12; i++)
        {
            var s = room.Add($"192.168.1.{100 + i}", i, $"aa:bb:cc:00:00:{i:x2}");
            var online = i is not (6 or 11);
            if (online) (s.Seen, s.App, s.Ver) = (DateTime.UtcNow.AddHours(1), Apps_[i - 1], i == 9 ? "0.8" : Wire.Version);
            s.Pol = online && i % 4 == 0;
            s.Refresh();
            if (online) s.Thumb = Imaging.Decode(Screen(s, 480)!);
            s.Selected = i is 2 or 3;
        }
    }

    public static List<AppInfo> Apps() =>
    [
        new(4120, "WINWORD", "Шығарма.docx - Word"),
        new(5532, "chrome", "Kundelik.kz - Google Chrome"),
        new(7710, "Scratch 3", "Scratch 3.0"),
        new(8824, "steam", "Steam"),
    ];

    /// <summary>Renders a fake desktop for the student as a JPEG.</summary>
    public static byte[]? Screen(StudentVm s, int width)
    {
        const int W = 1280, H = 720;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var hue = (s.Pc * 37) % 360;
            dc.DrawRectangle(new LinearGradientBrush(Hsv(hue, 0.55, 0.45), Hsv(hue + 40, 0.6, 0.2), 35), null, new Rect(0, 0, W, H));
            var win = new Rect(120 + s.Pc * 9 % 80, 70 + s.Pc * 13 % 60, 860, 520);
            dc.DrawRoundedRectangle(Brushes.White, null, win, 10, 10);
            dc.DrawRoundedRectangle(new SolidColorBrush(Hsv(hue, 0.5, 0.75)), null, new Rect(win.X, win.Y, win.Width, 44), 10, 10);
            dc.DrawText(Text(string.IsNullOrEmpty(s.App) ? "Жұмыс үстелі" : s.App, 20, Brushes.White), new Point(win.X + 18, win.Y + 10));
            var rnd = new Random(s.Pc);
            for (var l = 0; l < 11; l++)
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE5)), null,
                    new Rect(win.X + 30, win.Y + 80 + l * 38, 300 + rnd.Next(480), 14), 7, 7);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xE0, 0x18, 0x1C, 0x26)), null, new Rect(0, H - 48, W, 48));
            for (var k = 0; k < 6; k++)
                dc.DrawRoundedRectangle(new SolidColorBrush(Hsv(hue + k * 50, 0.5, 0.8)), null, new Rect(W / 2 - 150 + k * 50, H - 38, 30, 30), 6, 6);
        }
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        BitmapSource src = rtb;
        if (width > 0 && width < W) src = new TransformedBitmap(rtb, new ScaleTransform(width / (double)W, width / (double)W));
        var enc = new JpegBitmapEncoder { QualityLevel = 80 };
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static FormattedText Text(string s, double size, Brush b) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), size, b, 1.0);

    private static Color Hsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360;
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = (int)(h / 60) switch { 0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x), 3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x) };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}
