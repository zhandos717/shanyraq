using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Synyp.Core;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using Image = System.Windows.Controls.Image;

namespace Synyp.Teacher;

/// <summary>One student's screen: view only, or remote control (mouse + keyboard forwarded as "input" events).</summary>
public sealed class ScreenWindow : FluentWindow
{
    private readonly Classroom _room;
    private readonly StudentVm _s;
    private readonly bool _control;
    private readonly Image _img = new() { Stretch = Stretch.Uniform, Focusable = true };
    private readonly TextBlock _placeholder = new() { Text = "Жүктелуде…", Foreground = Brushes.White, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { Foreground = Dialogs.Res("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
    private readonly ComboBox _quality = new() { Width = 190 };
    private readonly CancellationTokenSource _cts = new();
    private readonly Channel<JsonObject> _events = Channel.CreateUnbounded<JsonObject>();
    private readonly SemaphoreSlim _wantFrame = new(0);
    private readonly HashSet<int> _pressed = [];
    private long _lastMove;

    public ScreenWindow(Classroom room, StudentVm s, bool control, Window owner)
    {
        (_room, _s, _control) = (room, s, control);
        Title = control ? $"🖱 {s.Name} — басқару (тінтуір мен пернетақта осы терезеде жұмыс істейді)" : $"{s.Name} — экран";
        WindowBackdropType = WindowBackdropType.None;
        ExtendsContentIntoTitleBar = true;
        Background = Brushes.Black;
        Owner = owner;
        var wa = SystemParameters.WorkArea;
        (Width, Height, Left, Top) = (wa.Width * 0.85, wa.Height * 0.85, wa.Left + 30, wa.Top + 30);

        foreach (var p in Presets.Quality) _quality.Items.Add(p.Label);
        _quality.SelectedIndex = control ? 1 : 2;

        var root = Dialogs.Frame(this);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 12, 8) };
        bar.Children.Add(new TextBlock { Text = "Сапа:", Foreground = Dialogs.Res("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        bar.Children.Add(_quality);
        bar.Children.Add(_status);
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(new Grid { Background = Brushes.Black, Children = { _placeholder, _img } });

        if (control)
        {
            _status.Text = "Әрекет күтілуде…";
            _img.MouseMove += OnMove;
            _img.MouseDown += (_, e) => OnButton(e, true);
            _img.MouseUp += (_, e) => OnButton(e, false);
            _img.MouseWheel += (_, e) => Put(new JsonObject { ["t"] = "wheel", ["d"] = e.Delta });
            PreviewKeyDown += OnKeyDown;
            PreviewKeyUp += OnKeyUp;
            PreviewTextInput += OnText;
            _ = Task.Run(SendLoop);
        }
        Loaded += (_, _) => { _img.Focus(); _ = FrameLoop(); };
        Closed += (_, _) => Shutdown();
    }

    private (int W, int Q) Preset => Presets.Quality[Math.Max(0, _quality.SelectedIndex)] is var p ? (p.W, p.Q) : default;

    // ------------------------------------------------------------------ frames
    private async Task FrameLoop()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            var (w, q) = Preset;
            var sw = Stopwatch.StartNew();
            byte[]? data = null;
            try { data = await _room.GetScreenAsync(_s, w, q, ct); } catch { }
            if (ct.IsCancellationRequested) break;
            if (data is not null)
            {
                var img = await Task.Run(() => Imaging.Decode(data));
                _img.Source = img;
                _placeholder.Text = "";
                if (!_control) _status.Text = $"{data.Length / 1024} КБ · {sw.Elapsed.TotalSeconds:0.0} с";
            }
            else
            {
                _img.Source = null;
                _placeholder.Text = "Экран алынбады (компьютер өшірулі?)";
            }
            // view: ~1 frame/s (as Python); control: immediately after input, otherwise every 0.4 s
            try { await _wantFrame.WaitAsync(_control ? 400 : 1000, ct); } catch { break; }
        }
    }

    // ------------------------------------------------------------------ input
    private void Put(JsonObject e) => _events.Writer.TryWrite(e);

    private (double X, double Y) Norm(MouseEventArgs e)
    {
        var p = e.GetPosition(_img);
        return (Math.Clamp(p.X / Math.Max(1, _img.ActualWidth), 0, 1), Math.Clamp(p.Y / Math.Max(1, _img.ActualHeight), 0, 1));
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        var now = Environment.TickCount64;
        if (now - _lastMove < 40) return;
        _lastMove = now;
        var (x, y) = Norm(e);
        Put(new JsonObject { ["t"] = "move", ["x"] = x, ["y"] = y });
    }

    private void OnButton(MouseButtonEventArgs e, bool down)
    {
        var (x, y) = Norm(e);
        var b = e.ChangedButton switch { MouseButton.Right => "r", MouseButton.Middle => "m", _ => "l" };
        Put(new JsonObject { ["t"] = down ? "down" : "up", ["b"] = b, ["x"] = x, ["y"] = y });
        _img.Focus();
        e.Handled = true;
    }

    /// <summary>Keys that produce text when no Ctrl/Alt is held; they are sent as "char" from TextInput.</summary>
    private static bool IsTextKey(Key k) =>
        k is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.NumPad9 or >= Key.Oem1 and <= Key.Oem102
            or Key.Space or Key.Multiply or Key.Add or Key.Subtract or Key.Decimal or Key.Divide;

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        var plain = (mods & (ModifierKeys.Control | ModifierKeys.Alt)) == 0;
        if (plain && IsTextKey(key)) return; // TextInput will follow
        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;
        _pressed.Add(vk);
        Put(new JsonObject { ["t"] = "vk", ["k"] = vk, ["down"] = true });
        e.Handled = true;
    }

    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        var vk = KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);
        if (_pressed.Remove(vk)) Put(new JsonObject { ["t"] = "vk", ["k"] = vk, ["down"] = false });
        e.Handled = true;
    }

    private void OnText(object sender, TextCompositionEventArgs e)
    {
        foreach (var r in e.Text.EnumerateRunes())
            if (!Rune.IsControl(r)) Put(new JsonObject { ["t"] = "char", ["c"] = r.ToString() });
        e.Handled = true;
    }

    private async Task SendLoop()
    {
        var ct = _cts.Token;
        var reader = _events.Reader;
        try
        {
            while (await reader.WaitToReadAsync(ct))
            {
                var batch = new JsonArray();
                while (batch.Count < 60 && reader.TryRead(out var ev))
                {
                    // coalesce consecutive moves
                    if (Json.Str(ev["t"]) == "move" && batch.Count > 0 && Json.Str(batch[batch.Count - 1]!["t"]) == "move") batch.RemoveAt(batch.Count - 1);
                    batch.Add(ev);
                }
                string msg;
                try
                {
                    var n = _room.Demo ? batch.Count : await _room.Client.InputAsync(_s.Ip, batch, ct);
                    msg = n is null ? "⚠ оқушы жауап бермеді (агент ескі нұсқа болуы мүмкін)" : $"✔ оқушы {n} әрекетті қабылдады";
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { msg = "⚠ қате: " + ex.Message; }
                _ = Dispatcher.InvokeAsync(() => _status.Text = msg);
                _wantFrame.Release();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Shutdown()
    {
        _cts.Cancel();
        if (_control && _pressed.Count > 0 && !_room.Demo)
        {
            // release keys still held on the student
            var up = new JsonArray(_pressed.Select(k => (JsonNode)new JsonObject { ["t"] = "vk", ["k"] = k, ["down"] = false }).ToArray());
            _ = _room.Client.InputAsync(_s.Ip, up);
        }
    }
}
