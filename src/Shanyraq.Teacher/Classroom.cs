using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shanyraq.Core;

namespace Shanyraq.Teacher;

public sealed class StudentVm(string ip, int pc, string mac) : Observable
{
    public string Ip { get; } = ip;
    private int _pc = pc;
    private string _mac = mac, _app = "", _ver = "";
    private bool _pol, _selected, _online, _canChat;
    private int _unread;
    private ImageSource? _thumb;
    public DateTime Seen = DateTime.MinValue;

    public int Pc { get => _pc; set { if (Set(ref _pc, value)) Raise(nameof(Name)); } }
    public string Name => L.Pc(Pc);
    public string Mac { get => _mac; set => Set(ref _mac, value); }
    public string App { get => _app; set => Set(ref _app, value); }
    public string Ver { get => _ver; set { if (Set(ref _ver, value)) Raise(nameof(IsOld), nameof(OldText)); } }
    public bool Pol { get => _pol; set => Set(ref _pol, value); }
    public bool IsOld => Online && Ver != Wire.Version;
    public string OldText => L.F("OldVersion", Ver);
    public bool Selected { get => _selected; set { if (Set(ref _selected, value)) Raise(nameof(StateText)); } }
    public bool Online { get => _online; private set { if (Set(ref _online, value)) Raise(nameof(StateText), nameof(IsOld)); } }
    public string StateText => L.T(Selected ? "StateSelected" : Online ? "StateOn" : "StateOff");
    public ImageSource? Thumb { get => _thumb; set => Set(ref _thumb, value); }
    /// <summary>The agent advertised "chat" in its last here reply (otherwise chat falls back to one-way "msg").</summary>
    public bool CanChat { get => _canChat; set => Set(ref _canChat, value); }
    public int Unread { get => _unread; set { if (Set(ref _unread, value)) Raise(nameof(HasUnread), nameof(UnreadText)); } }
    public bool HasUnread => Unread > 0;
    public string UnreadText => Unread > 9 ? "9+" : Unread.ToString();

    /// <summary>Re-reads the texts after a language change.</summary>
    public void Relabel() => Raise(nameof(Name), nameof(StateText), nameof(OldText));

    public void Refresh()
    {
        Online = DateTime.UtcNow - Seen < TimeSpan.FromSeconds(15);
        if (!Online) Thumb = null;
    }
}

/// <summary>Teacher state: known students, discovery loop, thumbnails and per-student requests.</summary>
public sealed class Classroom : Observable
{
    private readonly ShanyraqConfig _config;
    private readonly Dictionary<string, StudentVm> _byIp = [];
    private readonly HashSet<string> _wasOn = [];
    private CancellationTokenSource _cts = new();
    private bool _liveThumbs = true;
    private ChatListener? _chat;
    private readonly Dictionary<StudentVm, ChatWindow> _chatWindows = [];

    public ChatHistory History { get; }

    public bool Demo { get; }
    public TeacherClient Client { get; private set; }
    public ObservableCollection<StudentVm> Students { get; } = [];
    public ShanyraqConfig Config => _config;
    public string Cabinet => Client.Cabinet;
    public int OnlineCount => Students.Count(s => s.Online);
    public string RoomTitle => L.F("RoomTitle", Cabinet);
    public string OnlineText => L.F("OnlineCount", OnlineCount, Students.Count);
    public int SelectedCount => Students.Count(s => s.Selected);
    public bool LiveThumbs { get => _liveThumbs; set => Set(ref _liveThumbs, value); }

    public Classroom(ShanyraqConfig config, bool demo)
    {
        _config = config;
        Demo = demo;
        var t = config.Teacher!;
        Client = new TeacherClient(t.Cab, t.Pw) { StudentsMayWrite = config.StudentsMayWrite };
        History = new ChatHistory(demo ? null : ChatHistory.DefaultDirectory);
        foreach (var (ip, d) in config.Known) Add(ip, d.Pc, d.Mac);
        if (demo) DemoData.Fill(this);
        L.Changed += () =>
        {
            Raise(nameof(RoomTitle), nameof(OnlineText));
            foreach (var s in Students) s.Relabel();
        };
    }

    internal StudentVm Add(string ip, int pc, string mac)
    {
        var vm = new StudentVm(ip, pc, mac);
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(StudentVm.Selected)) Raise(nameof(SelectedCount)); };
        _byIp[ip] = vm;
        Place(vm);
        return vm;
    }

    private void Place(StudentVm vm)
    {
        Students.Remove(vm);
        var i = 0;
        while (i < Students.Count && Students[i].Pc <= vm.Pc) i++;
        Students.Insert(i, vm);
    }

    public void ChangeCabinet(string cab, string pw)
    {
        _config.Update(_ => _config.Teacher = new(cab, pw));
        Client = new TeacherClient(cab, pw) { ChatPort = Client.ChatPort, StudentsMayWrite = _config.StudentsMayWrite };
        Raise(nameof(Cabinet), nameof(RoomTitle));
    }

    /// <summary>A student line arrived (after it was stored); the tray shows it while the window is hidden.</summary>
    public event Action<StudentVm, ChatMessage>? ChatArrived;
    private bool _started;

    public void Start()
    {
        if (_started) return;
        _started = true;
        if (Demo) return;
        try
        {
            _chat = new ChatListener(() => (Client.Cabinet, Client.Password));
            _chat.Received += m => Application.Current.Dispatcher.InvokeAsync(() => OnChat(m));
            _chat.Start();
            Client.ChatPort = _chat.Port;
        }
        catch { _chat = null; } // no listener: chat still works teacher → student and via pull
        var ct = _cts.Token;
        _ = Task.Run(() => ScanLoop(ct));
        _ = Task.Run(() => ThumbLoop(ct));
    }

    public void Stop()
    {
        _cts.Cancel();
        _ = _chat?.DisposeAsync().AsTask();
    }

    public void SetStudentsMayWrite(bool on)
    {
        _config.Update(_ => _config.StudentsMayWrite = on);
        Client.StudentsMayWrite = on;
    }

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
        _ = Task.Run(async () =>
        {
            // at-least-once: store, then acknowledge the ids; a lost reply or ack only means a re-pull (deduplicated by id)
            List<ChatMessage>? got = null;
            try { got = await Client.ChatPullAsync(s.Ip); } catch { }
            if (got is not { Count: > 0 }) return;
            await Application.Current.Dispatcher.InvokeAsync(() => { foreach (var m in got) Deliver(s, m with { At = DateTimeOffset.Now }); });
            try { await Client.ChatPullAsync(s.Ip, got.Select(m => m.Id)); } catch { }
        });
    }

    // ---------------------------------------------------------------- discovery
    private async Task ScanLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            List<StudentInfo> found;
            try { found = await Client.ScanAsync(ct: ct); }
            catch (OperationCanceledException) { break; }
            catch { found = []; }
            await Application.Current.Dispatcher.InvokeAsync(() => Apply(found));
            try { await Task.Delay(TimeSpan.FromSeconds(3.5), ct); } catch { break; }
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
                if (vm.Pc != f.Pc) { vm.Pc = f.Pc; Place(vm); }
                if (f.Mac.Length > 0) vm.Mac = f.Mac;
                changed = true;
            }
            (vm.Pol, vm.App, vm.Ver, vm.Seen, vm.CanChat) = (f.Policy, f.App, f.Version, DateTime.UtcNow, f.CanChat);
            if (f.Outbox > 0 && f.CanChat) PullChat(vm);
        }
        foreach (var s in Students) s.Refresh();
        var nowOn = Students.Where(s => s.Online).Select(s => s.Ip).ToHashSet();
        if (_config.Enforce)
        {
            var fresh = nowOn.Except(_wasOn).ToList();
            if (fresh.Count > 0) PushPolicy(fresh, true);
        }
        _wasOn.Clear();
        _wasOn.UnionWith(nowOn);
        if (changed) _config.Update(_ => _config.Known = Students.ToDictionary(s => s.Ip, s => (s.Pc, s.Mac)));
        Raise(nameof(OnlineCount), nameof(OnlineText));
    }

    // ---------------------------------------------------------------- thumbnails
    private async Task ThumbLoop(CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(6);
        while (!ct.IsCancellationRequested)
        {
            var online = LiveThumbs ? Application.Current.Dispatcher.Invoke(() => Students.Where(s => s.Online).ToList()) : [];
            await Task.WhenAll(online.Select(async s =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    var jpg = await Client.GetScreenAsync(s.Ip, small: true, ct: ct);
                    if (jpg is not null) { var img = Imaging.Decode(jpg, 360); Application.Current.Dispatcher.Invoke(() => s.Thumb = img); }
                }
                catch { }
                finally { gate.Release(); }
            }));
            try { await Task.Delay(TimeSpan.FromSeconds(2), ct); } catch { break; }
        }
    }

    // ---------------------------------------------------------------- targets
    public IEnumerable<StudentVm> Selected => Students.Where(s => s.Selected);

    /// <summary>Selected students, or everyone if nothing is selected.</summary>
    public List<StudentVm> Targets(bool onlineOnly = true)
    {
        var src = Selected.Any() ? Selected : Students;
        return src.Where(s => !onlineOnly || s.Online).ToList();
    }

    public StudentVm? Find(string ip) => _byIp.GetValueOrDefault(ip);

    // ---------------------------------------------------------------- operations (demo-aware)
    public Task<byte[]?> GetScreenAsync(StudentVm s, int w, int q, CancellationToken ct = default) =>
        Demo ? Task.FromResult<byte[]?>(DemoData.Screen(s, w)) : Client.GetScreenAsync(s.Ip, false, w, q, ct);

    public Task<List<AppInfo>?> GetAppsAsync(StudentVm s) =>
        Demo ? Task.FromResult<List<AppInfo>?>(DemoData.Apps()) : Client.GetAppsAsync(s.Ip);

    /// <summary>Runs <paramref name="op"/> for each target in parallel; returns the number of successes.</summary>
    public async Task<int> ForEachAsync(IEnumerable<StudentVm> targets, Func<StudentVm, Task<bool>> op)
    {
        if (Demo) return targets.Count();
        var results = await Task.WhenAll(targets.Select(async s => { try { return await op(s); } catch { return false; } }));
        return results.Count(r => r);
    }

    public void PushPolicy(IEnumerable<string> ips, bool on)
    {
        var names = _config.Blocklist;
        if (Demo) return;
        _ = Task.WhenAll(ips.Select(async ip => { try { await Client.PolicyAsync(ip, on, names); } catch { } }));
    }

    public async Task<int> SendFilesAsync(IReadOnlyList<string> files, IReadOnlyList<StudentVm> targets) =>
        Demo ? files.Count * targets.Count : (await Task.WhenAll(targets.Select(async s =>
        {
            var ok = 0;
            foreach (var f in files)
                try { if (await Client.SendFileAsync(s.Ip, f)) ok++; } catch { }
            return ok;
        }))).Sum();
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
