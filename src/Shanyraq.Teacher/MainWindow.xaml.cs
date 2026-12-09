using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

public partial class MainWindow : ChromeWindow
{
    private readonly Classroom _room;

    public MainWindow(Classroom room)
    {
        _room = room;
        DataContext = room;
        InitializeComponent();
        room.PropertyChanged += (_, _) => UpdateBars();
        room.Students.CollectionChanged += (_, _) => UpdateBars();
        UpdateBars();
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) _ = SendFiles(files, _room.Targets());
        };
    }

    private void Say(string text) => StatusText.Text = text;

    private void UpdateBars()
    {
        SelectionText.Text = _room.SelectedCount > 0 ? $"{_room.SelectedCount} белгіленді" : "";
        var on = _room.Config.Enforce;
        EnforceBtn.Content = on ? "Тұрақты бақылау: қосулы" : "Тұрақты бақылау: өшірулі";
        EnforceBtn.SetResourceReference(ForegroundProperty, on ? "Accent" : "Text");
        EmptyText.Visibility = _room.Students.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Card_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: StudentVm s }) return;
        if (e.ClickCount == 2)
        {
            foreach (var x in _room.Students) x.Selected = x == s;
            if (s.Online) Open(new ScreenWindow(_room, s, false, this));
            return;
        }
        s.Selected = !s.Selected;
    }

    private void Chat_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: StudentVm s }) _room.OpenChat(s, this);
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) { foreach (var s in _room.Students) s.Selected = true; }
    private void ClearSel_Click(object sender, RoutedEventArgs e) { foreach (var s in _room.Students) s.Selected = false; }

    /// <summary>Exactly one selected student, or a hint in the status bar.</summary>
    private StudentVm? Single(string hint)
    {
        var sel = _room.Selected.ToList();
        if (sel.Count == 1) return sel[0];
        Say(hint);
        return null;
    }

    private static void Open(Window w) => w.Show();

    // ---------------------------------------------------------------- settings
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var t = _room.Config.Teacher!;
        var before = ThemeManager.Current;
        var picker = new ThemePicker(before);
        var allow = new System.Windows.Controls.CheckBox
        {
            Content = "Оқушыларға жазуға рұқсат", IsChecked = _room.Config.StudentsMayWrite, Margin = new Thickness(0, 8, 0, 6),
            ToolTip = "Өшірулі болса, оқушы тек мұғалім жазғанда ғана жауап бере алады",
        };
        var tray = new System.Windows.Controls.CheckBox
        {
            Content = "Жапқанда трейге жасыру", IsChecked = _room.Config.CloseToTray, Margin = new Thickness(0, 0, 0, 6),
            ToolTip = "Терезені жапқанда бағдарлама сағат жанындағы белгіде жұмысын жалғастырады",
        };
        var autoWas = !_room.Demo && Tray.AutoStart;
        var auto = new System.Windows.Controls.CheckBox
        {
            Content = "Windows-пен бірге іске қосу", IsChecked = autoWas, IsEnabled = !_room.Demo, Margin = new Thickness(0, 0, 0, 6),
            ToolTip = "Компьютер қосылғанда бағдарлама трейде жасырын іске қосылады",
        };
        var extra = new System.Windows.Controls.StackPanel { Children = { picker, allow, tray, auto } };
        var r = Dialogs.Prompt(this, "Баптаулар", "Кабинет нөмірі мен паролі оқушы компьютерлеріндегімен бірдей болуы керек.", extra,
            ("Кабинет нөмірі:", t.Cab), ("*Кабинет паролі:", t.Pw));
        if (r is null || r[0].Trim().Length == 0 || r[1].Trim().Length == 0)
        {
            ThemeManager.Apply(before); // the picker previews live; cancel restores
            return;
        }
        _room.Config.Update(_ => _room.Config.Theme = ThemeManager.Current);
        _room.SetStudentsMayWrite(allow.IsChecked == true);
        _room.Config.Update(_ => _room.Config.CloseToTray = tray.IsChecked == true);
        if (!_room.Demo && auto.IsChecked == true != autoWas)
            try { Tray.AutoStart = auto.IsChecked == true; } catch (Exception ex) { Say("Автоқосу сақталмады: " + ex.Message); return; }
        _room.ChangeCabinet(r[0].Trim(), r[1].Trim());
        Say($"Сақталды: кабинет {r[0].Trim()}, тақырып «{ThemeManager.Find(ThemeManager.Current).Name}».");
    }

    // ---------------------------------------------------------------- files
    private void SendFiles_Click(object sender, RoutedEventArgs e) => Pick(_room.Targets());

    private void More_Click(object sender, RoutedEventArgs e)
    {
        MoreBtn.ContextMenu!.PlacementTarget = MoreBtn;
        MoreBtn.ContextMenu.IsOpen = true;
    }

    private void Pick(List<StudentVm> targets)
    {
        var dlg = new OpenFileDialog { Title = "Жіберілетін файлдар", Multiselect = true };
        if (dlg.ShowDialog(this) == true) _ = SendFiles(dlg.FileNames, targets);
    }

    private async Task SendFiles(IEnumerable<string> paths, List<StudentVm> targets)
    {
        var files = paths.Where(System.IO.File.Exists).ToList();
        if (targets.Count == 0 || files.Count == 0) { Say("Қосулы компьютер немесе файл жоқ."); return; }
        Say($"Жіберілуде: {files.Count} файл → {targets.Count} компьютер…");
        var ok = await _room.SendFilesAsync(files, targets);
        Say($"Дайын: {ok} сәтті, {files.Count * targets.Count - ok} қате");
    }

    // ---------------------------------------------------------------- power
    private async Task Power(string cmd, string word)
    {
        var targets = _room.Targets();
        if (targets.Count == 0) { Say("Қосулы компьютер жоқ."); return; }
        if (!Dialogs.Confirm(this, $"{targets.Count} компьютер {word}?")) return;
        var ok = await _room.ForEachAsync(targets, s => _room.Client.SendCommandAsync(s.Ip, cmd));
        Say($"Команда орындалды: {ok}/{targets.Count}");
    }

    private void Shutdown_Click(object sender, RoutedEventArgs e) => _ = Power("shutdown", "өшірілсін");
    private void Restart_Click(object sender, RoutedEventArgs e) => _ = Power("restart", "қайта қосылсын");
    private void Lock_Click(object sender, RoutedEventArgs e) => _ = Power("lock", "құлыпталсын");

    private void Wake_Click(object sender, RoutedEventArgs e)
    {
        var src = _room.Selected.Any() ? _room.Selected : _room.Students;
        var off = src.Where(s => !s.Online && s.Mac.Length > 0).ToList();
        if (off.Count == 0) { Say("Қосатын өшірулі компьютер жоқ (MAC бір рет қосулы кезде үйренілуі керек)."); return; }
        if (!_room.Demo)
            foreach (var s in off)
                try { Net.Wake(s.Mac); } catch { }
        Say($"Қосу сигналы жіберілді: {off.Count} компьютер (BIOS-та Wake-on-LAN қосулы болуы керек).");
    }

    // ---------------------------------------------------------------- screens
    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (Single("Экранды көру үшін бір компьютерді белгілеңіз.") is { } s) Open(new ScreenWindow(_room, s, false, this));
    }

    private void Wall_Click(object sender, RoutedEventArgs e) => ShowWall();

    public void ShowWall()
    {
        var list = _room.Targets();
        if (list.Count == 0) { Say("Қосулы компьютер жоқ."); return; }
        Open(new WallWindow(_room, list, this));
    }

    private void Control_Click(object sender, RoutedEventArgs e)
    {
        if (Single("Басқару үшін бір компьютерді белгілеңіз.") is { } s) OpenControl(s);
    }

    public void OpenControl(StudentVm s)
    {
        foreach (var x in _room.Students) x.Selected = x == s;
        if (!s.Online) { Say("Компьютер өшірулі."); return; }
        if (s.Ver != Wire.Version)
        {
            Dialogs.Info(this, $"{s.Name} компьютеріндегі бағдарлама ескі (нұсқасы: {s.Ver}, керегі: {Wire.Version}).\n\n" +
                               "Осы компьютерде оқушы агентін қайта орнатыңыз.", "Ескі нұсқа");
            return;
        }
        Open(new ScreenWindow(_room, s, true, this));
    }

    private void Message_Click(object sender, RoutedEventArgs e) => ShowMessage();

    public async void ShowMessage()
    {
        var targets = _room.Targets();
        if (targets.Count == 0) { Say("Қосулы компьютер жоқ."); return; }
        var r = Dialogs.Prompt(this, "Хабарлама", $"Оқушыларға хабарлама ({targets.Count} компьютер):", ("Мәтін:", ""));
        var text = r?[0].Trim() ?? "";
        if (text.Length == 0) return;
        var ok = await _room.ForEachAsync(targets, s => _room.Client.MessageAsync(s.Ip, text));
        Say($"Хабарлама жіберілді: {ok}/{targets.Count}");
    }

    // ---------------------------------------------------------------- apps / policy
    private void Procs_Click(object sender, RoutedEventArgs e)
    {
        if (Single("Бағдарламалар тізімі үшін бір компьютерді белгілеңіз.") is { } s) Open(new ProcessesWindow(_room, s, this));
    }

    private bool EditBanlist()
    {
        var r = Dialogs.Prompt(this, "Тыйым тізімі", "Жабылатын бағдарлама атаулары (үтір арқылы).\nМысалы: steam, discord, cs2, telegram",
            ("Атаулар:", string.Join(", ", _room.Config.Blocklist)));
        if (r is null) return false;
        var list = r[0].Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        _room.Config.Update(_ => _room.Config.Blocklist = list);
        Say($"Тыйым тізімі сақталды: {list.Count} бағдарлама.");
        if (_room.Config.Enforce) _room.PushPolicy(_room.Students.Where(s => s.Online).Select(s => s.Ip), true);
        return true;
    }

    private void Banlist_Click(object sender, RoutedEventArgs e) => EditBanlist();

    private void Enforce_Click(object sender, RoutedEventArgs e)
    {
        var on = !_room.Config.Enforce;
        if (on && _room.Config.Blocklist.Count == 0 && (!EditBanlist() || _room.Config.Blocklist.Count == 0)) return;
        var src = _room.Selected.Any() ? _room.Selected : _room.Students;
        var ips = src.Where(s => s.Online).Select(s => s.Ip).ToList();
        var word = on ? "қосылсын" : "өшірілсін";
        if (!Dialogs.Confirm(this, $"{ips.Count} компьютерде тұрақты бақылау {word}?\nТыйым салынған бағдарламалар әр 5 секунд сайын автоматты жабылады.")) return;
        _room.Config.Update(_ => _room.Config.Enforce = on);
        _room.PushPolicy(ips, on);
        UpdateBars();
        Say((on ? "Бақылау қосылды: " : "Бақылау өшірілді: ") + $"{ips.Count} компьютер.");
    }

    private async void CloseBanned_Click(object sender, RoutedEventArgs e)
    {
        if (_room.Config.Blocklist.Count == 0 && (!EditBanlist() || _room.Config.Blocklist.Count == 0)) return;
        var names = _room.Config.Blocklist;
        var targets = _room.Targets();
        if (targets.Count == 0) { Say("Қосулы компьютер жоқ."); return; }
        if (!Dialogs.Confirm(this, $"{targets.Count} компьютерде мына бағдарламалар жабылсын?\n" + string.Join(", ", names))) return;
        Say("Жабылуда…");
        var counts = _room.Demo ? [] : await Task.WhenAll(targets.Select(async s => { try { return await _room.Client.KillAsync(s.Ip, [], names) ?? 0; } catch { return 0; } }));
        Say($"Дайын: {counts.Sum()} бағдарлама жабылды ({targets.Count} компьютерде).");
    }
}
