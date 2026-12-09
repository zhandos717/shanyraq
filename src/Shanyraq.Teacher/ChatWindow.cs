using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

/// <summary>Two-way chat with one student PC. Several can be open at once (one per PC).</summary>
public sealed class ChatWindow : AppWindow
{
    private readonly Classroom _room;
    private readonly StudentVm _s;
    private readonly StackPanel _list = new() { Margin = new Thickness(18, 6, 18, 10) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBox _input = new() { TextWrapping = TextWrapping.Wrap, MaxLength = ChatWire.MaxChars, MinHeight = 40, MaxHeight = 120, VerticalContentAlignment = VerticalAlignment.Center, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _status = new() { FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _notice = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _empty = new() { Text = L.T("ChatEmpty"), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 0) };

    public ChatWindow(Classroom room, StudentVm s, Window owner)
    {
        (_room, _s) = (room, s);
        Title = L.F("ChatTitle", s.Name);
        (Width, Height, MinWidth, MinHeight) = (440, 600, 340, 380);
        Owner = null; // independent windows: the teacher keeps several open beside the main window
        WindowStartupLocation = WindowStartupLocation.Manual;
        var n = owner.OwnedWindows.Count + Application.Current.Windows.OfType<ChatWindow>().Count();
        (Left, Top) = (owner.Left + owner.ActualWidth - Width - 40 - n * 28, owner.Top + 90 + n * 28);

        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        _notice.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");

        var root = new DockPanel();
        Content = root;

        // header
        var head = new StackPanel { Margin = new Thickness(22, 2, 22, 12) };
        head.Children.Add(new TextBlock { Text = s.Name, FontSize = 20, FontWeight = FontWeights.SemiBold });
        head.Children.Add(_status);
        head.Children.Add(_notice);
        var headBorder = new Border { Child = head, BorderThickness = new Thickness(0, 0, 0, 1) };
        headBorder.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        DockPanel.SetDock(headBorder, Dock.Top);
        root.Children.Add(headBorder);

        // input row
        var send = Dialogs.Button(L.T("Send"), "", () => _ = Send(), "Primary");
        send.Margin = new Thickness(10, 0, 0, 0);
        send.VerticalAlignment = VerticalAlignment.Bottom;
        send.MinHeight = 40;
        var row = new DockPanel { Margin = new Thickness(18, 12, 18, 6) };
        DockPanel.SetDock(send, Dock.Right);
        row.Children.Add(send);
        row.Children.Add(_input);
        var hint = new TextBlock { Text = L.T("ChatHint"), FontSize = 11, Margin = new Thickness(20, 0, 18, 12) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        var bottom = new StackPanel();
        bottom.Children.Add(row);
        bottom.Children.Add(hint);
        var bottomBorder = new Border { Child = bottom, BorderThickness = new Thickness(0, 1, 0, 0) };
        bottomBorder.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        bottomBorder.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        DockPanel.SetDock(bottomBorder, Dock.Bottom);
        root.Children.Add(bottomBorder);

        _scroll.Content = _list;
        root.Children.Add(_scroll);

        _input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                var i = _input.CaretIndex;
                _input.Text = _input.Text.Insert(i, Environment.NewLine);
                _input.CaretIndex = i + Environment.NewLine.Length;
            }
            else _ = Send();
        };
        s.PropertyChanged += OnStudentChanged;
        Closed += (_, _) => s.PropertyChanged -= OnStudentChanged;
        Activated += (_, _) => s.Unread = 0;
        Loaded += (_, _) => { _input.Focus(); _scroll.ScrollToEnd(); };

        foreach (var m in room.ChatLog(s)) Append(m, scroll: false);
        UpdateStatus();
    }

    private void OnStudentChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StudentVm.Online) or nameof(StudentVm.CanChat) or nameof(StudentVm.StateText)) UpdateStatus();
    }

    private void UpdateStatus()
    {
        _status.Text = L.T(_s.Online ? "StateOn" : "StateOff") + " · " + _s.Ip;
        _notice.Text = _s.Online && !_s.CanChat
            ? L.T("ChatOld")
            : "";
        _notice.Visibility = _notice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetInfo(string text) => _status.Text = L.T(_s.Online ? "StateOn" : "StateOff") + " · " + _s.Ip + (text.Length > 0 ? " · " + text : "");

    /// <summary>Adds one line to the view (history, sent or received).</summary>
    public void Append(ChatMessage m, bool scroll = true)
    {
        _list.Children.Remove(_empty);
        var mine = m.FromTeacher;
        var text = new TextBlock { Text = m.Text, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 20 };
        text.SetResourceReference(TextBlock.ForegroundProperty, mine ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush");
        var bubble = new Border
        {
            Child = text, CornerRadius = mine ? new CornerRadius(12, 12, 3, 12) : new CornerRadius(12, 12, 12, 3),
            Padding = new Thickness(13, 8, 13, 9), MaxWidth = 300, BorderThickness = new Thickness(mine ? 0 : 1),
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0),
        };
        bubble.SetResourceReference(Border.BackgroundProperty, mine ? "AccentFillColorDefaultBrush" : "CardBackgroundFillColorSecondaryBrush");
        bubble.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        var local = m.At.ToLocalTime();
        var when = local.Date == DateTime.Today ? local.ToString("HH:mm") : local.ToString("dd.MM HH:mm");
        var meta = new TextBlock
        {
            Text = (mine ? L.T("Teacher") : _s.Name) + " · " + when, FontSize = 11, Margin = new Thickness(4, 3, 4, 0),
            HorizontalAlignment = bubble.HorizontalAlignment,
        };
        meta.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        _list.Children.Add(bubble);
        _list.Children.Add(meta);
        if (scroll) _scroll.ScrollToEnd();
    }

    private async Task Send()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0) return;
        if (!_s.Online) { SetInfo(L.T("ChatPcOff")); return; }
        _input.Clear();
        SetInfo(L.T("ChatSending"));
        var ok = await _room.SendChatAsync(_s, text);
        if (ok)
        {
            Append(_room.ChatLog(_s)[^1]);
            UpdateStatus();
        }
        else
        {
            _input.Text = text;
            _input.CaretIndex = text.Length;
            SetInfo(L.T("ChatFailed"));
        }
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (_list.Children.Count == 0) _list.Children.Add(_empty);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { public uint Size; public IntPtr Hwnd; public uint Flags, Count, Timeout; }

    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FlashInfo info);

    /// <summary>Blinks the taskbar button until the window is activated.</summary>
    public void Flash()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero) return;
        var fi = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Hwnd = h, Flags = 0x3 | 0xC, Count = 0, Timeout = 0 };
        FlashWindowEx(ref fi);
    }
}
