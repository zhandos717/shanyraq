using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

public sealed class StudentVm(string ip, int pc, string mac) : Observable, IThumbItem
{
    public string Ip { get; } = ip;
    private int _pc = pc;
    private string _mac = mac, _app = "", _ver = "";
    private bool _pol, _selected, _online, _canChat;
    private int _unread;
    private ImageSource? _thumb;
    private SectionVm? _section;
    public DateTime Seen = DateTime.MinValue;

    public int Pc { get => _pc; set { if (Set(ref _pc, value)) Raise(nameof(Name)); } }
    public string Name => L.Pc(Pc);
    public string Mac { get => _mac; set => Set(ref _mac, value); }
    public string App { get => _app; set => Set(ref _app, value); }
    public string Ver { get => _ver; set { if (Set(ref _ver, value)) Raise(nameof(IsOld), nameof(OldText)); } }
    public bool Pol { get => _pol; set => Set(ref _pol, value); }
    public bool IsOld => Online && Ver != Wire.Version;
    private string _appVer = "";
    private bool _canUpdate;
    /// <summary>Shanyraq build of the agent ("av"; empty for older agents).</summary>
    public string AppVer { get => _appVer; set { if (Set(ref _appVer, value)) Raise(nameof(IsBehind), nameof(BehindText)); } }
    /// <summary>The agent accepts "update" (cap "upd" over the encrypted channel).</summary>
    public bool CanUpdate { get => _canUpdate; set { if (Set(ref _canUpdate, value)) Raise(nameof(IsBehind)); } }
    /// <summary>Online, updatable and older than this teacher: "Update students" will send it the teacher's exe.</summary>
    public bool IsBehind => Online && CanUpdate && AppVersion.IsNewer(AppVersion.Current, AppVer);
    public string BehindText => L.F("StudentBehind", AppVer, AppVersion.Current);
    public string OldText => L.F("OldVersion", Ver);
    public bool Selected { get => _selected; set { if (Set(ref _selected, value)) Raise(nameof(StateText)); } }
    public bool Online { get => _online; private set { if (Set(ref _online, value)) Raise(nameof(StateText), nameof(IsOld), nameof(IsBehind)); } }
    public string StateText => L.T(Selected ? "StateSelected" : Online ? "StateOn" : "StateOff");
    public ImageSource? Thumb { get => _thumb; set => Set(ref _thumb, value); }
    /// <summary>The agent advertised "chat" in its last here reply (otherwise chat falls back to one-way "msg").</summary>
    public bool CanChat { get => _canChat; set => Set(ref _canChat, value); }
    public int Unread { get => _unread; set { if (Set(ref _unread, value)) Raise(nameof(HasUnread), nameof(UnreadText)); } }
    public bool HasUnread => Unread > 0;
    public string UnreadText => Unread > 9 ? "9+" : Unread.ToString();
    public SectionVm? Section { get => _section; set { if (Set(ref _section, value)) Raise(nameof(SectionName)); } }
    public string SectionName => Section?.Name ?? "";

    // thumbnails (IThumbItem): only cards on screen are refreshed
    public bool CanSkipUnchanged { get; set; }
    public string? FrameTag { get; set; }
    public string? FrameKey { get; set; }
    public DateTime FrameAt { get; set; } = DateTime.MinValue;
    private int _views;
    /// <summary>A realized (on-screen or near) row of the virtualized grid shows this PC.</summary>
    public bool OnScreen => Volatile.Read(ref _views) > 0;
    public void Shown() => Interlocked.Increment(ref _views);
    public void Hidden() { if (Interlocked.Decrement(ref _views) < 0) Interlocked.Exchange(ref _views, 0); }

    /// <summary>Re-reads the texts after a language change.</summary>
    public void Relabel() => Raise(nameof(Name), nameof(StateText), nameof(OldText), nameof(BehindText));

    public void Refresh()
    {
        Online = DateTime.UtcNow - Seen < TimeSpan.FromSeconds(15);
        if (!Online && Thumb is not null) { Thumb = null; FrameTag = null; FrameAt = DateTime.MinValue; }
    }

    public bool Matches(string search) =>
        search.Length == 0
        || Name.Contains(search, StringComparison.OrdinalIgnoreCase)
        || Pc.ToString() == search
        || App.Contains(search, StringComparison.OrdinalIgnoreCase)
        || Ip.Contains(search, StringComparison.Ordinal)
        || SectionName.Contains(search, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A teacher-defined group of PCs inside the active cabinet.</summary>
public sealed class SectionVm(string name, string color, IEnumerable<int> pcs) : Observable
{
    public static readonly string[] Palette = ["#0078D4", "#107C10", "#C239B3", "#CA5010", "#038387", "#8764B8", "#986F0B", "#E81123"];

    private string _name = name, _color = color;
    private int _count, _online;
    private bool _collapsed, _active;
    /// <summary>This section is the one the grid and every action are scoped to.</summary>
    public bool IsActive { get => _active; set => Set(ref _active, value); }
    public HashSet<int> Pcs { get; } = [.. pcs];
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Color { get => _color; set { if (Set(ref _color, value)) Raise(nameof(Brush)); } }
    public Brush Brush => ToBrush(Color);
    public int Count { get => _count; set { if (Set(ref _count, value)) Raise(nameof(CountText)); } }
    public int OnlineCount { get => _online; set { if (Set(ref _online, value)) Raise(nameof(CountText)); } }
    public string CountText => $"{OnlineCount}/{Count}";
    public bool Collapsed { get => _collapsed; set => Set(ref _collapsed, value); }

    public SectionConfig ToConfig() => new(Name, Color, [.. Pcs]);

    public static Brush ToBrush(string color)
    {
        try { var b = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(color)); b.Freeze(); return b; }
        catch { return Brushes.Gray; }
    }
}

/// <summary>A saved cabinet in the left pane with its online count (inactive cabinets are counted in the background).</summary>
public sealed class CabinetVm(string cab, string pw) : Observable
{
    private int _online, _total;
    private bool _active;
    public string Cab { get; } = cab;
    public string Pw { get; set; } = pw;
    public string Title => L.F("RoomTitle", Cab);
    public int Online { get => _online; set { if (Set(ref _online, value)) Raise(nameof(CountText)); } }
    public int Total { get => _total; set { if (Set(ref _total, value)) Raise(nameof(CountText)); } }
    public string CountText => $"{Online}/{Total}";
    public bool IsActive { get => _active; set => Set(ref _active, value); }
    public void Relabel() => Raise(nameof(Title));
}

/// <summary>Teacher state: cabinets, sections, known students, discovery loop, thumbnails and per-student requests.</summary>
public sealed class Classroom : Observable
{
    private readonly ShanyraqConfig _config;
    private readonly Dictionary<string, StudentVm> _byIp = [];
    private readonly HashSet<string> _wasOn = [];
    private readonly CancellationTokenSource _cts = new();
    private bool _liveThumbs = true;
    private ChatListener? _chat;
    private TeacherBeacon? _beacon;
    private readonly Dictionary<StudentVm, ChatWindow> _chatWindows = [];
    private List<IPAddress> _rangeTargets = [];
    private SectionVm? _activeSection;
    private string _search = "";
    private int _statusFilter;

    public ChatHistory History { get; }

    public bool Demo { get; }
    public TeacherClient Client { get; private set; }
    public ObservableCollection<StudentVm> Students { get; } = [];
    public ObservableCollection<CabinetVm> Cabinets { get; } = [];
    public ObservableCollection<SectionVm> Sections { get; } = [];
    public ShanyraqConfig Config => _config;
    public string Cabinet => Client.Cabinet;
    public CabinetVm ActiveCabinet => Cabinets.First(c => c.IsActive);
    public int OnlineCount => Students.Count(s => s.Online);
    public string RoomTitle => ActiveSection is { } sec ? L.F("RoomTitle", Cabinet) + " · " + sec.Name : L.F("RoomTitle", Cabinet);
    public string OnlineText => ActiveSection is { } sec ? L.F("OnlineCount", sec.OnlineCount, sec.Count) : L.F("OnlineCount", OnlineCount, Students.Count);
    public int SelectedCount => Students.Count(s => s.Selected);
    public bool LiveThumbs { get => _liveThumbs; set => Set(ref _liveThumbs, value); }
    /// <summary>Width of a card in the grid (zoom); small cards get smaller frames.</summary>
    public double CardWidth { get; set; } = 232;

    /// <summary>Raised when the set or order of shown students changes (filter, sections, discovery).</summary>
    public event Action? ViewChanged;

    public Classroom(ShanyraqConfig config, bool demo, int demoCount = 12)
    {
        _config = config;
        Demo = demo;
        var t = config.Teacher!;
        Identity = demo ? TeacherIdentity.CreateEphemeral(Environment.MachineName) : TeacherIdentity.Current;
        Client = NewClient(t.Cab, t.Pw, 0);
        History = new ChatHistory(demo ? null : ChatHistory.DefaultDirectory);
        var cabs = demo ? DemoData.Cabinets(t.Cab) : config.Cabinets;
        if (!cabs.Any(c => c.Cab == t.Cab)) cabs.Insert(0, new CabinetConfig(t.Cab, t.Pw));
        foreach (var c in cabs) Cabinets.Add(new CabinetVm(c.Cab, c.Pw) { IsActive = c.Cab == t.Cab, Total = c.Known.Count });
        LoadCabinet(cabs.First(c => c.Cab == t.Cab));
        UpdateRanges();
        if (demo) DemoData.Fill(this, demoCount);
        L.Changed += () =>
        {
            Raise(nameof(RoomTitle), nameof(OnlineText));
            foreach (var s in Students) s.Relabel();
            foreach (var c in Cabinets) c.Relabel();
        };
    }

    private void LoadCabinet(CabinetConfig c)
    {
        Sections.Clear();
        foreach (var s in c.Sections) Sections.Add(new SectionVm(s.Name, s.Color, s.Pcs));
        foreach (var (ip, d) in c.Known) Add(ip, d.Pc, d.Mac);
        Recount();
    }

    internal StudentVm Add(string ip, int pc, string mac)
    {
        var vm = new StudentVm(ip, pc, mac);
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(StudentVm.Selected)) Raise(nameof(SelectedCount)); };
        _byIp[ip] = vm;
        Place(vm);
        vm.Section = SectionOf(pc);
        return vm;
    }

    private void Place(StudentVm vm)
    {
        Students.Remove(vm);
        var i = Students.Count;
        while (i > 0 && Students[i - 1].Pc > vm.Pc) i--; // discovery mostly appends in order
        Students.Insert(i, vm);
    }

    private SectionVm? SectionOf(int pc) => Sections.FirstOrDefault(s => s.Pcs.Contains(pc));

    /// <summary>This teacher's long-term key (students pin it); ephemeral in demo mode.</summary>
    public TeacherIdentity Identity { get; }

    /// <summary>A student refused a command until this teacher is allowed in its settings.</summary>
    public event Action<StudentVm>? AwaitingApproval;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _legacyPeers = new();

    private TeacherClient NewClient(string cab, string pw, int chatPort)
    {
        var c = new TeacherClient(cab, pw) { ChatPort = chatPort, StudentsMayWrite = _config.StudentsMayWrite, Identity = Identity, LegacyPeers = _legacyPeers };
        c.AwaitingApproval += ip => Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_byIp.TryGetValue(ip, out var s)) AwaitingApproval?.Invoke(s);
        });
        return c;
    }

    // ---------------------------------------------------------------- cabinets
    private void SaveCabinet()
    {
        if (Demo) return;
        var known = Students.ToDictionary(s => s.Ip, s => (s.Pc, s.Mac));
        _config.SaveCabinet(new CabinetConfig(Cabinet, Client.Password) { Sections = Sections.Select(s => s.ToConfig()).ToList(), Known = known });
        _config.Update(_ => _config.Known = known); // read by earlier versions
    }

    /// <summary>Makes <paramref name="target"/> the active cabinet: its PCs, sections and password.</summary>
    public void SwitchCabinet(CabinetVm target)
    {
        if (target.IsActive) return;
        SaveCabinet();
        foreach (var w in _chatWindows.Values.ToList()) w.Close();
        foreach (var c in Cabinets) c.IsActive = c == target;
        Students.Clear();
        _byIp.Clear();
        _wasOn.Clear();
        _activeSection = null;
        Client = NewClient(target.Cab, target.Pw, Client.ChatPort);
        if (!Demo) _config.Update(_ => _config.Teacher = new(target.Cab, target.Pw));
        var cfg = Demo ? DemoData.Cabinets(target.Cab).First(c => c.Cab == target.Cab)
            : _config.Cabinets.FirstOrDefault(c => c.Cab == target.Cab) ?? new CabinetConfig(target.Cab, target.Pw);
        LoadCabinet(cfg);
        if (Demo) DemoData.FillCabinet(this, target.Cab);
        Recount();
        Raise(nameof(Cabinet), nameof(RoomTitle), nameof(OnlineText), nameof(ActiveSection), nameof(SelectedCount));
        ViewChanged?.Invoke();
    }

    public CabinetVm AddCabinet(string cab, string pw)
    {
        var existing = Cabinets.FirstOrDefault(c => c.Cab == cab);
        if (existing is null)
        {
            existing = new CabinetVm(cab, pw);
            Cabinets.Add(existing);
            if (!Demo) _config.SaveCabinet(new CabinetConfig(cab, pw));
        }
        else existing.Pw = pw;
        SwitchCabinet(existing);
        return existing;
    }

    /// <summary>Changes number/password of the active cabinet (settings page).</summary>
    public void ChangeCabinet(string cab, string pw)
    {
        var old = ActiveCabinet;
        if (old.Cab != cab && !Demo) _config.RemoveCabinet(old.Cab);
        var vm = new CabinetVm(cab, pw) { IsActive = true, Online = old.Online, Total = old.Total };
        Cabinets[Cabinets.IndexOf(old)] = vm;
        Client = NewClient(cab, pw, Client.ChatPort);
        if (!Demo) _config.Update(_ => _config.Teacher = new(cab, pw));
        SaveCabinet();
        Raise(nameof(Cabinet), nameof(RoomTitle));
    }

    public bool RemoveCabinet(CabinetVm c)
    {
        if (Cabinets.Count < 2) return false;
        if (c.IsActive) SwitchCabinet(Cabinets.First(x => x != c));
        Cabinets.Remove(c);
        if (!Demo) _config.RemoveCabinet(c.Cab);
        return true;
    }

    /// <summary>Other teachers on the LAN announcing <paramref name="cab"/> (beacon).</summary>
    public IEnumerable<TeacherSeen> OtherTeachers(string cab) => _beacon?.Others.Where(t => t.Cab == cab) ?? [];

    // ---------------------------------------------------------------- sections and view
    public SectionVm? ActiveSection
    {
        get => _activeSection;
        set
        {
            if (_activeSection == value) return;
            _activeSection = value;
            foreach (var s in Sections) s.IsActive = s == value;
            Raise(nameof(ActiveSection), nameof(RoomTitle), nameof(OnlineText));
            ViewChanged?.Invoke();
        }
    }

    public string Search { get => _search; set { if (Set(ref _search, value.Trim())) ViewChanged?.Invoke(); } }
    /// <summary>0 all, 1 online, 2 offline, 3 monitored.</summary>
    public int StatusFilter { get => _statusFilter; set { if (Set(ref _statusFilter, value)) ViewChanged?.Invoke(); } }

    /// <summary>Students of the active section (or the whole cabinet).</summary>
    public IEnumerable<StudentVm> InScope => ActiveSection is { } sec ? Students.Where(s => s.Section == sec) : Students;

    /// <summary>What the grid shows: scope, search and status filter.</summary>
    public List<StudentVm> Shown() => InScope.Where(s => s.Matches(_search) && _statusFilter switch
    {
        1 => s.Online,
        2 => !s.Online,
        3 => s.Pol,
        _ => true,
    }).ToList();

    public SectionVm AddSection(string name)
    {
        var s = new SectionVm(name, SectionVm.Palette[Sections.Count % SectionVm.Palette.Length], []);
        Sections.Add(s);
        SectionsChanged();
        return s;
    }

    public void RenameSection(SectionVm s, string name) { s.Name = name; SectionsChanged(); }

    public void DeleteSection(SectionVm s)
    {
        if (ActiveSection == s) ActiveSection = null;
        Sections.Remove(s);
        SectionsChanged();
    }

    /// <summary>Moves PCs into <paramref name="target"/> (null = out of every section).</summary>
    public void Assign(IEnumerable<int> pcs, SectionVm? target)
    {
        foreach (var pc in pcs)
        {
            foreach (var s in Sections) s.Pcs.Remove(pc);
            target?.Pcs.Add(pc);
        }
        SectionsChanged();
    }

    private void SectionsChanged()
    {
        foreach (var st in Students) st.Section = SectionOf(st.Pc);
        Recount();
        SaveCabinet();
        Raise(nameof(RoomTitle), nameof(OnlineText));
        ViewChanged?.Invoke();
    }

    private void Recount()
    {
        foreach (var sec in Sections)
        {
            var members = Students.Where(s => s.Section == sec).ToList();
            // PCs assigned by number that were never seen still count, so "1–30" shows 30 right away
            sec.Count = Math.Max(members.Count, sec.Pcs.Count);
            sec.OnlineCount = members.Count(s => s.Online);
        }
        var active = Cabinets.FirstOrDefault(c => c.IsActive);
        if (active is not null) (active.Online, active.Total) = (OnlineCount, Students.Count);
    }

    // ---------------------------------------------------------------- lifecycle
    /// <summary>A student line arrived (after it was stored); the tray shows it while the window is hidden.</summary>
    public event Action<StudentVm, ChatMessage>? ChatArrived;
    private bool _started;

    public void Start()
    {
        if (_started) return;
        _started = true;
        var ct = _cts.Token;
        if (Demo) { _ = ThumbLoop(ct); return; }
        try
        {
            _chat = new ChatListener(() => (Client.Cabinet, Client.Password), identity: Identity);
            _chat.Received += m => Application.Current.Dispatcher.InvokeAsync(() => OnChat(m));
            _chat.Start();
            Client.ChatPort = _chat.Port;
        }
        catch { _chat = null; } // no listener: chat still works teacher → student and via pull
        try
        {
            _beacon = new TeacherBeacon(() => Client.Cabinet);
            _beacon.Start();
        }
        catch { _beacon = null; }
        _ = Task.Run(() => ScanLoop(ct));
        _ = Task.Run(() => CountLoop(ct));
        _ = ThumbLoop(ct);
    }

    public void Stop()
    {
        _cts.Cancel();
        SaveCabinet();
        _ = _chat?.DisposeAsync().AsTask();
        _ = _beacon?.DisposeAsync().AsTask();
    }

    public void SetStudentsMayWrite(bool on)
    {
        _config.Update(_ => _config.StudentsMayWrite = on);
        Client.StudentsMayWrite = on;
    }

    public void SetScanRanges(List<string> ranges)
    {
        _config.Update(_ => _config.ScanRanges = ranges);
        UpdateRanges();
    }

    private void UpdateRanges() => _rangeTargets = IpRanges.Expand(_config.ScanRanges);

    // ---------------------------------------------------------------- chat
    public IReadOnlyList<ChatMessage> ChatLog(StudentVm s) => History.Load(Cabinet, s.Pc);

    /// <summary>Opens (or brings forward) the chat window for one student; clears its unread badge.</summary>
    public ChatWindow OpenChat(StudentVm s, Window owner)
    {
        if (!_chatWindows.TryGetValue(s, out var w))
        {
            w = new ChatWindow(this, s, owner);
            _chatWindows[s] = w;
            w.Closed += (_, _) => _chatWindows.Remove(s);
            w.Show();
        }
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
        s.Unread = 0;
        return w;
    }

    private void OnChat(IncomingChat m)
    {
        var s = Find(m.Ip) ?? Students.FirstOrDefault(x => x.Pc == m.Pc && m.Pc > 0);
        if (s is null) { s = Add(m.Ip, m.Pc, ""); }
        Deliver(s, new ChatMessage(m.Id, DateTimeOffset.Now, false, m.Text));
    }

    /// <summary>Stores a student line and shows it (window open) or counts it as unread.</summary>
    internal void Deliver(StudentVm s, ChatMessage m)
    {
        if (!History.Append(Cabinet, s.Pc, m)) return; // already seen (pushed and pulled)
        if (_chatWindows.TryGetValue(s, out var w))
        {
            w.Append(m);
            if (!w.IsActive) { s.Unread++; w.Flash(); }
        }
        else s.Unread++;
        ChatArrived?.Invoke(s, m);
    }

    /// <summary>Teacher → student. Students without chat get the one-way "msg" popup instead.</summary>
    public async Task<bool> SendChatAsync(StudentVm s, string text)
    {
        var m = new ChatMessage(ChatMessage.NewId(), DateTimeOffset.Now, true, ChatWire.Clip(text));
        bool ok;
        if (Demo) ok = true;
        else
        {
            try { ok = s.CanChat ? await Client.ChatAsync(s.Ip, m.Id, m.Text) : await Client.MessageAsync(s.Ip, m.Text); }
            catch { ok = false; }
        }
        if (ok) History.Append(Cabinet, s.Pc, m);
        return ok;
    }

    private void PullChat(StudentVm s)
    {
        if (Demo) return;
        var client = Client;
        _ = Task.Run(async () =>
        {
            // at-least-once: store, then acknowledge the ids; a lost reply or ack only means a re-pull (deduplicated by id)
            List<ChatMessage>? got = null;
            try { got = await client.ChatPullAsync(s.Ip); } catch { }
            if (got is not { Count: > 0 }) return;
            await Application.Current.Dispatcher.InvokeAsync(() => { foreach (var m in got) Deliver(s, m with { At = DateTimeOffset.Now }); });
            try { await client.ChatPullAsync(s.Ip, got.Select(m => m.Id)); } catch { }
        });
    }

    // ---------------------------------------------------------------- discovery
    /// <summary>Broadcast plus unicast to every known PC and every address of the configured ranges.</summary>
    private async Task ScanLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var (client, targets) = Application.Current.Dispatcher.Invoke(() =>
                (Client, _byIp.Keys.Select(IPAddress.Parse).Concat(_rangeTargets).Distinct().ToList()));
            List<StudentInfo> found;
            try { found = await client.ScanAsync(targets, broadcast: true, ct: ct); }
            catch (OperationCanceledException) { break; }
            catch { found = []; }
            await Application.Current.Dispatcher.InvokeAsync(() => { if (client == Client) Apply(found); });
            try { await Task.Delay(TimeSpan.FromSeconds(3.5), ct); } catch { break; }
        }
    }

    /// <summary>Online counts of the other saved cabinets (each needs its own signed discover).</summary>
    private async Task CountLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(10), ct); } catch { break; }
            var others = Application.Current.Dispatcher.Invoke(() => Cabinets.Where(c => !c.IsActive).ToList());
            if (others.Count == 0) continue;
            var saved = _config.Cabinets.ToDictionary(c => c.Cab);
            await Task.WhenAll(others.Select(async c =>
            {
                var known = saved.TryGetValue(c.Cab, out var cfg) ? cfg.Known : [];
                var targets = known.Keys.Select(IPAddress.Parse).Concat(_rangeTargets).Distinct().ToList();
                try
                {
                    var found = await new TeacherClient(c.Cab, c.Pw).ScanAsync(targets, broadcast: true, ct: ct);
                    await Application.Current.Dispatcher.InvokeAsync(() => (c.Online, c.Total) = (found.Count, Math.Max(known.Count, found.Count)));
                }
                catch { }
            }));
        }
    }

    private void Apply(List<StudentInfo> found)
    {
        var changed = false;
        foreach (var f in found)
        {
            if (!_byIp.TryGetValue(f.Ip, out var vm)) { vm = Add(f.Ip, f.Pc, f.Mac); changed = true; }
            if (vm.Pc != f.Pc || (f.Mac.Length > 0 && vm.Mac != f.Mac))
            {
                if (vm.Pc != f.Pc) { vm.Pc = f.Pc; Place(vm); vm.Section = SectionOf(f.Pc); }
                if (f.Mac.Length > 0) vm.Mac = f.Mac;
                changed = true;
            }
            (vm.Pol, vm.App, vm.Ver, vm.Seen, vm.CanChat, vm.CanSkipUnchanged) = (f.Policy, f.App, f.Version, DateTime.UtcNow, f.CanChat, f.CanSkipUnchanged);
            (vm.AppVer, vm.CanUpdate) = (f.AppVersion, f.CanUpdate);
            if (f.Outbox > 0 && f.CanChat) PullChat(vm);
        }
        foreach (var s in Students) s.Refresh();
        var nowOn = Students.Where(s => s.Online).Select(s => s.Ip).ToHashSet();
        if (_config.Enforce)
        {
            var fresh = nowOn.Except(_wasOn).ToList();
            if (fresh.Count > 0) PushPolicy(fresh, true);
        }
        var statusChanged = !nowOn.SetEquals(_wasOn);
        _wasOn.Clear();
        _wasOn.UnionWith(nowOn);
        Recount();
        if (changed) SaveCabinet();
        Raise(nameof(OnlineCount), nameof(OnlineText));
        if (changed || (statusChanged && _statusFilter is 1 or 2)) ViewChanged?.Invoke();
    }

    // ---------------------------------------------------------------- thumbnails
    /// <summary>Refreshes only cards on screen; parallelism and interval follow <see cref="ThumbPolicy"/>.</summary>
    private async Task ThumbLoop(CancellationToken ct)
    {
        var ui = Application.Current.Dispatcher;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (LiveThumbs)
                {
                    var (visible, online, width, client) = (Students.Where(s => s.Online && s.OnScreen).ToList(), OnlineCount, CardWidth, Client);
                    if (Demo) DemoThumbs(visible, width);
                    else if (visible.Count > 0)
                        await ThumbScheduler.RunRoundAsync(client, visible, online, width, (item, jpg, decode) =>
                        {
                            var img = Imaging.Decode(jpg, decode);
                            ui.BeginInvoke(() => { if (client == Client) ((StudentVm)item).Thumb = img; });
                        }, ct);
                }
                await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private static void DemoThumbs(List<StudentVm> visible, double width)
    {
        var decode = ThumbPolicy.Frame(width).Decode;
        foreach (var s in visible.Where(s => s.Thumb is null || s.FrameKey != decode.ToString()).Take(24))
        {
            s.Thumb = Imaging.Decode(DemoData.Screen(s, decode)!);
            s.FrameKey = decode.ToString();
        }
    }

    // ---------------------------------------------------------------- targets
    public IEnumerable<StudentVm> Selected => Students.Where(s => s.Selected);

    /// <summary>Selected students of the active section, or everyone shown if nothing there is selected.</summary>
    public List<StudentVm> Targets(bool onlineOnly = true)
    {
        var sel = InScope.Where(s => s.Selected).ToList();
        var src = sel.Count > 0 ? sel : Shown();
        return src.Where(s => !onlineOnly || s.Online).ToList();
    }

    public StudentVm? Find(string ip) => _byIp.GetValueOrDefault(ip);

    // ---------------------------------------------------------------- operations (demo-aware)
    public Task<byte[]?> GetScreenAsync(StudentVm s, int w, int q, CancellationToken ct = default) =>
        Demo ? Task.FromResult<byte[]?>(DemoData.Screen(s, w)) : Client.GetScreenAsync(s.Ip, false, w, q, ct);

    public Task<List<AppInfo>?> GetAppsAsync(StudentVm s) =>
        Demo ? Task.FromResult<List<AppInfo>?>(DemoData.Apps()) : Client.GetAppsAsync(s.Ip);

    /// <summary>Runs <paramref name="op"/> for each target, <see cref="Bulk.Concurrency"/> at a time, reporting progress.</summary>
    public async Task<BulkResult<StudentVm>> ForEachAsync(IReadOnlyList<StudentVm> targets, Func<StudentVm, Task<bool>> op, IProgress<(int Done, int Total)>? progress = null)
    {
        if (Demo)
        {
            for (var i = 1; i < targets.Count; i += Math.Max(1, targets.Count / 8)) { progress?.Report((i, targets.Count)); await Task.Delay(40); }
            progress?.Report((targets.Count, targets.Count));
            return new BulkResult<StudentVm>(targets.Count, targets, []);
        }
        return await Bulk.RunAsync(targets, (s, _) => op(s), progress);
    }

    public void PushPolicy(IEnumerable<string> ips, bool on)
    {
        var names = _config.Blocklist;
        if (Demo) return;
        var client = Client;
        _ = Bulk.RunAsync(ips.ToList(), (ip, ct) => client.PolicyAsync(ip, on, names, ct));
    }

    // ---------------------------------------------------------------- updates
    /// <summary>PCs sent the exe at the same time (each transfer is ~70 MB).</summary>
    public const int UpdateConcurrency = 8;

    /// <summary>
    /// Asks GitHub for the latest release at most once per 24 h (time kept in the config); null when there is none newer,
    /// in demo mode, or on any failure (offline schools).
    /// </summary>
    public async Task<ReleaseInfo?> CheckForUpdateAsync()
    {
        if (Demo) return null;
        var last = _config.UpdateChecked;
        if (last is { } t && DateTimeOffset.UtcNow - t < TimeSpan.FromHours(24) && DateTimeOffset.UtcNow >= t) return null;
        var r = await SelfUpdate.CheckLatestAsync();
        if (r is null) return null; // failed: try again on the next start
        _config.Update(_ => _config.UpdateChecked = DateTimeOffset.UtcNow);
        return AppVersion.IsNewer(r.Version, AppVersion.Current) ? r : null;
    }

    /// <summary>Sends this teacher's own exe to every target ("update"), <see cref="UpdateConcurrency"/> at a time.</summary>
    public async Task<BulkResult<StudentVm>> UpdateStudentsAsync(IReadOnlyList<StudentVm> targets, IProgress<(int Done, int Total)>? progress = null)
    {
        if (Demo) return await ForEachAsync(targets, _ => Task.FromResult(true), progress);
        var exe = Environment.ProcessPath!;
        var sha = await SelfUpdate.Sha256Async(exe);
        var client = Client;
        return await Bulk.RunAsync(targets, (s, ct) => client.UpdateAsync(s.Ip, exe, AppVersion.Current, sha, null, ct), progress, UpdateConcurrency);
    }

    public Task<BulkResult<StudentVm>> SendFilesAsync(IReadOnlyList<string> files, IReadOnlyList<StudentVm> targets, IProgress<(int Done, int Total)>? progress = null) =>
        ForEachAsync(targets, async s =>
        {
            var ok = true;
            foreach (var f in files)
                try { ok &= await Client.SendFileAsync(s.Ip, f); } catch { ok = false; }
            return ok;
        }, progress);
}

public static class Imaging
{
    /// <summary>Decodes a JPEG off the UI thread into a frozen bitmap (optionally downscaled while decoding).</summary>
    public static BitmapSource Decode(byte[] jpeg, int decodeWidth = 0)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = new MemoryStream(jpeg, writable: false);
        if (decodeWidth > 0) bi.DecodePixelWidth = decodeWidth;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }
}
