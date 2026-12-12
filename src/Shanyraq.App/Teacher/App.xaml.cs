using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

/// <summary>
/// Teacher role of Shanyraq.exe (and the first-run role chooser). Options: --config &lt;file&gt;,
/// --demo [N] (fake classroom with N PCs, default 12; no network, nothing saved),
/// --screenshot &lt;png&gt; [--view main|list|section|chats|settings|wall|procs|chat|chat-old|role] (render a window to PNG and exit),
/// --theme system|light|dark, --lang kk|ru|en (not saved), --tray (start hidden in the tray, used by autostart),
/// --selftest-tray &lt;log&gt; (hide, reopen, exit; for tests). "teacher" selects this role.
/// </summary>
public partial class App : Application
{
    /// <summary>Set by Program: no saved role yet, so ask "who is this computer?" first.</summary>
    public static bool ChooseRole { get; set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        string? Opt(string n) => Array.IndexOf(args, n) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var demo = args.Contains("--demo");
        var demoCount = int.TryParse(Opt("--demo"), out var dc) ? dc : 12;
        var shot = Opt("--screenshot");
        var view = Opt("--view");
        // screenshots: software rendering so PrintWindow also captures when no GPU surface is presented (locked or remote session)
        if (shot is not null) RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        ShutdownMode = ShutdownMode.OnExplicitShutdown; // the first-run prompt must not end the app; the tray keeps it alive

        var config = demo ? ShanyraqConfig.InMemory() : ShanyraqConfig.Load(Opt("--config"));
        L.Set(Opt("--lang") ?? config.Lang);
        ThemeManager.Apply(Opt("--theme") ?? config.Theme);

        IReadOnlyList<TeacherSeen> heard = [];
        if (ChooseRole)
        {
            if (shot is { } rolePng)
            {
                var rw = new RoleWindow(listen: false);
                rw.Show();
                if (demo) rw.Heard_(new TeacherSeen("214", Wire.Version, "TEACHER-PC", "demo", "192.168.1.10"));
                Later(1.5, () => { Save(rw, rolePng); Shutdown(); });
                return;
            }
            using var setupLock = new Mutex(true, @"Local\Shanyraq.Setup", out var firstSetup);
            if (!firstSetup) { Shutdown(); return; }
            var w = new RoleWindow();
            w.ShowDialog();
            if (w.Role is null) { Shutdown(); return; }
            heard = w.Heard;
            if (!demo) config.Update(_ => { config.Role = w.Role; config.Lang = w.LangId; });
            if (w.Role == Roles.Student)
            {
                var a = new List<string> { Roles.Student };
                if (w.SuggestedCabinet is { } cab) a.AddRange(["--cab", cab]);
                if (Opt("--config") is { } cfg) a.AddRange(["--config", cfg]);
                if (!demo) Process.Start(Environment.ProcessPath!, a);
                Shutdown();
                return;
            }
        }

        if (shot is null && AlreadyRunning(demo)) { Shutdown(); return; }
        if (shot is null && !demo) SelfUpdate.CleanupOld(Environment.ProcessPath);
        _configArg = Opt("--config");
        if (demo) config.Teacher = new("214", "demo");
        if (config.Teacher is null)
        {
            var r = Dialogs.Prompt(null, "Shanyraq", L.T("FirstRun"),
                (L.T("RoomNoLabel"), ""), ("*" + L.T("RoomPwLabel"), ""));
            if (r is null || r[0].Trim().Length == 0 || r[1].Trim().Length == 0) { Shutdown(); return; }
            var cab = r[0].Trim();
            if (heard.FirstOrDefault(t => t.Cab == cab) is { } other
                && !Dialogs.Confirm(null, L.F("TeacherAlready", cab, other.Host), L.T("TeacherAlreadyTitle"))) { Shutdown(); return; }
            config.Update(_ => { config.Teacher = new(cab, r[1].Trim()); config.Role = Roles.Teacher; });
        }
        else if (config.Role is null && !demo) config.Update(_ => config.Role = Roles.Teacher);

        var room = new Classroom(config, demo, demoCount);
        var main = new MainWindow(room);
        MainWindow = main;
        _room = room;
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
            main.RoleSwitchRequested += () =>
            {
                config.Update(_ => config.Role = Roles.Student);
                try { if (Tray.AutoStart) Tray.AutoStart = false; } catch { }
                Process.Start(Environment.ProcessPath!, Roles.Student);
                Quit();
            };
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
            Window target = view switch
            {
                "wall" => new WallWindow(room, room.Students.Where(s => s.Online).ToList(), main) { Width = 1400, Height = 820 },
                "procs" => new ProcessesWindow(room, room.Students[1], main),
                "chat" => room.OpenChat(room.Students.First(s => s.Pc == 3), main),
                "chat-old" => room.OpenChat(room.Students.First(s => s.Pc == 9), main),
                _ => main,
            };
            switch (view)
            {
                case "settings" or "chats": main.ShowPage(view); break;
                case "list": main.ShowList(); break;
                case "section": main.ShowSection(1); break;
            }
            if (Opt("--zoom") is { } z && double.TryParse(z, System.Globalization.CultureInfo.InvariantCulture, out var zw)) main.SetZoom(zw);
            if (target != main) { target.Show(); target.Activate(); }
            Later(demo ? (demoCount > 12 ? 4 : 2.5) : 8, () => { Save(target, png); Shutdown(); });
        }
    }

    private static void Later(double seconds, Action a)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => { timer.Stop(); a(); };
        timer.Start();
    }

    private Classroom? _room;
    private Tray? _tray;
    private bool _exiting;
    private Mutex? _single;
    private string? _configArg;

    /// <summary>
    /// Replaces Shanyraq.exe with the verified <paramref name="newExe"/>, starts it as teacher and quits. The single-instance
    /// mutex is released first so the new process can take it; on failure it is taken back and the exception rethrown.
    /// </summary>
    internal void UpdateAndExit(string newExe)
    {
        var args = new List<string> { Roles.Teacher };
        if (_configArg is { } cfg) args.AddRange(["--config", cfg]);
        _single?.ReleaseMutex();
        _single?.Dispose();
        _single = null;
        try { SelfUpdate.ApplyAsync(newExe, Environment.ProcessPath!, args).GetAwaiter().GetResult(); }
        catch
        {
            _single = new Mutex(true, InstanceName(false) + ".Mutex", out _);
            throw;
        }
        Quit();
    }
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
