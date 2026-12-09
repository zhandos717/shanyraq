using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

public partial class MainWindow : AppWindow
{
    private readonly Classroom _room;

    public MainWindow(Classroom room)
    {
        _room = room;
        DataContext = room;
        InitializeComponent();
        room.PropertyChanged += (_, _) => UpdateBars();
        room.Students.CollectionChanged += (_, e) =>
        {
            UpdateBars();
            foreach (StudentVm s in e.NewItems ?? Array.Empty<StudentVm>())
                s.PropertyChanged += (_, p) => { if (p.PropertyName == nameof(StudentVm.Unread)) UpdateUnread(); };
        };
        foreach (var s in room.Students)
            s.PropertyChanged += (_, p) => { if (p.PropertyName == nameof(StudentVm.Unread)) UpdateUnread(); };
        UpdateUnread();
        UpdateBars();
        L.Changed += () =>
        {
            UpdateBars();
            if (PageSettings.IsVisible) LoadSettings(); // combo item names
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) _ = SendFiles(files, _room.Targets());
        };
    }

    private void Say(string text)
    {
        StatusText.Text = text;
        Info.Visibility = Visibility.Visible;
    }

    private void UpdateBars()
    {
        SelectionText.Text = _room.SelectedCount > 0 ? L.F("SelectedCount", _room.SelectedCount) : "";
        var on = _room.Config.Enforce;
        EnforceItem.IsChecked = on;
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

    // ---------------------------------------------------------------- navigation
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PagePcs is null) return; // during InitializeComponent
        if (sender == NavWall)
        {
            ShowWall();
            NavPcs.IsChecked = true; // an action, not a page
            return;
        }
        PagePcs.Visibility = sender == NavPcs ? Visibility.Visible : Visibility.Collapsed;
        PageChat.Visibility = sender == NavChat ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = sender == NavSettings ? Visibility.Visible : Visibility.Collapsed;
        if (sender == NavSettings) LoadSettings();
    }

    private void InfoClose_Click(object sender, RoutedEventArgs e) => Info.Visibility = Visibility.Collapsed;

    private void ChatRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: StudentVm s }) _room.OpenChat(s, this);
    }

    private void UpdateUnread()
    {
        var n = _room.Students.Sum(s => s.Unread);
        NavUnread.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        NavUnreadText.Text = n > 9 ? "9+" : n.ToString();
    }

    // ---------------------------------------------------------------- settings page
    private bool _loading;

    private void LoadSettings()
    {
        _loading = true;
        var t = _room.Config.Teacher!;
        CabBox.Text = t.Cab;
        PwBox.Password = t.Pw;
        ThemeBox.ItemsSource = ThemeManager.All;
        ThemeBox.SelectedItem = ThemeManager.Find(ThemeManager.Current);
        LangBox.ItemsSource = L.Languages.Select(l => new { l.Id, l.Name }).ToList();
        LangBox.SelectedIndex = Array.FindIndex(L.Languages, l => l.Id == L.Lang);
        AllowToggle.IsChecked = _room.Config.StudentsMayWrite;
        TrayToggle.IsChecked = _room.Config.CloseToTray;
        AutoToggle.IsChecked = !_room.Demo && Tray.AutoStart;
        AutoToggle.IsEnabled = !_room.Demo; // demo never touches the registry
        _loading = false;
    }

    private void CabSave_Click(object sender, RoutedEventArgs e)
    {
        var (cab, pw) = (CabBox.Text.Trim(), PwBox.Password.Trim());
        if (cab.Length == 0 || pw.Length == 0) { Dialogs.Info(this, L.T("FillRoom")); return; }
        _room.ChangeCabinet(cab, pw);
        Dialogs.Info(this, L.F("SavedRoom", cab));
    }

    private void Theme_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading || ThemeBox.SelectedItem is not ThemeManager.Theme t) return;
        ThemeManager.Apply(t.Id);
        _room.Config.Update(_ => _room.Config.Theme = t.Id);
    }

    private void Lang_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading || LangBox.SelectedIndex < 0) return;
        var id = L.Languages[LangBox.SelectedIndex].Id;
        _room.Config.Update(_ => _room.Config.Lang = id);
        Dispatcher.BeginInvoke(() => L.Set(id)); // after the combo has finished its own selection change
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender == AllowToggle) _room.SetStudentsMayWrite(AllowToggle.IsChecked == true);
        else if (sender == TrayToggle) _room.Config.Update(_ => _room.Config.CloseToTray = TrayToggle.IsChecked == true);
        else if (sender == AutoToggle && !_room.Demo)
            try { Tray.AutoStart = AutoToggle.IsChecked == true; }
            catch (Exception ex) { AutoToggle.IsChecked = !AutoToggle.IsChecked; Dialogs.Info(this, L.F("AutoFail", ex.Message)); }
    }

    /// <summary>Opens the given page (used by --screenshot --view settings|chats).</summary>
    public void ShowPage(string page) => (page switch { "settings" => NavSettings, "chats" => NavChat, _ => NavPcs }).IsChecked = true;
    // ---------------------------------------------------------------- files
    private void SendFiles_Click(object sender, RoutedEventArgs e) => Pick(_room.Targets());

    private void More_Click(object sender, RoutedEventArgs e)
    {
        MoreBtn.ContextMenu!.PlacementTarget = MoreBtn;
        MoreBtn.ContextMenu.IsOpen = true;
    }

    private void Pick(List<StudentVm> targets)
    {
        var dlg = new OpenFileDialog { Title = L.T("PickFiles"), Multiselect = true };
        if (dlg.ShowDialog(this) == true) _ = SendFiles(dlg.FileNames, targets);
    }

    private async Task SendFiles(IEnumerable<string> paths, List<StudentVm> targets)
    {
        var files = paths.Where(System.IO.File.Exists).ToList();
        if (targets.Count == 0 || files.Count == 0) { Say(L.T("NoOnlineOrFile")); return; }
        Say(L.F("Sending", files.Count, targets.Count));
        var ok = await _room.SendFilesAsync(files, targets);
        Say(L.F("SentResult", ok, files.Count * targets.Count - ok));
    }

    // ---------------------------------------------------------------- power
    private async Task Power(string cmd, string askKey)
    {
        var targets = _room.Targets();
        if (targets.Count == 0) { Say(L.T("NoOnline")); return; }
        if (!Dialogs.Confirm(this, L.F(askKey, targets.Count))) return;
        var ok = await _room.ForEachAsync(targets, s => _room.Client.SendCommandAsync(s.Ip, cmd));
        Say(L.F("CmdDone", ok, targets.Count));
    }

    private void Shutdown_Click(object sender, RoutedEventArgs e) => _ = Power("shutdown", "ConfirmShutdown");
    private void Restart_Click(object sender, RoutedEventArgs e) => _ = Power("restart", "ConfirmRestart");
    private void Lock_Click(object sender, RoutedEventArgs e) => _ = Power("lock", "ConfirmLock");

    private void Wake_Click(object sender, RoutedEventArgs e)
    {
        var src = _room.Selected.Any() ? _room.Selected : _room.Students;
        var off = src.Where(s => !s.Online && s.Mac.Length > 0).ToList();
        if (off.Count == 0) { Say(L.T("WakeNone")); return; }
        if (!_room.Demo)
            foreach (var s in off)
                try { Net.Wake(s.Mac); } catch { }
        Say(L.F("WakeSent", off.Count));
    }

    // ---------------------------------------------------------------- screens
    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (Single(L.T("PickOneScreen")) is { } s) Open(new ScreenWindow(_room, s, false, this));
    }

    private void Wall_Click(object sender, RoutedEventArgs e) => ShowWall();

    public void ShowWall()
    {
        var list = _room.Targets();
        if (list.Count == 0) { Say(L.T("NoOnline")); return; }
        Open(new WallWindow(_room, list, this));
    }

    private void Control_Click(object sender, RoutedEventArgs e)
    {
        if (Single(L.T("PickOneControl")) is { } s) OpenControl(s);
    }

    public void OpenControl(StudentVm s)
    {
        foreach (var x in _room.Students) x.Selected = x == s;
        if (!s.Online) { Say(L.T("PcOff")); return; }
        if (s.Ver != Wire.Version)
        {
            Dialogs.Info(this, L.F("OldAgent", s.Name, s.Ver, Wire.Version), L.T("OldAgentTitle"));
            return;
        }
        Open(new ScreenWindow(_room, s, true, this));
    }

    private void Message_Click(object sender, RoutedEventArgs e) => ShowMessage();

    public async void ShowMessage()
    {
        var targets = _room.Targets();
        if (targets.Count == 0) { Say(L.T("NoOnline")); return; }
        var r = Dialogs.Prompt(this, L.T("Message"), L.F("MsgPrompt", targets.Count), (L.T("MsgText"), ""));
        var text = r?[0].Trim() ?? "";
        if (text.Length == 0) return;
        var ok = await _room.ForEachAsync(targets, s => _room.Client.MessageAsync(s.Ip, text));
        Say(L.F("MsgSent", ok, targets.Count));
    }

    // ---------------------------------------------------------------- apps / policy
    private void Procs_Click(object sender, RoutedEventArgs e)
    {
        if (Single(L.T("PickOneApps")) is { } s) Open(new ProcessesWindow(_room, s, this));
    }

    private bool EditBanlist()
    {
        var r = Dialogs.Prompt(this, L.T("BanTitle"), L.T("BanPrompt"),
            (L.T("BanNames"), string.Join(", ", _room.Config.Blocklist)));
        if (r is null) return false;
        var list = r[0].Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        _room.Config.Update(_ => _room.Config.Blocklist = list);
        Say(L.F("BanSaved", list.Count));
        if (_room.Config.Enforce) _room.PushPolicy(_room.Students.Where(s => s.Online).Select(s => s.Ip), true);
        return true;
    }

    private void Banlist_Click(object sender, RoutedEventArgs e) => EditBanlist();

    private void Enforce_Click(object sender, RoutedEventArgs e)
    {
        try { Enforce(); }
        finally { UpdateBars(); } // the menu check mark shows the saved state, also after "No"
    }

    private void Enforce()
    {
        var on = !_room.Config.Enforce;
        if (on && _room.Config.Blocklist.Count == 0 && (!EditBanlist() || _room.Config.Blocklist.Count == 0)) return;
        var src = _room.Selected.Any() ? _room.Selected : _room.Students;
        var ips = src.Where(s => s.Online).Select(s => s.Ip).ToList();
        if (!Dialogs.Confirm(this, L.F(on ? "EnforceAskOn" : "EnforceAskOff", ips.Count))) return;
        _room.Config.Update(_ => _room.Config.Enforce = on);
        _room.PushPolicy(ips, on);
        UpdateBars();
        Say(L.F(on ? "EnforcedOn" : "EnforcedOff", ips.Count));
    }

    private async void CloseBanned_Click(object sender, RoutedEventArgs e)
    {
        if (_room.Config.Blocklist.Count == 0 && (!EditBanlist() || _room.Config.Blocklist.Count == 0)) return;
        var names = _room.Config.Blocklist;
        var targets = _room.Targets();
        if (targets.Count == 0) { Say(L.T("NoOnline")); return; }
        if (!Dialogs.Confirm(this, L.F("CloseBannedAsk", targets.Count, string.Join(", ", names)))) return;
        Say(L.T("Closing"));
        var counts = _room.Demo ? [] : await Task.WhenAll(targets.Select(async s => { try { return await _room.Client.KillAsync(s.Ip, [], names) ?? 0; } catch { return 0; } }));
        Say(L.F("ClosedResult", counts.Sum(), targets.Count));
    }
}
