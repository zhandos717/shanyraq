using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Shanyraq.Agent;

/// <summary>Dark flat look for the agent's small windows.</summary>
internal static class Theme
{
    // warm graphite, ivory text, one brass accent (same palette as the teacher app)
    /// <summary>Follows Windows app light/dark ("Жүйе"): Шаңырақ palette when dark, Киіз when light.</summary>
    public static readonly bool Light = Shanyraq.Core.SystemTheme.AppsUseLight();
    public static readonly Color Bg = Light ? Color.FromArgb(0xF4, 0xEF, 0xE6) : Color.FromArgb(0x1C, 0x1A, 0x17);
    public static readonly Color Card = Light ? Color.FromArgb(0xFB, 0xF8, 0xF2) : Color.FromArgb(0x24, 0x21, 0x1D);
    public static readonly Color FieldBg = Light ? Color.FromArgb(0xFF, 0xFF, 0xFF) : Color.FromArgb(0x2C, 0x28, 0x23);
    public static readonly Color Text = Light ? Color.FromArgb(0x2A, 0x25, 0x1F) : Color.FromArgb(0xED, 0xE6, 0xDA);
    public static readonly Color Muted = Light ? Color.FromArgb(0x6E, 0x64, 0x57) : Color.FromArgb(0xA3, 0x9A, 0x8C);
    public static readonly Color Accent = Light ? Color.FromArgb(0xA6, 0x5A, 0x33) : Color.FromArgb(0xC9, 0xA1, 0x5B);
    public static readonly Color AccentHover = Light ? Color.FromArgb(0x8F, 0x4B, 0x29) : Color.FromArgb(0xD8, 0xB2, 0x6E);
    public static readonly Color OnAccent = Light ? Color.White : Color.FromArgb(0x1C, 0x1A, 0x17);
    public static readonly Color Danger = Light ? Color.FromArgb(0xA3, 0x40, 0x2A) : Color.FromArgb(0xB5, 0x52, 0x3B);

    public static Font Font(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI", size, style);

    public static Icon AppIcon
    {
        get
        {
            using var s = typeof(Theme).Assembly.GetManifestResourceStream("shanyraq.ico")!;
            return new Icon(s);
        }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Dark title bar and rounded corners on Windows 11.</summary>
    public static void Apply(Form f)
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
        };
    }

    public static Button Button(string text, Color back, Color hover)
    {
        var b = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = back == Accent ? OnAccent : Text,
            Font = Font(10.5f, FontStyle.Bold), Height = 36, Cursor = Cursors.Hand, AutoSize = false,
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = hover;
        b.FlatAppearance.MouseDownBackColor = back;
        b.Paint += (_, _) => b.Region = Round(b.ClientRectangle, 6);
        return b;
    }

    public static TextBox Field(bool password = false) => new()
    {
        BorderStyle = BorderStyle.FixedSingle, BackColor = FieldBg, ForeColor = Text,
        Font = Font(11), UseSystemPasswordChar = password, Width = 240,
    };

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

/// <summary>First-run setup: cabinet, PC number, password (Python student_setup()).</summary>
internal sealed class SetupForm : Form
{
    private readonly TextBox _cab = Theme.Field(), _pc = Theme.Field(), _pw = Theme.Field(true);
    public Shanyraq.Core.ShanyraqConfig.StudentSettings? Result { get; private set; }

    public SetupForm(Shanyraq.Core.ShanyraqConfig.StudentSettings? current = null)
    {
        Theme.Apply(this);
        Text = "Shanyraq — Оқушы — орнату";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(460, 400);

        var title = Theme.Label("Shanyraq", 18, FontStyle.Bold);
        title.Location = new Point(28, 22);
        var sub = Theme.Label("Бұл компьютер қай кабинетте және нешінші компьютер?", 10, color: Theme.Muted);
        sub.Location = new Point(30, 62);
        Controls.AddRange([title, sub]);

        var y = 104;
        foreach (var (label, box) in new[] { ("Кабинет нөмірі:", _cab), ("Компьютер нөмірі:", _pc), ("Кабинет паролі:", _pw) })
        {
            var l = Theme.Label(label, 10, color: Theme.Muted);
            l.Location = new Point(30, y);
            box.Location = new Point(30, y + 24);
            box.Width = 400;
            Controls.AddRange([l, box]);
            y += 66;
        }
        var hint = Theme.Label("Пароль мұғалім компьютеріндегімен бірдей болуы керек.", 9, color: Theme.Muted);
        hint.Location = new Point(30, y + 2);
        var ok = Theme.Button("Орнату", Theme.Accent, Theme.AccentHover);
        ok.SetBounds(290, y + 36, 140, 40);
        ok.Click += (_, _) => Submit();
        AcceptButton = ok;
        Controls.AddRange([hint, ok]);

        if (current is not null) { _cab.Text = current.Cab; _pc.Text = current.Pc.ToString(); _pw.Text = current.Pw; }
        Shown += (_, _) => { ActiveControl = ok; _cab.SelectionLength = 0; };
    }

    private void Submit()
    {
        var cab = _cab.Text.Trim();
        var pw = _pw.Text.Trim();
        if (cab.Length == 0 || pw.Length == 0 || !int.TryParse(_pc.Text.Trim(), out var pc) || pc < 0)
        {
            MessageBox.Show(this, "Барлық өрісті толтырыңыз (компьютер нөмірі — сан).", "Қате", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Result = new(cab, pc, pw);
        DialogResult = DialogResult.OK;
    }
}

/// <summary>Topmost popup used for teacher messages and notices.</summary>
internal sealed class NoticeForm : Form
{
    public NoticeForm(string title, string text, Color titleColor, float textSize = 16)
    {
        Theme.Apply(this);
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
        var ok = Theme.Button("Түсінікті", Theme.Accent, Theme.AccentHover);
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
        var l = Theme.Label("Мұғалім компьютерді басқарып жатыр", 11, FontStyle.Bold);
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
