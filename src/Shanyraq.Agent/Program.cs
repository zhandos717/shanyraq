using System.Drawing;
using Microsoft.Win32;
using Shanyraq.Core;

namespace Shanyraq.Agent;

/// <summary>
/// Student agent. Options:
///   --config &lt;file&gt;      config path (default %USERPROFILE%\.shanyraq.json)
///   --save-dir &lt;dir&gt;     where received files go (default Desktop\Мұғалімнен келген файлдар)
///   --no-autostart        do not touch HKCU\...\Run (normally writes "Shanyraq", removes the old "SynypZhelisi")
///   --quiet               no popups/explorer/power actions (testing)
///   --tcp-port/--udp-port use other ports (testing; teachers only reach the defaults)
///   --echo-chat           answer every teacher chat line with "echo: …" (testing)
///   --screenshot-chat &lt;png&gt; render the chat window with sample lines to a PNG and exit
///   --screenshot &lt;png&gt;   render the setup window to a PNG and exit
///   student               accepted and ignored (earlier command line)
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? Opt(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        bool Flag(string name) => args.Contains(name);

        ApplicationConfiguration.Initialize();

        if (Opt("--screenshot") is { } png)
        {
            using var f = new SetupForm(new("214", 7, "secret"));
            f.CreateControl();
            f.Show();
            Application.DoEvents();
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
            bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            return 0;
        }

        if (Opt("--screenshot-chat") is { } chatPng)
        {
            using var f = ChatForm.Sample();
            f.Show();
            Application.DoEvents();
            f.Place();
            Application.DoEvents();
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
            bmp.Save(chatPng, System.Drawing.Imaging.ImageFormat.Png);
            return 0;
        }

        // one agent per config file (the default config keeps the old mutex name)
        var mutexName = Opt("--config") is { } cfgPath
            ? @"Local\Shanyraq.Agent." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(cfgPath).ToLowerInvariant())))[..16]
            : @"Local\Shanyraq.Agent";
        using var single = new Mutex(true, mutexName, out var first);
        if (!first) return 0;

        var config = ShanyraqConfig.Load(Opt("--config"));
        var settings = config.Student;
        if (settings is null)
        {
            using var setup = new SetupForm();
            if (setup.ShowDialog() != DialogResult.OK || setup.Result is null) return 1;
            settings = setup.Result;
            config.Update(_ => config.Student = settings);
        }
        if (!Flag("--no-autostart")) AddAutostart();

        var ui = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(ui);
        using var host = new AgentHost(config, settings, Opt("--save-dir") ?? ShanyraqConfig.DefaultSaveDir, Flag("--quiet"), Flag("--echo-chat"), ui);
        var tcpPort = int.TryParse(Opt("--tcp-port"), out var tp) ? tp : Wire.TcpPort;
        var udpPort = int.TryParse(Opt("--udp-port"), out var up) ? up : Wire.UdpPort;
        var server = new StudentServer(host, tcpPort, udpPort);
        host.Server = server;
        try { server.Start(); }
        catch (Exception ex)
        {
            if (Flag("--quiet")) return 2;
            MessageBox.Show($"Желі порты бос емес ({tcpPort}/{udpPort}): {ex.Message}", "Shanyraq", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 2;
        }
        host.StartEnforcement();

        using var tray = BuildTray(config, settings, host, server);
        Application.Run();
        server.DisposeAsync().AsTask().Wait(2000);
        return 0;
    }

    private static NotifyIcon BuildTray(ShanyraqConfig config, ShanyraqConfig.StudentSettings s, AgentHost host, StudentServer server)
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem($"Кабинет {s.Cab} · ПК-{s.Pc:00}") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());
        // starting a chat needs a teacher that was heard recently and allows it ("sc")
        var write = new ToolStripMenuItem("Мұғалімге жазу", null, (_, _) => host.OpenChat().FocusInput());
        menu.Items.Add(write);
        menu.Opening += (_, _) =>
        {
            write.Enabled = server.TeacherKnown && server.ChatAllowed;
            write.ToolTipText = write.Enabled ? null : server.TeacherKnown ? "Мұғалім оқушылардың жазуын өшірген" : "Мұғалім бағдарламасы табылмады";
        };
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Баптаулар…", null, (_, _) =>
        {
            if (!AskPassword(s.Pw)) return;
            using var f = new SetupForm(s);
            if (f.ShowDialog() != DialogResult.OK || f.Result is null) return;
            config.Update(_ => config.Student = f.Result);
            Application.Restart();
        });
        menu.Items.Add("Шығу", null, (_, _) => { if (AskPassword(s.Pw)) Application.Exit(); });
        return new NotifyIcon { Icon = Theme.AppIcon, Text = $"Shanyraq — Оқушы · ПК-{s.Pc:00}", Visible = true, ContextMenuStrip = menu };
    }

    /// <summary>Settings and exit are protected by the cabinet password so students cannot turn the agent off.</summary>
    private static bool AskPassword(string expected)
    {
        using var f = new Form { Text = "Shanyraq", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(340, 150), TopMost = true };
        Theme.Apply(f);
        var l = Theme.Label("Кабинет паролі:", 10, color: Theme.Muted);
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

    private static void AddAutostart()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            k?.SetValue("Shanyraq", $"\"{Environment.ProcessPath}\"");
            k?.DeleteValue("SynypZhelisi", throwOnMissingValue: false); // value written by earlier versions
        }
        catch { }
    }
}
