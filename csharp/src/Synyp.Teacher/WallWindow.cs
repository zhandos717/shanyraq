using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Synyp.Core;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using Image = System.Windows.Controls.Image;

namespace Synyp.Teacher;

/// <summary>Live mosaic of all (selected) screens with speed/quality presets, fps and bandwidth.</summary>
public sealed class WallWindow : FluentWindow
{
    private sealed class Tile
    {
        public required StudentVm S;
        public readonly TextBlock Title = new() { Foreground = new SolidColorBrush(Color.FromRgb(0xCF, 0xD6, 0xEA)), FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 4, 8, 4) };
        public readonly Image Img = new() { Stretch = Stretch.Uniform };
        public readonly TextBlock Placeholder = new() { Text = "…", Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        public double Fps;
    }

    private readonly Classroom _room;
    private readonly List<Tile> _tiles;
    private readonly UniformGrid _grid = new();
    private readonly ComboBox _speed = new() { Width = 170 }, _quality = new() { Width = 120 };
    private readonly TextBlock _info = new() { Foreground = Dialogs.Res("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    private readonly CancellationTokenSource _cts = new();
    private long _bytes;
    private int _tileW = 300, _tileH = 170;

    public WallWindow(Classroom room, List<StudentVm> students, MainWindow owner)
    {
        _room = room;
        _tiles = students.Select(s => new Tile { S = s }).ToList();
        Title = $"Барлық экран — {students.Count} компьютер  (қос шерту — басқару, F11 — толық экран)";
        WindowBackdropType = WindowBackdropType.None;
        ExtendsContentIntoTitleBar = true;
        Background = Brushes.Black;
        Owner = owner;
        var wa = SystemParameters.WorkArea;
        (Width, Height, Left, Top) = (wa.Width * 0.92, wa.Height * 0.9, wa.Left + 20, wa.Top + 20);

        foreach (var p in Presets.Speeds) _speed.Items.Add(p.Label);
        foreach (var p in Presets.TileQuality) _quality.Items.Add(p.Label);
        _speed.SelectedIndex = 1;
        _quality.SelectedIndex = 1;

        var root = Dialogs.Frame(this);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 12, 8) };
        bar.Children.Add(new TextBlock { Text = "Жылдамдық:", Foreground = Dialogs.Res("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        bar.Children.Add(_speed);
        bar.Children.Add(new TextBlock { Text = "Сапа:", Foreground = Dialogs.Res("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 8, 0) });
        bar.Children.Add(_quality);
        bar.Children.Add(_info);
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(_grid);

        foreach (var t in _tiles)
        {
            var panel = new DockPanel();
            DockPanel.SetDock(t.Title, Dock.Top);
            panel.Children.Add(t.Title);
            panel.Children.Add(new Grid { Background = Brushes.Black, Children = { t.Placeholder, t.Img } });
            var border = new Border { Background = new SolidColorBrush(Color.FromRgb(0x14, 0x17, 0x20)), BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x33, 0x47)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(3), Child = panel, ClipToBounds = true };
            border.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) owner.OpenControl(t.S); };
            t.Title.Text = t.S.Name;
            _grid.Children.Add(border);
        }

        _grid.SizeChanged += (_, _) => Layout();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F11) ToggleFullScreen();
            if (e.Key == Key.Escape && WindowStyle == WindowStyle.None) ToggleFullScreen();
        };
        Loaded += (_, _) =>
        {
            foreach (var t in _tiles) _ = Loop(t);
            _ = Stats();
        };
        Closed += (_, _) => _cts.Cancel();
    }

    private void ToggleFullScreen()
    {
        var full = WindowState != WindowState.Maximized || WindowStyle != WindowStyle.None;
        WindowStyle = full ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        WindowState = full ? WindowState.Maximized : WindowState.Normal;
    }

    /// <summary>Column count that maximises the 16:9 tile size (same as Python layout()).</summary>
    private void Layout()
    {
        double w = _grid.ActualWidth, h = _grid.ActualHeight;
        if (w < 50 || h < 50) return;
        var n = _tiles.Count;
        (double Tw, int Cols, int Rows) best = (-1, 1, n);
        for (var cols = 1; cols <= n; cols++)
        {
            var rows = (n + cols - 1) / cols;
            var tw = Math.Min(w / cols - 8, (h / rows - 30) * 16 / 9);
            if (tw > best.Tw) best = (tw, cols, rows);
        }
        (_grid.Columns, _grid.Rows) = (best.Cols, best.Rows);
        _tileW = Math.Max((int)best.Tw, 120);
        _tileH = Math.Max((int)(best.Tw * 9 / 16), 68);
    }

    private async Task Loop(Tile t)
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            var interval = Presets.Speeds[_speed.SelectedIndex].Interval;
            var (_, scale, q) = Presets.TileQuality[_quality.SelectedIndex];
            var w = (int)Math.Min(1920, Math.Max(320, _tileW * scale));
            var sw = Stopwatch.StartNew();
            byte[]? data = null;
            try { data = await _room.GetScreenAsync(t.S, w, q, ct); } catch { }
            if (ct.IsCancellationRequested) break;
            var dt = Math.Max(sw.Elapsed.TotalSeconds, 0.001);
            if (data is not null)
            {
                Interlocked.Add(ref _bytes, data.Length);
                var decodeW = _tileW;
                t.Img.Source = await Task.Run(() => Imaging.Decode(data, Math.Min(decodeW, w)));
                t.Placeholder.Text = "";
                t.Fps = Math.Min(t.Fps == 0 ? 1 / dt : 0.7 * t.Fps + 0.3 / dt, 1 / interval);
                t.Title.Text = $"{t.S.Name} · {t.Fps:0.0} к/с";
            }
            else
            {
                t.Fps = 0;
                t.Img.Source = null;
                t.Placeholder.Text = "Экран алынбады…";
                t.Title.Text = $"{t.S.Name} · —";
            }
            try { await Task.Delay(TimeSpan.FromSeconds(data is null ? 2.0 : Math.Max(0, interval - dt)), ct); } catch { break; }
        }
    }

    private async Task Stats()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(_cts.Token))
            {
                var live = _tiles.Where(t => t.Fps > 0).ToList();
                var mb = Interlocked.Exchange(ref _bytes, 0) / 1048576.0;
                _info.Text = $"{live.Count}/{_tiles.Count} көрінеді · орташа {(live.Count > 0 ? live.Average(t => t.Fps) : 0):0.0} к/с · желі ≈ {mb:0.0} МБ/с ({mb * 8:0} Мбит/с)";
            }
        }
        catch (OperationCanceledException) { }
    }
}
