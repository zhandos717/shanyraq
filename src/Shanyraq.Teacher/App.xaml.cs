using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

/// <summary>
/// Options: --config &lt;file&gt;, --demo (fake classroom, no network, nothing saved),
/// --screenshot &lt;png&gt; [--view main|chats|settings|wall|procs|chat|chat-old] (render a window to PNG and exit), --theme system|light|dark, --lang kk|ru|en (not saved),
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
        L.Set(Opt("--lang") ?? config.Lang);
        ThemeManager.Apply(Opt("--theme") ?? config.Theme);
        if (config.Teacher is null)
        {
            var r = Dialogs.Prompt(null, "Shanyraq", L.T("FirstRun"),
                (L.T("RoomNoLabel"), ""), ("*" + L.T("RoomPwLabel"), ""));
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
                    _tray.Hint(L.T("TrayHint"));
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
                "settings" or "chats" => main,
                _ => main,
            };
            if (Opt("--view") is "settings" or "chats") main.ShowPage(Opt("--view")!);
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

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out NativeRect r, int size);
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);

    /// <summary>Renders the window itself (PW_RENDERFULLCONTENT, title bar included) to a PNG, whatever covers it on screen.</summary>
    private static void Save(Window w, string path)
    {
        w.UpdateLayout();
        var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        DwmGetWindowAttribute(h, 9, out var r, 16); // DWMWA_EXTENDED_FRAME_BOUNDS: visible frame without the shadow
        GetWindowRect(h, out var wr);
        using var full = new System.Drawing.Bitmap(wr.Right - wr.Left, wr.Bottom - wr.Top);
        using (var g = System.Drawing.Graphics.FromImage(full))
        {
            var dc = g.GetHdc();
            PrintWindow(h, dc, 2);
            g.ReleaseHdc(dc);
        }
        using var bmp = full.Clone(new System.Drawing.Rectangle(r.Left - wr.Left, r.Top - wr.Top, r.Right - r.Left, r.Bottom - r.Top), full.PixelFormat);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr h, out NativeRect r);
}
