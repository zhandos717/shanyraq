using System.IO;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;
using Shanyraq.Core;

namespace Shanyraq.Student;

/// <summary>
/// Student role of Shanyraq.exe ("Shanyraq.exe student"). Options:
///   --config &lt;file&gt;      config path (default %USERPROFILE%\.shanyraq.json)
///   --save-dir &lt;dir&gt;     where received files go (default Desktop\Мұғалімнен келген файлдар)
///   --no-autostart        do not touch HKCU\...\Run (normally writes "Shanyraq", removes the old "SynypZhelisi")
///   --quiet               no popups/explorer/power actions (testing)
///   --tcp-port/--udp-port use other ports (testing; teachers only reach the defaults)
///   --echo-chat           answer every teacher chat line with "echo: …" (testing)
///   --screenshot-chat &lt;png&gt; render the chat window with sample lines to a PNG and exit
///   --screenshot &lt;png&gt;   render the setup window to a PNG and exit
///   --lang kk|ru|en       UI language for this run; --theme light|dark  colours for this run (screenshots)
///   --cab &lt;n&gt;            prefill the cabinet in the first-run setup (a teacher was found on the LAN)
///   --tray                accepted (the agent always lives in the tray; written by autostart)
/// </summary>
internal static class StudentApp
{
    public static int Run(string[] args)
    {
        string? Opt(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        bool Flag(string name) => args.Contains(name);

        ApplicationConfiguration.Initialize();
        L.Set(Opt("--lang") ?? ShanyraqConfig.Load(Opt("--config")).Lang);

        if (Opt("--screenshot") is { } png)
        {
            using var f = new SetupForm(new("214", 7, "secret"));
            f.Show();
            Snap(f, png);
            return 0;
        }

        if (Opt("--screenshot-chat") is { } chatPng)
        {
            using var f = ChatForm.Sample();
            f.Show();
            Application.DoEvents();
            f.Place();
            Snap(f, chatPng);
            return 0;
        }

        // one agent per config file (the default config keeps the old mutex name)
        var mutexName = Opt("--config") is { } cfgPath
            ? @"Local\Shanyraq.Student." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(cfgPath).ToLowerInvariant())))[..16]
            : @"Local\Shanyraq.Student";
        using var single = new Mutex(true, mutexName, out var first);
        if (!first) return 0;
        SelfUpdate.CleanupOld(Environment.ProcessPath);

        var config = ShanyraqConfig.Load(Opt("--config"));
        var settings = config.Student;
        if (settings is null)
        {
            using var setup = new SetupForm(Opt("--cab") is { } cab ? new(cab, 0, "") : null);
            if (setup.ShowDialog() != DialogResult.OK || setup.Result is null) return 1;
            settings = setup.Result;
            config.Update(_ => { config.Student = settings; config.Lang = setup.Lang; config.Role = Roles.Student; });
        }
        else if (config.Role is null) config.Update(_ => config.Role = Roles.Student);
        if (!Flag("--no-autostart")) AddAutostart();

        var ui = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(ui);
        using var host = new AgentHost(config, settings, Opt("--save-dir") ?? ShanyraqConfig.DefaultSaveDir, Flag("--quiet"), Flag("--echo-chat"), ui);
        var tcpPort = int.TryParse(Opt("--tcp-port"), out var tp) ? tp : Wire.TcpPort;
        var udpPort = int.TryParse(Opt("--udp-port"), out var up) ? up : Wire.UdpPort;
        var trust = config.LoadTrust();
        trust.Changed += t => { try { config.SaveTrust(t); } catch (Exception ex) { host.Log("trust save: " + ex.Message); } };
        var server = new StudentServer(host, tcpPort, udpPort, trust: trust);
        host.Server = server;
        try { server.Start(); }
        catch (Exception ex)
        {
            if (Flag("--quiet")) return 2;
            MessageBox.Show(L.F("PortBusy", tcpPort, udpPort, ex.Message), "Shanyraq", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }
        host.StartEnforcement();

        using var tray = BuildTray(config, settings, host, server);
        host.PendingNotice = (fp, name) => tray.ShowBalloonTip(15000, L.T("TeacherPendingTitle"), L.F("TeacherPendingText", name, TeacherTrust.Grouped(fp)), ToolTipIcon.Warning);
        Application.Run();
        server.DisposeAsync().AsTask().Wait(2000);
        if (host.PendingUpdate is { } update) { tray.Visible = false; ApplyUpdate(update, single, host); }
        return 0;
    }

    /// <summary>Teacher sent a newer exe: swap it in and start it with the same arguments (the mutex is released first).</summary>
    private static void ApplyUpdate(string newExe, Mutex single, AgentHost host)
    {
        var exe = Environment.ProcessPath!;
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        single.ReleaseMutex();
        try { SelfUpdate.ApplyAsync(newExe, exe, args).GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            host.Log("update failed: " + ex.Message);
            try { File.Delete(newExe); } catch { }
            try { SelfUpdate.DefaultLauncher(exe, args); } catch { } // keep the old agent running
        }
    }

    private static NotifyIcon BuildTray(ShanyraqConfig config, ShanyraqConfig.StudentSettings s, AgentHost host, StudentServer server)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem(L.F("TrayRoomPc", s.Cab, L.Pc(s.Pc))) { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        // starting a chat needs a teacher that was heard recently and allows it ("sc")
        var write = new ToolStripMenuItem(L.T("WriteTeacher"), null, (_, _) => host.OpenChat().FocusInput());
        menu.Items.Add(write);
        menu.Opening += (_, _) =>
        {
            write.Enabled = server.TeacherKnown && server.ChatAllowed;
            write.ToolTipText = write.Enabled ? null : L.T(server.TeacherKnown ? "ChatDisabled" : "NoTeacher");
        };
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("SettingsEll"), null, (_, _) =>
        {
            if (!AskPassword(s.Pw)) return;
            using var f = new SetupForm(s, server.Trust);
            if (f.ShowDialog() != DialogResult.OK || f.Result is null) { L.Set(config.Lang); return; } // undo a language tried in the form
            config.Update(_ => { config.Student = f.Result; config.Lang = f.Lang; });
            Application.Restart();
        });
        menu.Items.Add(L.T("RoleSwitchToTeacher"), null, (_, _) =>
        {
            if (!AskPassword(s.Pw)) return;
            config.Update(_ => config.Role = Roles.Teacher);
            if (!Environment.GetCommandLineArgs().Contains("--no-autostart")) RemoveAutostart();
            System.Diagnostics.Process.Start(Environment.ProcessPath!, Roles.Teacher);
            Application.Exit();
        });
        menu.Items.Add(L.T("Exit"), null, (_, _) => { if (AskPassword(s.Pw)) Application.Exit(); });
        return new NotifyIcon { Icon = Theme.AppIcon, Text = L.T("AppStudent") + " · " + L.Pc(s.Pc), Visible = true, ContextMenuStrip = menu };
    }

    /// <summary>Settings and exit are protected by the cabinet password so students cannot turn the agent off.</summary>
    private static bool AskPassword(string expected)
    {
        using var f = new Form { Text = "Shanyraq", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(340, 150), TopMost = true };
        Theme.Apply(f);
        var l = Theme.Label(L.T("RoomPwLabel"), 10, color: Theme.Muted);
        l.Location = new Point(20, 18);
        var box = Theme.Field(true);
        box.SetBounds(20, 44, 300, 28);
        var ok = Theme.Button("OK", Theme.Accent, Theme.AccentHover);
        ok.SetBounds(200, 92, 120, 38);
        ok.DialogResult = DialogResult.OK;
        f.Controls.AddRange([l, box, ok]);
        f.AcceptButton = ok;
        return f.ShowDialog() == DialogResult.OK && box.Text.Trim() == expected;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rect r);
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Rect r, int size);
    private struct Rect { public int Left, Top, Right, Bottom; }

    /// <summary>Renders a shown window with its real Windows 11 frame (PW_RENDERFULLCONTENT), without the shadow.</summary>
    private static void Snap(Form f, string path)
    {
        for (var i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(25); }
        GetWindowRect(f.Handle, out var w);
        DwmGetWindowAttribute(f.Handle, 9, out var r, 16); // DWMWA_EXTENDED_FRAME_BOUNDS
        using var full = new Bitmap(w.Right - w.Left, w.Bottom - w.Top);
        using (var g = Graphics.FromImage(full))
        {
            var dc = g.GetHdc();
            PrintWindow(f.Handle, dc, 2);
            g.ReleaseHdc(dc);
        }
        using var bmp = full.Clone(new Rectangle(r.Left - w.Left, r.Top - w.Top, r.Right - r.Left, r.Bottom - r.Top), full.PixelFormat);
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>HKCU Run "Shanyraq" = "&lt;exe&gt;" student --tray; drops values of earlier versions (agent and teacher apps).</summary>
    private static void AddAutostart()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            k?.SetValue("Shanyraq", $"\"{Environment.ProcessPath}\" student --tray");
            k?.DeleteValue("SynypZhelisi", throwOnMissingValue: false);
            k?.DeleteValue("Shanyraq.Teacher", throwOnMissingValue: false);
        }
        catch { }
    }

    private static void RemoveAutostart()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (k?.GetValue("Shanyraq") is string v && v.Contains(" student")) k.DeleteValue("Shanyraq", false);
        }
        catch { }
    }
}
