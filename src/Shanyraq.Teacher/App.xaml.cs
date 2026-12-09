using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

/// <summary>
/// Options: --config &lt;file&gt;, --demo (fake classroom, no network, nothing saved),
/// --screenshot &lt;png&gt; [--view main|wall|procs|chat|chat-old] (render a window to PNG and exit), --theme &lt;id&gt;.
/// A "teacher" argument is accepted and ignored.
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        string? Opt(string n) => Array.IndexOf(args, n) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var demo = args.Contains("--demo");
        ShutdownMode = ShutdownMode.OnExplicitShutdown; // the first-run prompt must not end the app

        var config = demo ? ShanyraqConfig.InMemory() : ShanyraqConfig.Load(Opt("--config"));
        if (demo) config.Teacher = new("214", "demo");
        ThemeManager.Apply(Opt("--theme") ?? config.Theme);
        if (config.Teacher is null)
        {
            var r = Dialogs.Prompt(null, "Shanyraq", "Кабинет нөмірі мен паролін енгізіңіз (оқушы компьютерлеріндегімен бірдей).",
                ("Кабинет нөмірі:", ""), ("*Кабинет паролі:", ""));
            if (r is null || r[0].Trim().Length == 0 || r[1].Trim().Length == 0) { Shutdown(); return; }
            config.Update(_ => config.Teacher = new(r[0].Trim(), r[1].Trim()));
        }

        var room = new Classroom(config, demo);
        var main = new MainWindow(room);
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();

        if (Opt("--screenshot") is { } png)
        {
            Window target = Opt("--view") switch
            {
                "wall" => new WallWindow(room, room.Students.Where(s => s.Online).ToList(), main) { Width = 1400, Height = 820 },
                "procs" => new ProcessesWindow(room, room.Students[1], main),
                "chat" => room.OpenChat(room.Students.First(s => s.Pc == 3), main),
                "chat-old" => room.OpenChat(room.Students.First(s => s.Pc == 9), main),
                _ => main,
            };
            if (target != main) { target.Show(); target.Activate(); }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(args.Contains("--demo") ? 2.5 : 8) };
            timer.Tick += (_, _) => { timer.Stop(); Save(target, png); Shutdown(); };
            timer.Start();
        }
    }

    private static void Save(Window w, string path)
    {
        var el = (FrameworkElement)VisualTreeHelper.GetChild(w, 0); // template root: includes the title bar
        var dpi = VisualTreeHelper.GetDpi(w);
        var rtb = new RenderTargetBitmap((int)(el.ActualWidth * dpi.DpiScaleX), (int)(el.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(w.Background, null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
            dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var f = File.Create(path);
        enc.Save(f);
    }
}
