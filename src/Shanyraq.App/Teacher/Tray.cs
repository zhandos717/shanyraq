using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Shanyraq.Core;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Shanyraq.Teacher;

/// <summary>
/// The teacher's notification-area icon: tooltip with the cabinet and online count, a brass dot while chats are unread,
/// a balloon for every student line while the window is hidden, and the Ашу / Барлық экран / Хабарлама / Шығу menu.
/// </summary>
public sealed class Tray : IDisposable
{
    private readonly Classroom _room;
    private readonly MainWindow _main;
    private readonly Forms.NotifyIcon _icon;
    private readonly Drawing.Icon _plain, _dotted;
    private readonly DispatcherTimer _timer;
    private StudentVm? _balloonFor;
    private bool _disposed;

    public Tray(Classroom room, MainWindow main, Action exit)
    {
        _room = room;
        _main = main;
        _plain = LoadIcon();
        _dotted = WithDot(_plain);
        var menu = new Forms.ContextMenuStrip();
        var items = new (string Key, Action Click)[]
        {
            ("TrayOpen", ShowMain), ("NavWall", () => { ShowMain(); main.ShowWall(); }),
            ("Message", () => { ShowMain(); main.ShowMessage(); }), ("", () => { }), ("Exit", exit),
        };
        foreach (var (key, click) in items)
            menu.Items.Add(key.Length == 0 ? new Forms.ToolStripSeparator() : new Forms.ToolStripMenuItem(L.T(key), null, (_, _) => click()) { Tag = key });
        // the menu follows a live language change
        menu.Opening += (_, _) => { foreach (Forms.ToolStripItem i in menu.Items) if (i.Tag is string k) i.Text = L.T(k); };
        _icon = new Forms.NotifyIcon { Icon = _plain, ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowMain(); };
        _icon.BalloonTipClicked += (_, _) =>
        {
            ShowMain();
            if (_balloonFor is { } s) _room.OpenChat(s, _main);
        };
        _icon.BalloonTipClosed += (_, _) => _balloonFor = null;
        room.ChatArrived += OnChat;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Refresh();
    }

    private void Refresh()
    {
        if (_disposed) return;
        var text = L.T("AppTeacher") + " · " + L.F("TrayTip", _room.Cabinet, _room.OnlineCount, _room.Students.Count);
        _icon.Text = text.Length > 127 ? text[..127] : text;
        var icon = _room.Students.Any(s => s.Unread > 0) ? _dotted : _plain;
        if (_icon.Icon != icon) _icon.Icon = icon;
    }

    private void OnChat(StudentVm s, ChatMessage m)
    {
        Refresh();
        if (_main.IsVisible && _main.WindowState != WindowState.Minimized) return;
        _balloonFor = s;
        _icon.ShowBalloonTip(5000, "Shanyraq", $"{s.Name}: {m.Text}", Forms.ToolTipIcon.None);
    }

    /// <summary>One-time notice after the window first hides to the tray.</summary>
    public void Hint(string text)
    {
        _balloonFor = null;
        _icon.ShowBalloonTip(4000, "Shanyraq", text, Forms.ToolTipIcon.Info);
    }

    public void ShowMain()
    {
        if (!_main.IsVisible) _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        _main.Topmost = true; // SetForegroundWindow is refused for background processes; a topmost toggle still raises it
        _main.Topmost = false;
        _main.Focus();
    }

    private static Drawing.Icon LoadIcon()
    {
        using var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/shanyraq.ico")).Stream;
        return new Drawing.Icon(s, Forms.SystemInformation.SmallIconSize);
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);

    /// <summary>The same icon with a small brass dot in the lower-right corner (unread chats).</summary>
    private static Drawing.Icon WithDot(Drawing.Icon baseIcon)
    {
        using var bmp = baseIcon.ToBitmap();
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var d = bmp.Width * 0.45f;
            var r = new Drawing.RectangleF(bmp.Width - d - 0.5f, bmp.Height - d - 0.5f, d, d);
            using var brass = new Drawing.SolidBrush(Drawing.Color.FromArgb(0xC8, 0x96, 0x3E));
            using var ring = new Drawing.Pen(Drawing.Color.White, Math.Max(1f, bmp.Width / 16f));
            g.FillEllipse(brass, r);
            g.DrawEllipse(ring, r);
        }
        var h = bmp.GetHicon();
        try { return (Drawing.Icon)Drawing.Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _room.ChatArrived -= OnChat;
        _icon.Visible = false;
        _icon.Dispose();
        _plain.Dispose();
        _dotted.Dispose();
    }

    // ---------------------------------------------------------------- autostart (HKCU Run)
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Shanyraq", OldRunName = "Shanyraq.Teacher";

    /// <summary>HKCU Run "Shanyraq" = "&lt;exe&gt;" teacher --tray (the value of the separate teacher app of earlier versions is removed).</summary>
    public static bool AutoStart
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(RunName) is string v && v.Contains(" teacher") || k?.GetValue(OldRunName) is string;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            k.DeleteValue(OldRunName, false);
            if (value) k.SetValue(RunName, $"\"{Environment.ProcessPath}\" teacher --tray");
            else if (k.GetValue(RunName) is string v && v.Contains(" teacher")) k.DeleteValue(RunName, false);
        }
    }
}
