using System.IO;
using System.Drawing;
using System.Windows.Forms;
using Shanyraq.Core;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Shanyraq.Student;

/// <summary>Native Windows 11 look for the agent's small windows: system light/dark, the user's accent colour, Segoe UI Variable.</summary>
internal static class Theme
{
    /// <summary>Follows Windows app light/dark mode.</summary>
    public static readonly bool Light = ThemeArg() is { } t ? t == "light" : SystemTheme.AppsUseLight();

    /// <summary>"--theme light|dark" (screenshots only).</summary>
    private static string? ThemeArg() =>
        Environment.GetCommandLineArgs() is var a && Array.IndexOf(a, "--theme") is var i and >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    // Windows 11 (Fluent) neutral tokens: Mica fallback, layer/card, control fill, primary and secondary text
    public static readonly Color Bg = Light ? Color.FromArgb(0xF3, 0xF3, 0xF3) : Color.FromArgb(0x20, 0x20, 0x20);
    public static readonly Color Card = Light ? Color.FromArgb(0xFB, 0xFB, 0xFB) : Color.FromArgb(0x2B, 0x2B, 0x2B);
    public static readonly Color FieldBg = Light ? Color.White : Color.FromArgb(0x2D, 0x2D, 0x2D);
    public static readonly Color FieldHover = Light ? Color.FromArgb(0xF6, 0xF6, 0xF6) : Color.FromArgb(0x32, 0x32, 0x32);
    public static readonly Color Stroke = Light ? Color.FromArgb(0xE5, 0xE5, 0xE5) : Color.FromArgb(0x3A, 0x3A, 0x3A);
    public static readonly Color BottomLine = Light ? Color.FromArgb(0x86, 0x86, 0x86) : Color.FromArgb(0x9A, 0x9A, 0x9A);
    public static readonly Color Text = Light ? Color.FromArgb(0x1B, 0x1B, 0x1B) : Color.White;
    public static readonly Color Muted = Light ? Color.FromArgb(0x5F, 0x5F, 0x5F) : Color.FromArgb(0xC5, 0xC5, 0xC5);
    private static readonly Color SystemAccent = Color.FromArgb(unchecked((int)0xFF000000) | SystemTheme.AccentRgb());
    /// <summary>Accent fill as Windows draws it: a darker shade on light, a lighter one on dark.</summary>
    public static readonly Color Accent = Shade(SystemAccent, Light ? -0.18 : 0.35);
    public static readonly Color AccentHover = Shade(Accent, Light ? 0.1 : -0.1);
    public static readonly Color OnAccent = Light ? Color.White : Color.Black;
    public static readonly Color Danger = Color.FromArgb(0xC4, 0x2B, 0x1C);

    private static Color Shade(Color c, double k)
    {
        int F(int v) => (int)Math.Clamp(k >= 0 ? v + (255 - v) * k : v * (1 + k), 0, 255);
        return Color.FromArgb(F(c.R), F(c.G), F(c.B));
    }

    private static readonly string Family =
        FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";

    public static Font Font(float size, FontStyle style = FontStyle.Regular) => new(Family, size, style);
    public static Icon AppIcon
    {
        get
        {
            using var s = typeof(Theme).Assembly.GetManifestResourceStream("shanyraq.ico")!;
            return new Icon(s);
        }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Title bar in the app's light/dark mode, rounded corners and a Mica (or, for popups, acrylic) caption on Windows 11.</summary>
    public static void Apply(Form f, bool popup = false)
    {
        f.BackColor = Bg;
        f.ForeColor = Text;
        f.Font = Font(10);
        f.Icon = AppIcon;
        f.HandleCreated += (_, _) =>
        {
            var on = Light ? 0 : 1;
            DwmSetWindowAttribute(f.Handle, 20, ref on, sizeof(int));
            var round = 2;
            DwmSetWindowAttribute(f.Handle, 33, ref round, sizeof(int));
            var backdrop = popup ? 3 : 2; // DWMWA_SYSTEMBACKDROP_TYPE: Mica / acrylic; ignored before Windows 11 22H2
            DwmSetWindowAttribute(f.Handle, 38, ref backdrop, sizeof(int));
        };
    }

    public static Button Button(string text, Color back, Color hover)
    {
        var b = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = back == Accent ? OnAccent : Text,
            Font = Font(10), Height = 34, Cursor = Cursors.Hand, AutoSize = false,
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = hover;
        b.FlatAppearance.MouseDownBackColor = back;
        b.Paint += (_, _) => b.Region = Round(b.ClientRectangle, 4);
        return b;
    }

    public static TextBox Field(bool password = false) => new()
    {
        BorderStyle = BorderStyle.None, BackColor = FieldBg, ForeColor = Text,
        Font = Font(11), UseSystemPasswordChar = password, Width = 240,
    };

    /// <summary>Windows 11 text box frame around a borderless field: rounded 1px stroke, darker bottom line (accent while focused).</summary>
    public static Panel Frame(TextBox box)
    {
        var p = new Panel { BackColor = FieldBg, Padding = new Padding(10, 7, 10, 4), Height = 34 };
        box.Dock = DockStyle.Fill;
        p.Controls.Add(box);
        p.Click += (_, _) => box.Focus();
        box.GotFocus += (_, _) => p.Invalidate();
        box.LostFocus += (_, _) => p.Invalidate();
        p.Resize += (_, _) => p.Region = Round(new Rectangle(0, 0, p.Width + 1, p.Height + 1), 4);
        p.Paint += (_, e) =>
        {
            using var stroke = new Pen(Stroke);
            e.Graphics.DrawRectangle(stroke, 0, 0, p.Width - 1, p.Height - 1);
            var focused = box.Focused;
            using var bottom = new Pen(focused ? Accent : BottomLine, focused ? 2 : 1);
            e.Graphics.DrawLine(bottom, 1, p.Height - 1, p.Width - 2, p.Height - 1);
        };
        return p;
    }

    public static Label Label(string text, float size = 10, FontStyle style = FontStyle.Regular, Color? color = null) => new()
    {
        Text = text, AutoSize = true, Font = Font(size, style), ForeColor = color ?? Text, BackColor = Color.Transparent,
    };

    public static Region Round(Rectangle r, int radius)
    {
        using var p = new GraphicsPath();
        var d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return new Region(p);
    }
}

/// <summary>
/// First-run setup (also the password-protected settings): cabinet, PC number, password, UI language and, in settings,
/// the pinned teachers (remove, allow the pending one). Teacher changes are saved at once through <see cref="TeacherTrust.Changed"/>.
/// </summary>
internal sealed class SetupForm : Form
{
    private readonly TextBox _cab = Theme.Field(), _pc = Theme.Field(), _pw = Theme.Field(true);
    private readonly Picker _lang = new();
    private readonly List<(Control C, string Key)> _texts = [];
    private readonly TeacherTrust? _trust;
    private readonly FlowLayoutPanel _teachers = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Card };
    public ShanyraqConfig.StudentSettings? Result { get; private set; }
    /// <summary>The chosen UI language id.</summary>
    public string Lang => L.Languages[Math.Max(0, _lang.SelectedIndex)].Id;

    public SetupForm(ShanyraqConfig.StudentSettings? current = null, TeacherTrust? trust = null)
    {
        _trust = trust;
        Theme.Apply(this);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(460, 466);

        var title = Theme.Label("Shanyraq", 18, FontStyle.Bold);
        title.Location = new Point(28, 22);
        var sub = Text_(Theme.Label("", 10, color: Theme.Muted), "SetupSub");
        sub.Location = new Point(30, 62);
        Controls.AddRange([title, sub]);

        var y = 104;
        foreach (var (label, box) in new (string, Control)[] { ("RoomNoLabel", _cab), ("PcNoLabel", _pc), ("RoomPwLabel", _pw), ("LangLabel", _lang) })
        {
            var l = Text_(Theme.Label("", 10, color: Theme.Muted), label);
            l.Location = new Point(30, y);
            Control c = box is TextBox t ? Theme.Frame(t) : box;
            c.Height = 34;
            c.Location = new Point(30, y + 24);
            c.Width = 400;
            Controls.AddRange([l, c]);
            y += 66;
        }
        if (trust is not null)
        {
            var head = Text_(Theme.Label("", 10, color: Theme.Muted), "TeachersSec");
            head.Location = new Point(30, y);
            _teachers.SetBounds(30, y + 24, 400, 130);
            Controls.AddRange([head, _teachers]);
            y += 164;
            ClientSize = new Size(460, 466 + 164);
            trust.Changed += OnTrustChanged;
            FormClosed += (_, _) => trust.Changed -= OnTrustChanged;
        }
        var hint = Text_(Theme.Label("", 9, color: Theme.Muted), "PwHint");
        hint.Location = new Point(30, y + 2);
        var ok = Text_(Theme.Button("", Theme.Accent, Theme.AccentHover), "Install");
        ok.SetBounds(290, y + 36, 140, 40);
        ok.Click += (_, _) => Submit();
        AcceptButton = ok;
        Controls.AddRange([hint, ok]);

        _lang.Items.AddRange(L.Languages.Select(x => x.Name));
        _lang.SelectedIndex = Array.FindIndex(L.Languages, x => x.Id == L.Lang);
        _lang.SelectedIndexChanged += (_, _) => { L.Set(Lang); Relabel(); }; // the form switches at once
        Relabel();

        if (current is not null) { _cab.Text = current.Cab; _pc.Text = current.Pc > 0 ? current.Pc.ToString() : ""; _pw.Text = current.Pw; }
        Shown += (_, _) => { ActiveControl = ok; _cab.SelectionLength = 0; };
    }

    private T Text_<T>(T c, string key) where T : Control
    {
        _texts.Add((c, key));
        return c;
    }

    private void Relabel()
    {
        Text = L.T("SetupTitle");
        foreach (var (c, key) in _texts) c.Text = L.T(key);
        FillTeachers();
    }

    private void OnTrustChanged(TeacherTrust _)
    {
        if (IsHandleCreated) BeginInvoke(FillTeachers);
    }

    /// <summary>One row per pinned teacher (name, fingerprint, Remove) plus the pending one with Allow.</summary>
    private void FillTeachers()
    {
        if (_trust is null) return;
        _teachers.SuspendLayout();
        foreach (Control c in _teachers.Controls.Cast<Control>().ToList()) c.Dispose();
        _teachers.Controls.Clear();
        if (_trust.Pending is { } p)
            _teachers.Controls.Add(Row(L.F("TeacherPendingRow", p.Name, TeacherTrust.Grouped(p.Fp)), "TeacherAllow", true, () => _trust.AllowPending(p.Fp)));
        foreach (var t in _trust.Trusted)
            _teachers.Controls.Add(Row($"{t.Name} · {TeacherTrust.Grouped(t.Fp)}", "TeacherRemove", false, () => _trust.Remove(t.Pk)));
        if (_teachers.Controls.Count == 0)
        {
            var none = Theme.Label(L.T("TeachersNone"), 9, color: Theme.Muted);
            none.MaximumSize = new Size(370, 0);
            none.Margin = new Padding(8);
            _teachers.Controls.Add(none);
        }
        _teachers.ResumeLayout();
    }

    private Panel Row(string text, string button, bool accent, Action click)
    {
        var row = new Panel { Width = 376, Height = 40, Margin = new Padding(2), BackColor = Theme.Card };
        var l = Theme.Label(text, 9, accent ? FontStyle.Bold : FontStyle.Regular);
        l.AutoSize = false;
        l.SetBounds(6, 0, 250, 40);
        l.TextAlign = ContentAlignment.MiddleLeft;
        var b = accent ? Theme.Button(L.T(button), Theme.Accent, Theme.AccentHover) : Theme.Button(L.T(button), Theme.FieldBg, Theme.FieldHover);
        b.SetBounds(262, 4, 110, 32);
        b.Click += (_, _) => click();
        row.Controls.AddRange([l, b]);
        return row;
    }

    private void Submit()
    {
        var cab = _cab.Text.Trim();
        var pw = _pw.Text.Trim();
        if (cab.Length == 0 || pw.Length == 0 || !int.TryParse(_pc.Text.Trim(), out var pc) || pc < 0)
        {
            MessageBox.Show(this, L.T("FillAll"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Result = new(cab, pc, pw);
        DialogResult = DialogResult.OK;
    }
}

/// <summary>Windows 11 ComboBox look: same frame as <see cref="Theme.Frame"/>, chevron E70D, owner-drawn dropdown list.</summary>
internal sealed class Picker : Control
{
    public List<string> Items { get; } = [];
    private int _index = -1;
    private bool _hover;
    public event EventHandler? SelectedIndexChanged;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _index;
        set { if (_index == value) return; _index = value; Invalidate(); SelectedIndexChanged?.Invoke(this, EventArgs.Empty); }
    }

    private static readonly string Icons = FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    public Picker()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Selectable, true);
        Font = Theme.Font(11);
        Height = 34;
        Cursor = Cursors.Hand;
        TabStop = true;
        Resize += (_, _) => Region = Theme.Round(new Rectangle(0, 0, Width + 1, Height + 1), 4);
        MouseEnter += (_, _) => { _hover = true; Invalidate(); };
        MouseLeave += (_, _) => { _hover = false; Invalidate(); };
        GotFocus += (_, _) => Invalidate();
        LostFocus += (_, _) => Invalidate();
        MouseDown += (_, _) => { Focus(); Open(); };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Space or Keys.F4 || (e.Alt && e.KeyCode == Keys.Down)) Open();
            else if (e.KeyCode == Keys.Down && _index < Items.Count - 1) SelectedIndex++;
            else if (e.KeyCode == Keys.Up && _index > 0) SelectedIndex--;
        };
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down || base.IsInputKey(k);

    private void Open()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = false, BackColor = Theme.Card, ForeColor = Theme.Text, Font = Font, Renderer = new ListRenderer(), Padding = new Padding(4) };
        for (var i = 0; i < Items.Count; i++)
        {
            var n = i;
            menu.Items.Add(new ToolStripMenuItem(Items[i], null, (_, _) => SelectedIndex = n)
            {
                AutoSize = false, Width = Width - 10, Height = 36, Padding = new Padding(8, 0, 8, 0), Checked = i == _index, ForeColor = Theme.Text,
            });
        }
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, new Point(0, Height + 2));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(_hover ? Theme.FieldHover : Theme.FieldBg);
        using (var stroke = new Pen(Theme.Stroke)) g.DrawRectangle(stroke, 0, 0, Width - 1, Height - 1);
        using (var bottom = new Pen(Focused ? Theme.Accent : Theme.BottomLine, Focused ? 2 : 1)) g.DrawLine(bottom, 1, Height - 1, Width - 2, Height - 1);
        if (_index >= 0)
            TextRenderer.DrawText(g, Items[_index], Font, new Rectangle(11, 0, Width - 44, Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        using var icon = new Font(Icons, 9);
        TextRenderer.DrawText(g, "\uE70D", icon, new Rectangle(Width - 36, 0, 26, Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
    }

    /// <summary>Dropdown list like Windows 11: rounded selection fill with an accent pill on the current item.</summary>
    private sealed class ListRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Theme.Card);
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var p = new Pen(Theme.Stroke);
            e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var it = (ToolStripMenuItem)e.Item;
            if (!it.Selected && !it.Checked) return;
            var r = new Rectangle(2, 2, it.Width - 4, it.Height - 4);
            using var b = new SolidBrush(Theme.FieldHover);
            e.Graphics.FillRectangle(b, r);
            if (it.Checked) { using var a = new SolidBrush(Theme.Accent); e.Graphics.FillRectangle(a, 3, it.Height / 2 - 8, 3, 16); }
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Theme.Text;
            e.TextRectangle = new Rectangle(14, 0, e.Item.Width - 20, e.Item.Height);
            e.TextFormat = TextFormatFlags.VerticalCenter | TextFormatFlags.Left;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }
    }
}

/// <summary>Topmost popup used for teacher messages and notices.</summary>
internal sealed class NoticeForm : Form
{
    public NoticeForm(string title, string text, Color titleColor, float textSize = 16)
    {
        Theme.Apply(this, popup: true);
        Text = title;
        TopMost = true;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(30, 20, 30, 20);

        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Theme.Bg, WrapContents = false };
        panel.Controls.Add(Theme.Label(title, 12, FontStyle.Bold, titleColor));
        var body = Theme.Label(text, textSize);
        body.MaximumSize = new Size(560, 0);
        body.Margin = new Padding(0, 14, 0, 18);
        panel.Controls.Add(body);
        var ok = Theme.Button(L.T("GotIt"), Theme.Accent, Theme.AccentHover);
        ok.Width = 150;
        ok.Click += (_, _) => Close();
        panel.Controls.Add(ok);
        Controls.Add(panel);
        AcceptButton = ok;
        Shown += (_, _) =>
        {
            var wa = Screen.PrimaryScreen!.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 3);
            Activate();
        };
    }
}

/// <summary>Red "teacher is controlling" banner at the top of the screen; hides 4 s after the last ping.</summary>
internal sealed class Banner : Form
{
    private readonly System.Windows.Forms.Timer _hide = new() { Interval = 4000 };

    public Banner()
    {
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Theme.Danger;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var l = Theme.Label(L.T("Controlling"), 11, FontStyle.Bold);
        l.Margin = new Padding(16, 8, 16, 8);
        Controls.Add(new FlowLayoutPanel { AutoSize = true, Controls = { l }, BackColor = Theme.Danger });
        _hide.Tick += (_, _) => { _hide.Stop(); Hide(); };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x80 | 0x20; // NOACTIVATE | TOOLWINDOW | TRANSPARENT (click-through)
            return cp;
        }
    }

    public void Ping()
    {
        if (!Visible) Show();
        var b = Screen.PrimaryScreen!.Bounds;
        Location = new Point(b.Left + (b.Width - Width) / 2, b.Top);
        Region = Theme.Round(new Rectangle(0, -10, Width, Height + 10), 10);
        _hide.Stop();
        _hide.Start();
    }
}
