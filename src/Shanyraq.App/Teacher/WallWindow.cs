using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

/// <summary>
/// Live mosaic of the (selected) screens with speed/quality presets, fps and bandwidth. More than
/// <see cref="WallPolicy.PageSize"/> screens are paged; only the current page is fetched, and the default
/// speed/quality drop as the page fills up.
/// </summary>
public sealed class WallWindow : AppWindow
{
    private sealed class Tile
    {
        public required StudentVm S;
        public readonly TextBlock Title = new() { FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 4, 8, 4) };
        public readonly Image Img = new() { Stretch = Stretch.Uniform };
        public readonly TextBlock Placeholder = new() { Text = "…", Style = Dialogs.StyleOf("MutedText"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        public double Fps;
    }

    private readonly Classroom _room;
    private readonly List<Tile> _tiles;
    private readonly UniformGrid _grid = new();
    private readonly ComboBox _speed = new() { Width = 170 }, _quality = new() { Width = 120 };
    private readonly TextBlock _info = new() { Style = Dialogs.StyleOf("Secondary"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    private readonly CancellationTokenSource _cts = new();
    private long _bytes;
    private int _tileW = 300, _tileH = 170;
    private int _page;
    private readonly TextBlock _pageText = new() { Style = Dialogs.StyleOf("Secondary"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
    private readonly List<Border> _borders = [];
    private CancellationTokenSource _pageCts = new();
    private List<Tile> PageTiles => _tiles.Skip(_page * WallPolicy.PageSize).Take(WallPolicy.PageSize).ToList();

    public WallWindow(Classroom room, List<StudentVm> students, MainWindow owner)
    {
        _room = room;
        _tiles = students.Select(s => new Tile { S = s }).ToList();
        Title = L.F("WallTitle", students.Count);
        Owner = owner;
        var wa = SystemParameters.WorkArea;
        (Width, Height, Left, Top) = (wa.Width * 0.92, wa.Height * 0.9, wa.Left + 20, wa.Top + 20);

        foreach (var p in Presets.Speeds) _speed.Items.Add(L.T(p.Key));
        foreach (var p in Presets.TileQuality) _quality.Items.Add(L.T(p.Key));
        var perPage = Math.Min(students.Count, WallPolicy.PageSize);
        _speed.SelectedIndex = WallPolicy.SpeedFor(perPage);
        _quality.SelectedIndex = WallPolicy.QualityFor(perPage);

        var root = new DockPanel();
        Content = root;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 12, 8) };
        bar.Children.Add(new TextBlock { Text = L.T("Speed"), Style = Dialogs.StyleOf("Secondary"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        bar.Children.Add(_speed);
        bar.Children.Add(new TextBlock { Text = L.T("Quality"), Style = Dialogs.StyleOf("Secondary"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 8, 0) });
        bar.Children.Add(_quality);
        bar.Children.Add(_info);
        if (WallPolicy.Pages(_tiles.Count) > 1)
        {
            var pager = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 0, 0) };
            pager.Children.Add(Dialogs.Button("", "\uE76B", () => Page(-1), "Quiet"));
            pager.Children.Add(_pageText);
            pager.Children.Add(Dialogs.Button("", "\uE76C", () => Page(1), "Quiet"));
            bar.Children.Insert(0, pager);
            pager.Margin = new Thickness(0, 0, 16, 0);
        }
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(_grid);

        foreach (var t in _tiles)
        {
            var panel = new DockPanel();
            DockPanel.SetDock(t.Title, Dock.Top);
            panel.Children.Add(t.Title);
            panel.Children.Add(Dialogs.Thumb(t.Placeholder, t.Img));
            var border = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(3), Child = panel, ClipToBounds = true };
            border.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            border.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) owner.OpenControl(t.S); };
            t.Title.Text = t.S.Name;
            _borders.Add(border);
        }
        ShowPage();

        _grid.SizeChanged += (_, _) => Layout();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F11) ToggleFullScreen();
            if (e.Key == Key.Escape && WindowStyle == WindowStyle.None) ToggleFullScreen();
            if (e.Key == Key.PageDown) Page(1);
            if (e.Key == Key.PageUp) Page(-1);
        };
        Loaded += (_, _) =>
        {
            StartPage();
            _ = Stats();
        };
        Closed += (_, _) => { _cts.Cancel(); _pageCts.Cancel(); };
    }

    private void Page(int delta)
    {
        var next = Math.Clamp(_page + delta, 0, WallPolicy.Pages(_tiles.Count) - 1);
        if (next == _page) return;
        _page = next;
        ShowPage();
        StartPage();
    }

    private void ShowPage()
    {
        _grid.Children.Clear();
        foreach (var b in _borders.Skip(_page * WallPolicy.PageSize).Take(WallPolicy.PageSize)) _grid.Children.Add(b);
        _pageText.Text = L.F("WallPage", _page + 1, WallPolicy.Pages(_tiles.Count));
        Layout();
    }

    /// <summary>Only the tiles of the current page are fetched.</summary>
    private void StartPage()
    {
        _pageCts.Cancel();
        _pageCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        foreach (var t in _tiles) t.Fps = 0;
        foreach (var t in PageTiles) _ = Loop(t, _pageCts.Token);
    }

    private void ToggleFullScreen()
    {
        var full = WindowState != WindowState.Maximized || WindowStyle != WindowStyle.None;
        WindowStyle = full ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        WindowState = full ? WindowState.Maximized : WindowState.Normal;
    }

    /// <summary>Column count that maximises the 16:9 tile size.</summary>
    private void Layout()
    {
        double w = _grid.ActualWidth, h = _grid.ActualHeight;
        if (w < 50 || h < 50) return;
        var n = Math.Max(1, _grid.Children.Count);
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

    private async Task Loop(Tile t, CancellationToken ct)
    {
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
                t.Title.Text = L.F("TileFps", t.S.Name, t.Fps);
            }
            else
            {
                t.Fps = 0;
                t.Img.Source = null;
                t.Placeholder.Text = L.T("WallFail");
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
                _info.Text = L.F("WallStats", live.Count, PageTiles.Count, live.Count > 0 ? live.Average(t => t.Fps) : 0, mb, mb * 8);
            }
        }
        catch (OperationCanceledException) { }
    }
}
