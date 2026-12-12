using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

/// <summary>Group header in the grid (a section, or the PCs outside every section when Section is null).</summary>
public sealed record HeaderRow(SectionVm? Section, string Title, string CountText, Brush Brush, bool Collapsed);
/// <summary>One row of cards (as many as fit the width).</summary>
public sealed record CardRow(IReadOnlyList<StudentVm> Items);
/// <summary>List view: column captions.</summary>
public sealed record ListHeaderRow;
/// <summary>List view: one PC.</summary>
public sealed record LineRow(StudentVm S);

public partial class MainWindow : AppWindow
{
    private const string DragFormat = "Shanyraq.Pcs";
    private readonly Classroom _room;
    private bool _rebuildQueued;
    private int _perRow;

    public static readonly DependencyProperty CardWidthProperty = DependencyProperty.Register(nameof(CardWidth), typeof(double), typeof(MainWindow), new PropertyMetadata(232.0));
    public static readonly DependencyProperty ThumbHeightProperty = DependencyProperty.Register(nameof(ThumbHeight), typeof(double), typeof(MainWindow), new PropertyMetadata(132.0));
    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(nameof(Compact), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    /// <summary>Card width set by the zoom slider; the thumbnail keeps 16:9.</summary>
    public double CardWidth { get => (double)GetValue(CardWidthProperty); set => SetValue(CardWidthProperty, value); }
    public double ThumbHeight { get => (double)GetValue(ThumbHeightProperty); set => SetValue(ThumbHeightProperty, value); }
    /// <summary>Small cards hide the IP/chat line.</summary>
    public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }

    public bool ListMode => ModeList.IsChecked == true;

    public MainWindow(Classroom room)
    {
        _room = room;
        DataContext = room;
        InitializeComponent();
        room.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Classroom.SelectedCount) or nameof(Classroom.OnlineCount) or nameof(Classroom.Cabinet)) UpdateBars(); };
        room.Students.CollectionChanged += (_, e) =>
        {
            foreach (StudentVm s in e.NewItems ?? Array.Empty<StudentVm>())
                s.PropertyChanged += (_, p) => { if (p.PropertyName == nameof(StudentVm.Unread)) UpdateUnread(); };
            UpdateUnread();
        };
        foreach (var s in room.Students)
            s.PropertyChanged += (_, p) => { if (p.PropertyName == nameof(StudentVm.Unread)) UpdateUnread(); };
        room.ViewChanged += QueueRebuild;
        room.AwaitingApproval += s => Say(L.F("AwaitApproval", s.Name), L.T("AwaitApprovalD"));
        room.Sections.CollectionChanged += (_, _) => QueueRebuild();
        UpdateUnread();
        FillStatusBox();
        ApplyZoom(Zoom.Value);
        L.Changed += () =>
        {
            FillStatusBox();
            QueueRebuild();
            if (PageSettings.IsVisible) LoadSettings(); // combo item names
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) _ = SendFiles(files, _room.Targets());
        };
        Loaded += (_, _) => { Rebuild(); _ = CheckUpdate(); };
    }

    private void FillStatusBox()
    {
        var i = Math.Max(0, StatusBox.SelectedIndex);
        _loading = true;
        StatusBox.ItemsSource = new[] { "FilterAll", "FilterOnline", "FilterOffline", "FilterMonitored" }.Select(L.T).ToList();
        StatusBox.SelectedIndex = i;
        _loading = false;
    }

    // ---------------------------------------------------------------- InfoBar
    private void Say(string text, string? detail = null)
    {
        StatusText.Text = text;
        StatusDetail.Text = detail ?? "";
        StatusDetail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        StatusProgress.Visibility = Visibility.Collapsed;
        Info.Visibility = Visibility.Visible;
    }

    private void SayProgress(string text, int done, int total)
    {
        Say(text);
        StatusProgress.Maximum = Math.Max(1, total);
        StatusProgress.Value = done;
        StatusProgress.Visibility = Visibility.Visible;
    }

    /// <summary>"Жетпеді: ПК-03, ПК-17 … +5" for the PCs a command did not reach.</summary>
    private static string? FailedList(IReadOnlyList<StudentVm> failed) =>
        failed.Count == 0 ? null : L.F("FailedList", string.Join(", ", failed.Take(12).Select(s => s.Name)) + (failed.Count > 12 ? $" … +{failed.Count - 12}" : ""));

    /// <summary>Sends to many PCs with a live "12/240" InfoBar and the list of failures at the end.</summary>
    private async Task<BulkResult<StudentVm>> RunBulk(List<StudentVm> targets, Func<StudentVm, Task<bool>> op)
    {
        var progress = new Progress<(int Done, int Total)>(p => SayProgress(L.F("Progress", p.Done, p.Total), p.Done, p.Total));
        SayProgress(L.F("Progress", 0, targets.Count), 0, targets.Count);
        return await _room.ForEachAsync(targets, op, progress);
    }

    // ---------------------------------------------------------------- updates
    private ReleaseInfo? _release;

    private async Task CheckUpdate()
    {
        _release = await _room.CheckForUpdateAsync();
        if (_release is null) return;
        UpdateText.Text = L.F("UpdateAvailable", _release.Version);
        UpdateBar.Visibility = Visibility.Visible;
    }

    private void UpdateClose_Click(object sender, RoutedEventArgs e) => UpdateBar.Visibility = Visibility.Collapsed;

    /// <summary>Downloads the release next to the exe, verifies it, swaps it in and restarts.</summary>
    private async void UpdateApp_Click(object sender, RoutedEventArgs e)
    {
        if (_release is not { } r || Environment.ProcessPath is not { } exe) return;
        UpdateBtn.IsEnabled = false;
        UpdateText.Text = L.F("UpdateDownloading", r.Version);
        UpdateProgress.Value = 0;
        UpdateProgress.Visibility = Visibility.Visible;
        string? tmp = null;
        try
        {
            var progress = new Progress<(long Done, long Total)>(p => { UpdateProgress.Maximum = Math.Max(1, p.Total); UpdateProgress.Value = p.Done; });
            tmp = await SelfUpdate.DownloadAsync(r, exe, progress);
            ((App)Application.Current).UpdateAndExit(tmp);
        }
        catch (Exception ex)
        {
            if (tmp is not null) try { System.IO.File.Delete(tmp); } catch { }
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateBtn.IsEnabled = true;
            UpdateText.Text = L.F("UpdateAvailable", r.Version);
            Dialogs.Info(this, L.F("UpdateFailed", ex.Message));
        }
    }

    /// <summary>Sends this teacher's exe to the targeted PCs that run an older Shanyraq and understand "update".</summary>
    private async void UpdateStudents_Click(object sender, RoutedEventArgs e)
    {
        var targets = _room.Targets().Where(s => s.IsBehind).ToList();
        if (targets.Count == 0) { Say(L.F("NoStudentsToUpdate", AppVersion.Current)); return; }
        if (!Dialogs.Confirm(this, L.F("ConfirmUpdateStudents", targets.Count, AppVersion.Current))) return;
        var progress = new Progress<(int Done, int Total)>(p => SayProgress(L.F("Progress", p.Done, p.Total), p.Done, p.Total));
        SayProgress(L.F("Progress", 0, targets.Count), 0, targets.Count);
        BulkResult<StudentVm> r;
        try { r = await _room.UpdateStudentsAsync(targets, progress); }
        catch (Exception ex) { Say(L.F("UpdateFailed", ex.Message)); return; }
        Say(L.F("UpdateStudentsDone", r.Ok.Count, targets.Count), FailedList(r.Failed));
    }

    private void UpdateBars()
    {
        SelectionText.Text = _room.SelectedCount > 0 ? L.F("SelectedCount", _room.SelectedCount) : "";
        EnforceItem.IsChecked = _room.Config.Enforce;
        SecAllCount.Text = $"{_room.OnlineCount}/{_room.Students.Count}";
        SecAll.IsChecked = _room.ActiveSection is null;
    }

    // ---------------------------------------------------------------- virtualized grid
    private void QueueRebuild()
    {
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, Rebuild);
    }

    /// <summary>
    /// Flattens the shown PCs into rows (section headers, rows of as many cards as fit, or list lines) for the
    /// virtualizing panel, so only rows on screen exist and only their PCs get thumbnails.
    /// </summary>
    private void Rebuild()
    {
        _rebuildQueued = false;
        var width = Rows.ActualWidth - Rows.Padding.Left - Rows.Padding.Right - 18;
        _perRow = ListMode ? 1 : Math.Max(1, (int)(width / (CardWidth + 12)));
        var shown = _room.Shown();
        var rows = new List<object>();
        if (ListMode && shown.Count > 0) rows.Add(new ListHeaderRow());
        var grouped = _room.ActiveSection is null && _room.Sections.Count > 0;
        var filtered = _room.Search.Length > 0 || _room.StatusFilter != 0;
        void Group(SectionVm? sec, List<StudentVm> members, bool header)
        {
            var collapsed = sec?.Collapsed ?? _outsideCollapsed;
            if (header)
            {
                if (members.Count == 0 && filtered) return;
                rows.Add(new HeaderRow(sec, sec?.Name ?? L.T("NoSection"), sec is null ? $"{members.Count(m => m.Online)}/{members.Count}" : sec.CountText,
                    sec?.Brush ?? (Brush)FindResource("TextFillColorTertiaryBrush"), collapsed));
                if (collapsed) return;
            }
            if (ListMode) rows.AddRange(members.Select(m => new LineRow(m)));
            else for (var i = 0; i < members.Count; i += _perRow) rows.Add(new CardRow(members.GetRange(i, Math.Min(_perRow, members.Count - i))));
        }
        if (grouped)
        {
            foreach (var sec in _room.Sections) Group(sec, shown.Where(s => s.Section == sec).ToList(), true);
            var outside = shown.Where(s => s.Section is null).ToList();
            if (outside.Count > 0) Group(null, outside, true);
        }
        else Group(_room.ActiveSection, shown, false);

        var scroll = Rows.Template.FindName("Scroll", Rows) as ScrollViewer;
        var offset = scroll?.VerticalOffset ?? 0;
        Rows.ItemsSource = rows;
        if (offset > 0) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => scroll?.ScrollToVerticalOffset(offset));

        EmptyText.Visibility = shown.Count == 0 && !grouped ? Visibility.Visible : Visibility.Collapsed;
        EmptyLabel.Text = L.T(_room.Students.Count == 0 ? "NoStudents" : "NoMatches");
        UpdateBars();
    }

    private bool _outsideCollapsed;

    private void Rows_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || ListMode) return;
        var width = Rows.ActualWidth - Rows.Padding.Left - Rows.Padding.Right - 18;
        if (Math.Max(1, (int)(width / (CardWidth + 12))) != _perRow) QueueRebuild();
    }

    private void ApplyZoom(double w)
    {
        CardWidth = Math.Round(w);
        ThumbHeight = Math.Round(w * 0.57);
        Compact = w < 200;
        _room.CardWidth = w;
    }

    private void Zoom_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Rows is null) return; // during InitializeComponent
        ApplyZoom(e.NewValue);
        QueueRebuild();
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (ModeList is null || Rows is null) return; // during InitializeComponent
        Zoom.IsEnabled = !ListMode;
        QueueRebuild();
    }

    // realized rows mark their PCs as on screen (thumbnails are fetched only for those)
    private void Row_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CardRow r } fe && fe.Tag is not true) { fe.Tag = true; foreach (var s in r.Items) s.Shown(); }
    }

    private void Row_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CardRow r } fe && fe.Tag is true) { fe.Tag = false; foreach (var s in r.Items) s.Hidden(); }
    }

    private void Collapse_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HeaderRow h }) return;
        if (h.Section is { } s) s.Collapsed = !s.Collapsed;
        else _outsideCollapsed = !_outsideCollapsed;
        QueueRebuild();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _room.Search = SearchBox.Text;
    }

    private void Status_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _room is null || StatusBox.SelectedIndex < 0) return;
        _room.StatusFilter = StatusBox.SelectedIndex;
    }

    // ---------------------------------------------------------------- cards: select, open, drag to a section
    private Point _downAt;
    private StudentVm? _downOn;
    private bool _dragged;

    private void Card_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: StudentVm s }) return;
        if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) is not null) return; // the chat button
        _dragged = false;
        if (e.ClickCount == 2)
        {
            _downOn = null;
            foreach (var x in _room.Students) x.Selected = x == s;
            if (s.Online) Open(new ScreenWindow(_room, s, false, this));
            e.Handled = true;
            return;
        }
        (_downAt, _downOn) = (e.GetPosition(this), s);
    }

    private void Card_MouseMove(object sender, MouseEventArgs e)
    {
        if (_downOn is null || e.LeftButton != MouseButtonState.Pressed || _dragged) return;
        var d = e.GetPosition(this) - _downAt;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragged = true;
        var pcs = (_downOn.Selected ? _room.Selected : [_downOn]).Select(s => s.Pc).Distinct().ToArray();
        _downOn = null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(DragFormat, pcs), DragDropEffects.Move);
    }

    private void Card_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_downOn is { } s && !_dragged && sender is FrameworkElement { Tag: StudentVm t } && t == s) s.Selected = !s.Selected;
        _downOn = null;
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = d; p is not null; p = p is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(p) : LogicalTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }

    private void Section_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropTo(DragEventArgs e, SectionVm? target)
    {
        if (e.Data.GetData(DragFormat) is not int[] pcs) return;
        _room.Assign(pcs, target);
        Say(target is null ? L.F("SectionRemoved", pcs.Length) : L.F("SectionAssigned", pcs.Length, target.Name));
        e.Handled = true;
    }

    private void Section_Drop(object sender, DragEventArgs e) { if (sender is FrameworkElement { Tag: SectionVm s }) DropTo(e, s); }
    private void SecAll_Drop(object sender, DragEventArgs e) => DropTo(e, null);
    private void Header_Drop(object sender, DragEventArgs e) { if (sender is FrameworkElement { Tag: HeaderRow h }) DropTo(e, h.Section); }

    private void Chat_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: StudentVm s }) _room.OpenChat(s, this);
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) { foreach (var s in _room.Shown()) s.Selected = true; }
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

    // ---------------------------------------------------------------- cabinets
    private void Cabinet_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CabinetVm c }) return;
        _room.SwitchCabinet(c);
        NavPcs.IsChecked = true;
        SearchBox.Text = "";
        UpdateBars();
    }

    private void CabAdd_Click(object sender, RoutedEventArgs e)
    {
        var r = Dialogs.Prompt(this, L.T("CabAdd"), L.T("CabAddText"), (L.T("RoomNoLabel"), ""), ("*" + L.T("RoomPwLabel"), ""));
        if (r is null) return;
        var (cab, pw) = (r[0].Trim(), r[1].Trim());
        if (cab.Length == 0 || pw.Length == 0) { Dialogs.Info(this, L.T("FillRoom")); return; }
        if (_room.OtherTeachers(cab).FirstOrDefault() is { } other && !Dialogs.Confirm(this, L.F("TeacherAlready", cab, other.Host), L.T("TeacherAlreadyTitle"))) return;
        _room.AddCabinet(cab, pw);
        NavPcs.IsChecked = true;
        Say(L.F("CabAdded", cab));
    }

    private void CabRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CabinetVm c }) return;
        if (_room.Cabinets.Count < 2) { Dialogs.Info(this, L.T("CabLast")); return; }
        if (!Dialogs.Confirm(this, L.F("CabRemoveAsk", c.Cab))) return;
        _room.RemoveCabinet(c);
    }

    // ---------------------------------------------------------------- sections
    private void SecAll_Click(object sender, RoutedEventArgs e)
    {
        _room.ActiveSection = null;
        NavPcs.IsChecked = true;
    }

    private void Section_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SectionVm s }) return;
        _room.ActiveSection = s;
        NavPcs.IsChecked = true;
        UpdateBars();
    }

    /// <summary>New section: name and optionally PC numbers ("1–15"); the selected PCs go in if no numbers are given.</summary>
    private SectionVm? NewSection(IReadOnlyList<int>? pcs = null)
    {
        var r = Dialogs.Prompt(this, L.T("SecAdd"), L.T("SecAddText"), (L.T("SecName"), L.F("DemoGroup", _room.Sections.Count + 1)), (L.T("SecPcs"), ""));
        if (r is null || r[0].Trim().Length == 0) return null;
        List<int>? numbers = null;
        if (r[1].Trim().Length > 0 && (numbers = PcRanges.Parse(r[1])) is null) { Dialogs.Info(this, L.T("BadPcs")); return null; }
        var s = _room.AddSection(r[0].Trim());
        var add = numbers ?? pcs ?? _room.Selected.Select(x => x.Pc).ToList();
        if (add.Count > 0) _room.Assign(add, s);
        Say(L.F("SectionAssigned", add.Count, s.Name));
        return s;
    }

    private void SecAdd_Click(object sender, RoutedEventArgs e) => NewSection();

    private void AddRange(SectionVm s)
    {
        var r = Dialogs.Prompt(this, s.Name, L.T("SecRangeText"), (L.T("SecPcs"), PcRanges.Format(s.Pcs)));
        if (r is null) return;
        if (PcRanges.Parse(r[0]) is not { } pcs) { Dialogs.Info(this, L.T("BadPcs")); return; }
        _room.Assign(s.Pcs.Except(pcs).ToList(), null);
        _room.Assign(pcs, s);
        Say(L.F("SectionAssigned", pcs.Count, s.Name));
    }

    private void FillSectionMenu(ContextMenu menu, SectionVm s)
    {
        menu.Items.Clear();
        menu.Items.Add(Item("SecRange", "", () => AddRange(s)));
        menu.Items.Add(Item("SecRename", "", () =>
        {
            var r = Dialogs.Prompt(this, L.T("SecRename"), "", (L.T("SecName"), s.Name));
            if (r is not null && r[0].Trim().Length > 0) _room.RenameSection(s, r[0].Trim());
        }));
        var colors = Item("SecColor", "", () => { });
        foreach (var c in SectionVm.Palette)
        {
            var mi = new MenuItem { Header = new Ellipse { Width = 14, Height = 14, Fill = SectionVm.ToBrush(c) }, IsChecked = s.Color == c };
            mi.Click += (_, _) => { s.Color = c; _room.RenameSection(s, s.Name); };
            colors.Items.Add(mi);
        }
        menu.Items.Add(colors);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("SecDelete", "", () => { if (Dialogs.Confirm(this, L.F("SecDeleteAsk", s.Name))) _room.DeleteSection(s); }));
    }

    private static MenuItem Item(string key, string glyph, Action click)
    {
        var mi = new MenuItem { Header = L.T(key), Icon = new TextBlock { Text = glyph, Style = Dialogs.StyleOf("Glyph") } };
        mi.Click += (_, _) => click();
        return mi;
    }

    private void Section_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SectionVm s, ContextMenu: { } m }) FillSectionMenu(m, s);
    }

    private void Header_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement { Tag: HeaderRow { Section: { } s }, ContextMenu: { } m }) FillSectionMenu(m, s);
        else e.Handled = true;
    }

    /// <summary>"Секцияға" menu: move the selected PCs into a section, a new one, or out of all sections.</summary>
    private void Assign_Click(object sender, RoutedEventArgs e)
    {
        var sel = _room.Selected.Select(s => s.Pc).ToList();
        if (sel.Count == 0) { Say(L.T("PickForSection")); return; }
        var m = AssignBtn.ContextMenu!;
        m.Items.Clear();
        foreach (var sec in _room.Sections)
        {
            var mi = new MenuItem { Header = sec.Name, Icon = new Ellipse { Width = 10, Height = 10, Fill = sec.Brush } };
            mi.Click += (_, _) => { _room.Assign(sel, sec); Say(L.F("SectionAssigned", sel.Count, sec.Name)); };
            m.Items.Add(mi);
        }
        if (_room.Sections.Count > 0) m.Items.Add(new Separator());
        m.Items.Add(Item("SecNew", "", () => NewSection(sel)));
        if (_room.Sections.Count > 0) m.Items.Add(Item("SecOut", "", () => { _room.Assign(sel, null); Say(L.F("SectionRemoved", sel.Count)); }));
        m.PlacementTarget = AssignBtn;
        m.IsOpen = true;
    }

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
        RangesBox.Text = string.Join(Environment.NewLine, _room.Config.ScanRanges);
        FingerprintBox.Text = TeacherTrust.Grouped(_room.Identity.Fingerprint);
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
        if (cab != _room.Cabinet && _room.Cabinets.Any(c => c.Cab == cab)) { Dialogs.Info(this, L.F("CabExists", cab)); return; }
        _room.ChangeCabinet(cab, pw);
        Dialogs.Info(this, L.F("SavedRoom", cab));
    }

    private void RangesSave_Click(object sender, RoutedEventArgs e)
    {
        var entries = IpRanges.Split(RangesBox.Text).ToList();
        if (!IpRanges.IsValid(entries, out var bad)) { Dialogs.Info(this, L.F("BadRange", bad)); return; }
        _room.SetScanRanges(entries);
        Dialogs.Info(this, L.F("RangesSaved", IpRanges.Expand(entries).Count));
    }

    private void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeBox.SelectedItem is not ThemeManager.Theme t) return;
        ThemeManager.Apply(t.Id);
        _room.Config.Update(_ => _room.Config.Theme = t.Id);
    }

    private void Lang_Changed(object sender, SelectionChangedEventArgs e)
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

    /// <summary>Raised when the teacher turns this computer into a student one (App restarts as student).</summary>
    public event Action? RoleSwitchRequested;

    private void RoleSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_room.Demo) { Dialogs.Info(this, L.T("DemoNoRole")); return; }
        if (Dialogs.Confirm(this, L.T("RoleSwitchAsk"))) RoleSwitchRequested?.Invoke();
    }

    /// <summary>Opens the given page (used by --screenshot --view settings|chats).</summary>
    public void ShowPage(string page) => (page switch { "settings" => NavSettings, "chats" => NavChat, _ => NavPcs }).IsChecked = true;

    /// <summary>Screenshot helpers: list mode, a section, scroll position.</summary>
    public void ShowList() => ModeList.IsChecked = true;
    public void ShowSection(int index) { if (index < _room.Sections.Count) _room.ActiveSection = _room.Sections[index]; }
    public void SetZoom(double w) => Zoom.Value = w;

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
        var r = await RunBulk(targets, async s => (await _room.SendFilesAsync(files, [s])).Failed.Count == 0);
        Say(L.F("SentResult", r.Ok.Count * files.Count, r.Failed.Count * files.Count), FailedList(r.Failed));
    }

    // ---------------------------------------------------------------- power
    private async Task Power(string cmd, string askKey)
    {
        var targets = _room.Targets();
        if (targets.Count == 0) { Say(L.T("NoOnline")); return; }
        if (!Dialogs.Confirm(this, L.F(askKey, targets.Count))) return;
        var client = _room.Client;
        var r = await RunBulk(targets, s => client.SendCommandAsync(s.Ip, cmd));
        Say(L.F("CmdDone", r.Ok.Count, targets.Count), FailedList(r.Failed));
    }

    private void Shutdown_Click(object sender, RoutedEventArgs e) => _ = Power("shutdown", "ConfirmShutdown");
    private void Restart_Click(object sender, RoutedEventArgs e) => _ = Power("restart", "ConfirmRestart");
    private void Lock_Click(object sender, RoutedEventArgs e) => _ = Power("lock", "ConfirmLock");

    private void Wake_Click(object sender, RoutedEventArgs e)
    {
        var sel = _room.InScope.Where(s => s.Selected).ToList();
        var off = (sel.Count > 0 ? sel : _room.Shown()).Where(s => !s.Online && s.Mac.Length > 0).ToList();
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
        var client = _room.Client;
        var res = await RunBulk(targets, s => client.MessageAsync(s.Ip, text));
        Say(L.F("MsgSent", res.Ok.Count, targets.Count), FailedList(res.Failed));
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
        var ips = _room.Targets().Select(s => s.Ip).ToList();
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
        var client = _room.Client;
        var killed = 0;
        var r = await RunBulk(targets, async s =>
        {
            var n = await client.KillAsync(s.Ip, [], names);
            Interlocked.Add(ref killed, n ?? 0);
            return n is not null;
        });
        Say(L.F("ClosedResult", killed, targets.Count), FailedList(r.Failed));
    }
}
