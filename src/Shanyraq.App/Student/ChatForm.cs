using System.IO;
using System.Drawing;
using System.Windows.Forms;
using Shanyraq.Core;

namespace Shanyraq.Student;

/// <summary>
/// Small non-modal chat with the teacher, docked above the tray (bottom-right of the work area).
/// Enter sends, Shift+Enter makes a new line. Lines that could not be pushed stay queued in the
/// <see cref="StudentServer"/> outbox and are shown as "кезекте" until the teacher takes them.
/// </summary>
internal sealed class ChatForm : Form
{
    private const int BubbleMax = 250;
    private readonly Func<string, Task<ChatMessage>> _send;
    private readonly Func<string, bool> _delivered;
    private readonly FlowLayoutPanel _list = new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Dock = DockStyle.Fill,
        BackColor = Theme.Bg, Padding = new Padding(12, 8, 4, 8),
    };
    private readonly TextBox _input = new()
    {
        Multiline = true, BorderStyle = BorderStyle.None, BackColor = Theme.FieldBg, ForeColor = Theme.Text,
        Font = Theme.Font(10.5f), Dock = DockStyle.Fill, AcceptsReturn = false,
    };
    private readonly Label _hint = Theme.Label("", 8.5f, color: Theme.Muted);
    private readonly List<(string Id, Label Meta, DateTimeOffset At)> _pending = [];
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 1500 };

    public ChatForm(int pc, Func<string, Task<ChatMessage>> send, Func<string, bool> delivered)
    {
        (_send, _delivered) = (send, delivered);
        Theme.Apply(this);
        Text = L.F("ChatWithTeacher", L.Pc(pc));
        FormBorderStyle = FormBorderStyle.FixedSingle; // standard Windows 11 caption (46×32 close button)
        MaximizeBox = MinimizeBox = false;
        TopMost = true;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(360, 460);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 84, BackColor = Theme.Card, Padding = new Padding(12, 10, 12, 6) };
        var sendBtn = Theme.Button(L.T("Send"), Theme.Accent, Theme.AccentHover);
        sendBtn.Dock = DockStyle.Right;
        sendBtn.Width = 92;
        sendBtn.Click += (_, _) => _ = SendAsync();
        var field = new Panel { Dock = DockStyle.Fill, BackColor = Theme.FieldBg, Padding = new Padding(8, 6, 8, 4), Margin = new Padding(0) };
        field.Controls.Add(_input);
        var gap = new Panel { Dock = DockStyle.Right, Width = 8, BackColor = Theme.Card };
        var row = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Theme.Card };
        row.Controls.AddRange([field, gap, sendBtn]);
        _hint.Text = L.T("ChatHint");
        _hint.Dock = DockStyle.Bottom;
        _hint.AutoSize = false;
        _hint.Height = 20;
        _hint.TextAlign = ContentAlignment.MiddleLeft;
        bottom.Controls.AddRange([_hint, row]);
        var line = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Color.FromArgb(Theme.Light ? 0xDD : 0x3A, Theme.Light ? 0xD4 : 0x35, Theme.Light ? 0xC6 : 0x2F) };

        Controls.Add(_list);
        Controls.Add(line);
        Controls.Add(bottom);

        _input.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (e.Shift) { _input.SelectedText = Environment.NewLine; return; }
            _ = SendAsync();
        };
        _list.Resize += (_, _) => Relayout();
        _poll.Tick += (_, _) => CheckPending();
        _poll.Start();
        FormClosing += (_, e) =>
        {
            // closing just hides: the history of this session stays
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
        Disposed += (_, _) => _poll.Dispose();
    }

    /// <summary>Teacher lines must not steal the keyboard from the student's work.</summary>
    protected override bool ShowWithoutActivation => true;

    /// <summary>Bottom-right of the primary work area, just above the tray.</summary>
    public void Place()
    {
        var wa = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(wa.Right - Width - 12, wa.Bottom - Height - 12);
    }

    public void FocusInput()
    {
        Activate();
        _input.Focus();
    }

    public void Add(ChatMessage m, bool pending = false)
    {
        var mine = !m.FromTeacher;
        var bubble = new Label
        {
            Text = m.Text, AutoSize = true, MaximumSize = new Size(BubbleMax, 0), Font = Theme.Font(10.5f),
            Padding = new Padding(10, 7, 10, 8), Margin = new Padding(0, 6, 0, 0),
            BackColor = mine ? Theme.Accent : Theme.Card, ForeColor = mine ? Theme.OnAccent : Theme.Text,
            Tag = mine,
        };
        bubble.SizeChanged += (_, _) => bubble.Region = Theme.Round(new Rectangle(0, 0, bubble.Width, bubble.Height), 8);
        var meta = Theme.Label(Meta(m, pending), 8, color: Theme.Muted);
        meta.Margin = new Padding(2, 2, 2, 0);
        meta.Tag = mine;
        _list.Controls.Add(bubble);
        _list.Controls.Add(meta);
        if (pending) _pending.Add((m.Id, meta, m.At));
        Relayout();
        _list.ScrollControlIntoView(meta);
    }

    private static string Meta(ChatMessage m, bool pending) =>
        L.T(m.FromTeacher ? "Teacher" : "Me") + " · " + m.At.ToLocalTime().ToString("HH:mm") + (pending ? " · " + L.T("ChatQueued") : "");

    /// <summary>Own lines go to the right edge, teacher lines stay left.</summary>
    private void Relayout()
    {
        var width = _list.ClientSize.Width - _list.Padding.Horizontal - 2;
        foreach (Control c in _list.Controls)
        {
            var left = c.Tag is true ? Math.Max(0, width - c.PreferredSize.Width) : 0;
            c.Margin = new Padding(left, c.Margin.Top, 0, c.Margin.Bottom);
        }
    }

    private async Task SendAsync()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0) return;
        _input.Clear();
        ChatMessage m;
        try { m = await _send(text); }
        catch { _hint.Text = L.T("ChatFailed"); return; }
        Add(m, !_delivered(m.Id));
    }

    private void CheckPending()
    {
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            var (id, meta, at) = _pending[i];
            if (!_delivered(id)) continue;
            meta.Text = L.T("Me") + " · " + at.ToLocalTime().ToString("HH:mm");
            _pending.RemoveAt(i);
        }
    }

    /// <summary>Window with sample lines for --screenshot-chat (no network).</summary>
    public static ChatForm Sample()
    {
        var f = new ChatForm(7, t => Task.FromResult(new ChatMessage("x", DateTimeOffset.Now, false, t)), _ => true);
        var t0 = DateTimeOffset.Now.Date.AddHours(10).AddMinutes(12);
        f.Add(new("1", t0, true, "Айгерім, 3-тапсырманы аяқтадың ба?"));
        f.Add(new("2", t0.AddMinutes(1), false, "Иә, бірақ кестедегі формула қате шығып тұр"));
        f.Add(new("3", t0.AddMinutes(2), true, "B2 ұяшығын тексер: = белгісі жоқ сияқты. Түзеткен соң файлды маған жібер."));
        f.Add(new("4", t0.AddMinutes(3), false, "Рақмет, шықты!"), pending: true);
        f._input.Text = "Файлды қазір жіберемін";
        f.Shown += (_, _) => { f._input.SelectionStart = f._input.Text.Length; f._input.SelectionLength = 0; };
        return f;
    }
}
