using System.Windows;
using System.Windows.Controls;
using Synyp.Core;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using DataGrid = System.Windows.Controls.DataGrid;

namespace Synyp.Teacher;

/// <summary>Open applications on one student: refresh, close selected, add to the ban list.</summary>
public sealed class ProcessesWindow : FluentWindow
{
    private readonly Classroom _room;
    private readonly StudentVm _s;
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Extended,
        HeadersVisibility = DataGridHeadersVisibility.Column, Margin = new Thickness(16, 0, 16, 8),
        Background = System.Windows.Media.Brushes.Transparent, RowBackground = System.Windows.Media.Brushes.Transparent, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
    };
    private readonly TextBlock _info = new() { Text = "Жүктелуде…", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Foreground = Dialogs.Res("Muted") };

    public ProcessesWindow(Classroom room, StudentVm s, Window owner)
    {
        (_room, _s) = (room, s);
        Title = $"{s.Name} — ашық бағдарламалар";
        (Width, Height) = (820, 520);
        WindowBackdropType = WindowBackdropType.None;
        ExtendsContentIntoTitleBar = true;
        Background = Dialogs.Res("Bg");
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _grid.Columns.Add(new DataGridTextColumn { Header = "Бағдарлама", Binding = new System.Windows.Data.Binding(nameof(AppInfo.Name)), Width = 170 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Терезе атауы", Binding = new System.Windows.Data.Binding(nameof(AppInfo.Title)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "PID", Binding = new System.Windows.Data.Binding(nameof(AppInfo.Pid)), Width = 80 });

        var root = Dialogs.Frame(this);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, 16, 14) };
        row.Children.Add(Btn("Жаңарту", SymbolRegular.ArrowClockwise24, ControlAppearance.Secondary, () => _ = Load()));
        row.Children.Add(Btn("Белгіленгенді жабу", SymbolRegular.Dismiss24, ControlAppearance.Danger, () => _ = CloseSelected()));
        row.Children.Add(Btn("Тыйым тізіміне қосу", SymbolRegular.Prohibited24, ControlAppearance.Secondary, Ban));
        row.Children.Add(_info);
        DockPanel.SetDock(row, Dock.Bottom);
        root.Children.Add(row);
        root.Children.Add(_grid);
        Loaded += (_, _) => _ = Load();
    }

    private static Button Btn(string text, SymbolRegular icon, ControlAppearance a, Action click)
    {
        var b = new Button { Content = text, Icon = new SymbolIcon(icon), Appearance = a, Margin = new Thickness(0, 0, 8, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    private List<AppInfo> Picked => _grid.SelectedItems.OfType<AppInfo>().ToList();

    private async Task Load()
    {
        List<AppInfo>? apps = null;
        try { apps = await _room.GetAppsAsync(_s); } catch { }
        _grid.ItemsSource = apps;
        _info.Text = apps is null ? "Тізім алынбады (компьютер өшірулі?)" : $"Ашық бағдарлама: {apps.Count}";
    }

    private async Task CloseSelected()
    {
        var pids = Picked.Select(a => a.Pid).ToList();
        if (pids.Count == 0 || !Dialogs.Confirm(this, $"{pids.Count} бағдарлама жабылсын? Сақталмаған жұмыс жоғалады.")) return;
        int? n = null;
        try { n = _room.Demo ? pids.Count : await _room.Client.KillAsync(_s.Ip, pids, []); } catch { }
        _info.Text = $"Жабылды: {n ?? 0}";
        await Task.Delay(1500);
        await Load();
    }

    private void Ban()
    {
        var names = Picked.Select(a => a.Name).Distinct().ToList();
        if (names.Count == 0) return;
        var bl = _room.Config.Blocklist;
        bl.AddRange(names.Where(n => !bl.Contains(n, StringComparer.OrdinalIgnoreCase)));
        _room.Config.Update(_ => _room.Config.Blocklist = bl);
        _info.Text = "Тыйым тізіміне қосылды: " + string.Join(", ", names.Order());
    }
}
