using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

/// <summary>
/// Options: --config &lt;file&gt;, --demo (fake classroom, no network, nothing saved),
/// --screenshot &lt;png&gt; [--view main|wall|procs|chat|chat-old] (render a window to PNG and exit), --theme &lt;id&gt;,
/// --tray (start hidden in the tray, used by autostart), --selftest-tray &lt;log&gt; (hide, reopen, exit; for tests).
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
        ShutdownMode = ShutdownMode.OnExplicitShutdown; // the first-run prompt must not end the app; the tray keeps it alive
        if (Opt("--screenshot") is null && AlreadyRunning(demo)) { Shutdown(); return; }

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
        _room = room;
        var shot = Opt("--screenshot");
        if (shot is null)
        {
            _tray = new Tray(room, main, Quit);
            main.Closing += (_, ce) =>
            {
                if (_exiting || !config.CloseToTray) return;
                ce.Cancel = true;
                main.Hide();
                if (!config.TrayHintShown)
                {
                    config.Update(_ => config.TrayHintShown = true);
                    _tray.Hint("Shanyraq трейде жұмыс істеп тұр");
                }
            };
            main.Closed += (_, _) => Quit();
            ListenForActivation(demo, main);
        }
        room.Start();
        if (!args.Contains("--tray") || shot is not null) main.Show();

        if (Opt("--selftest-tray") is { } log)
        {
            // Hidden check: close the window (must hide, process lives on), then leave through the real exit path.
            var step = 0;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            t.Tick += (_, _) =>
            {
                switch (step++)
                {
                    case 0: main.Close(); File.AppendAllText(log, $"closed: visible={main.IsVisible} alive=True\n"); break;
                    case 1: _tray!.ShowMain(); File.AppendAllText(log, $"reopened: visible={main.IsVisible}\n"); break;
                    case 2: main.Close(); break;
                    default: t.Stop(); File.AppendAllText(log, "exit\n"); Quit(); break;
                }
            };
            t.Start();
        }

        if (shot is { } png)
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

    private Classroom? _room;
    private Tray? _tray;
    private bool _exiting;
    private Mutex? _single;
    private EventWaitHandle? _activate;

    /// <summary>Really quits: tray icon removed, network stopped, every window closed.</summary>
    private void Quit()
    {
        if (_exiting) return;
        _exiting = true;
        _tray?.Dispose();
        _room?.Stop();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose(); // no ghost icon even if shutdown came from elsewhere
        _activate?.Set(); // wakes the listener thread so it can end
        base.OnExit(e);
    }

    private static string InstanceName(bool demo) => @"Local\Shanyraq.Teacher" + (demo ? ".Demo" : "");

    /// <summary>Single instance: a second launch only signals the running one to show its window.</summary>
    private bool AlreadyRunning(bool demo)
    {
        _single = new Mutex(true, InstanceName(demo) + ".Mutex", out var created);
        if (created) return false;
        try { using var ev = EventWaitHandle.OpenExisting(InstanceName(demo) + ".Show"); ev.Set(); } catch { }
        return true;
    }

    private void ListenForActivation(bool demo, MainWindow main)
    {
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName(demo) + ".Show");
        var ev = _activate;
        new Thread(() =>
        {
            while (ev.WaitOne() && !_exiting)
                Dispatcher.BeginInvoke(() => { if (!_exiting) _tray?.ShowMain(); });
        }) { IsBackground = true, Name = "activation" }.Start();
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
