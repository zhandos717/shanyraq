using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

/// <summary>Fake classroom for --demo (UI preview and screenshots). No network traffic.</summary>
internal static class DemoData
{
    private static readonly string[] Apps_ =
    [
        "Microsoft Word — Шығарма.docx", "Google Chrome — Kundelik.kz", "Scratch 3.0", "PowerPoint — Жоба",
        "Python IDLE — esep.py", "Excel — Кесте", "Paint", "GeoGebra", "Chrome — Wikipedia", "Блокнот", "", "",
    ];

    private static string _main = "214";
    private static int _count = 12;

    /// <summary>The demo's saved cabinets: the main one, a second class and an empty lab.</summary>
    public static List<CabinetConfig> Cabinets(string main)
    {
        _main = main;
        return [new(main, "demo"), new("215", "demo"), new(L.T("DemoLab"), "demo")];
    }

    /// <summary>--demo [N]: N PCs (default 12) in sections of 6 (up to 12 PCs) or 30, a few offline, chats on PC-03.</summary>
    public static void Fill(Classroom room, int count)
    {
        _count = Math.Clamp(count, 1, 500);
        var per = _count <= 12 ? 6 : 30;
        for (var i = 1; i <= _count; i++)
        {
            var s = room.Add(_count <= 12 ? $"192.168.1.{100 + i}" : $"10.0.{i / 250}.{i % 250 + 2}", i, $"aa:bb:cc:00:{i / 256:x2}:{i % 256:x2}");
            var online = _count <= 12 ? i is not (6 or 11) : i % 17 != 5 && i % 23 != 7;
            if (online) (s.Seen, s.App, s.Ver) = (DateTime.UtcNow.AddHours(1), Apps_[(i - 1) % Apps_.Length], i == 9 ? "0.8" : Wire.Version);
            s.Pol = online && i % 4 == 0;
            s.Refresh();
            s.Selected = i is 2 or 3;
            s.CanChat = online && i != 9;
        }
        for (var k = 0; k * per < _count; k++)
        {
            var sec = room.AddSection(L.F("DemoGroup", k + 1));
            room.Assign(Enumerable.Range(k * per + 1, Math.Min(per, _count - k * per)), sec);
        }
        foreach (var c in room.Cabinets.Where(c => !c.IsActive))
            (c.Online, c.Total) = c.Cab == "215" ? (18, 24) : (0, 16);
        var pc3 = room.Students.First(x => x.Pc == Math.Min(3, _count));
        var t0 = DateTimeOffset.Now.Date.AddHours(10).AddMinutes(12);
        foreach (var m in new ChatMessage[]
        {
            new("d1", t0.AddDays(-1).AddHours(1), false, "Апай, бүгінгі тапсырманың файлы ашылмай тұр"),
            new("d2", t0.AddDays(-1).AddHours(1).AddMinutes(1), true, "Қайта жібердім, «Мұғалімнен келген файлдар» папкасын қара."),
            new("d3", t0, true, "Айгерім, 3-тапсырманы аяқтадың ба?"),
            new("d4", t0.AddMinutes(1), false, "Иә, бірақ кестедегі формула қате шығып тұр"),
            new("d5", t0.AddMinutes(2), true, "B2 ұяшығын тексер: = белгісі жоқ сияқты. Түзеткен соң файлды маған жібер."),
            new("d6", t0.AddMinutes(3), false, "Рақмет, шықты! Файлды қазір жіберемін."),
        }) room.History.Append(room.Cabinet, pc3.Pc, m);
        pc3.Unread = 0;
        foreach (var (pc, n) in new[] { (5, 2), (8, 1) })
            if (room.Students.FirstOrDefault(x => x.Pc == pc) is { } st) st.Unread = n;
    }

    /// <summary>After switching cabinets in the demo.</summary>
    public static void FillCabinet(Classroom room, string cab)
    {
        if (cab == _main) { Fill(room, _count); return; }
        var n = cab == "215" ? 24 : 16;
        for (var i = 1; i <= n; i++)
        {
            var s = room.Add($"192.168.2.{100 + i}", i, "");
            if (cab == "215" && i <= 18) (s.Seen, s.App, s.Ver) = (DateTime.UtcNow.AddHours(1), Apps_[i % Apps_.Length], Wire.Version);
            s.Refresh();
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
            // calm, desaturated desktop mockup: warm grey wallpaper, ivory windows, dark taskbar
            var shade = (byte)(70 + s.Pc * 7 % 28);
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb((byte)(shade + 18), (byte)(shade + 14), (byte)(shade + 8)), Color.FromRgb((byte)(shade - 22), (byte)(shade - 24), (byte)(shade - 27)), 70), null, new Rect(0, 0, W, H));
            var rnd = new Random(s.Pc);
            if (s.Pc % 3 == 0) Window(dc, new Rect(700, 120, 460, 360), "Explorer", rnd);
            var win = new Rect(110 + s.Pc * 23 % 120, 60 + s.Pc * 17 % 70, 820, 540);
            Window(dc, win, string.IsNullOrEmpty(s.App) ? "Жұмыс үстелі" : s.App, rnd);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x23, 0x21, 0x1E)), null, new Rect(0, H - 46, W, 46));
            for (var k = 0; k < 6; k++)
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x8C, 0x85, 0x79)), null, new Rect(W / 2 - 140 + k * 48, H - 34, 24, 24), 5, 5);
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

    private static void Window(DrawingContext dc, Rect r, string title, Random rnd)
    {
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)), null, new Rect(r.X + 4, r.Y + 8, r.Width, r.Height), 10, 10);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0xEC, 0xE7, 0xDE)), null, r, 10, 10);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0xD9, 0xD2, 0xC5)), null, new Rect(r.X, r.Y, r.Width, 40), 10, 10);
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xD9, 0xD2, 0xC5)), null, new Rect(r.X, r.Y + 30, r.Width, 10));
        dc.DrawText(Text(title, 17, new SolidColorBrush(Color.FromRgb(0x3A, 0x35, 0x2E))), new Point(r.X + 18, r.Y + 9));
        var line = new SolidColorBrush(Color.FromRgb(0xCF, 0xC8, 0xBB));
        for (var y = r.Y + 70; y < r.Bottom - 30; y += 34)
            dc.DrawRoundedRectangle(line, null, new Rect(r.X + 28, y, Math.Min(r.Width - 56, 160 + rnd.Next((int)r.Width - 200)), 12), 6, 6);
    }

    private static FormattedText Text(string s, double size, Brush b) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), size, b, 1.0);

}
