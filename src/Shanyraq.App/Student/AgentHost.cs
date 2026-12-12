using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Shanyraq.Core;

namespace Shanyraq.Student;

/// <summary>Student-side effects for <see cref="StudentServer"/>: capture, input, processes, policy, UI notices.</summary>
internal sealed class AgentHost(ShanyraqConfig config, ShanyraqConfig.StudentSettings settings, string saveDir, bool quiet, bool echoChat, SynchronizationContext ui) : IStudentHost, IDisposable
{
    private readonly ScreenCapture _screen = new();
    private readonly Dictionary<string, DateTime> _lastBanNotice = [];
    private readonly CancellationTokenSource _stop = new();
    private volatile bool _policyOn = config.Policy.On;
    private volatile List<string> _ban = config.Policy.Ban;
    private DateTime _lastCtl;
    private Banner? _banner;
    private ChatForm? _chat;

    /// <summary>Set right after the server is created (chat replies go through it).</summary>
    public StudentServer? Server { get; set; }

    public string Cabinet => settings.Cab;
    public string Password => settings.Pw;
    public int Pc => settings.Pc;
    public bool PolicyActive => _policyOn && _ban.Count > 0;
    public string SaveDirectory => saveDir;
    /// <summary>Unacknowledged chat lines, next to the config file.</summary>
    public string? OutboxPath => config.Path.Length > 0 ? config.Path + ".chat-outbox.jsonl" : null;

    public string ActiveWindowTitle() => Native.ForegroundTitle();

    public Task<byte[]> CaptureScreenAsync(bool small, int width, int quality) => _screen.CaptureAsync(small, width, quality);

    public void Log(string text) => Debug.WriteLine(text);

    /// <summary>Folder of Shanyraq.exe: "update" writes its temp file there (same volume as the exe).</summary>
    public string? UpdateDirectory => Environment.ProcessPath is { } exe ? Path.GetDirectoryName(exe) : null;

    /// <summary>Verified newer exe received from the teacher; swapped in by <see cref="StudentApp"/> after the loop ends.</summary>
    public string? PendingUpdate { get; private set; }

    public void UpdateReceived(string newExePath, string version)
    {
        Log($"update {version}: restarting");
        PendingUpdate = newExePath;
        ui.Post(_ => Application.Exit(), null);
    }

    /// <summary>Shows the "new teacher wants access" balloon (set once the tray exists; called on the UI thread).</summary>
    public Action<string, string>? PendingNotice { get; set; }

    public void TeacherPending(string fingerprint, string name)
    {
        Log($"teacher pending: {name} {fingerprint}");
        if (quiet) return;
        ui.Post(_ => PendingNotice?.Invoke(fingerprint, name), null);
    }

    // ---------------------------------------------------------------- processes
    public IReadOnlyList<AppInfo> ListApps()
    {
        var me = Environment.ProcessId;
        var list = new List<AppInfo>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == me || AppNames.Protected.Contains(p.ProcessName)) continue;
                    var title = p.MainWindowTitle;
                    if (!string.IsNullOrEmpty(title)) list.Add(new AppInfo(p.Id, p.ProcessName, title));
                }
                catch { }
            }
        }
        return list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public int Kill(IReadOnlyList<int> pids, IReadOnlyList<string> names)
    {
        var n = 0;
        if (pids.Count > 0)
        {
            var allowed = ListApps().Select(a => a.Pid).ToHashSet();
            foreach (var pid in pids.Where(allowed.Contains))
            {
                try { using var p = Process.GetProcessById(pid); p.Kill(true); n++; } catch { }
            }
        }
        foreach (var raw in names)
        {
            var name = AppNames.Normalize(raw);
            if (name.Length > 0 && !AppNames.Protected.Contains(name) && KillByName(name)) n++;
        }
        return n;
    }

    private static bool KillByName(string name)
    {
        var any = false;
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                try { p.Kill(true); any = true; } catch { }
            }
        }
        return any;
    }

    // ---------------------------------------------------------------- policy
    public void SetPolicy(bool on, List<string> ban)
    {
        (_policyOn, _ban) = (on, ban);
        config.Update(_ => config.Policy = (on, ban));
    }

    public void StartEnforcement() => _ = Task.Run(async () =>
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
        {
            if (!PolicyActive) continue;
            foreach (var name in _ban)
            {
                if (!KillByName(name)) continue;
                if (_lastBanNotice.TryGetValue(name, out var t) && DateTime.UtcNow - t < TimeSpan.FromSeconds(60)) continue;
                _lastBanNotice[name] = DateTime.UtcNow;
                Show("Shanyraq", L.F("BlockedClosed", name), Theme.Danger, 12);
            }
        }
    });

    // ---------------------------------------------------------------- UI side effects
    private void Show(string title, string text, System.Drawing.Color color, float size = 16)
    {
        if (quiet) { Log($"[{title}] {text}"); return; }
        ui.Post(_ => new NoticeForm(title, text, color, size).Show(), null);
    }

    public void ShowMessage(string text) => Show(L.T("MsgFromTeacher"), text, Theme.Accent);

    public void FileReceived(string path)
    {
        Show("Shanyraq", L.F("FileFromTeacher", Path.GetFileName(path)), Theme.Accent, 12);
        if (!quiet) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
    }

    public int Input(JsonArray events)
    {
        var n = InputInjector.Run(events);
        if (DateTime.UtcNow - _lastCtl > TimeSpan.FromSeconds(1))
        {
            _lastCtl = DateTime.UtcNow;
            ui.Post(_ => (_banner ??= new Banner()).Ping(), null);
        }
        return n;
    }

    // ---------------------------------------------------------------- chat
    public void ChatReceived(ChatMessage message)
    {
        Log("chat from teacher: " + message.Text);
        if (echoChat && Server is { } srv) _ = srv.SendChatAsync("echo: " + message.Text);
        if (quiet) return;
        ui.Post(_ => OpenChat().Add(message), null);
    }

    /// <summary>The single chat window (created on demand, reopened after it was closed).</summary>
    public ChatForm OpenChat()
    {
        if (_chat is null || _chat.IsDisposed)
        {
            _chat = new ChatForm(settings.Pc, text => Server!.SendChatAsync(text), id => Server!.Delivered(id));
            _chat.Show();
        }
        else if (!_chat.Visible) _chat.Show();
        _chat.Place();
        return _chat;
    }

    public void Power(string cmd)
    {
        if (quiet) { Log("power " + cmd); return; }
        switch (cmd)
        {
            case "shutdown": Run("shutdown", "/s /t 5"); break;
            case "restart": Run("shutdown", "/r /t 5"); break;
            case "lock": Native.LockWorkStation(); break;
        }
        static void Run(string exe, string args) => Process.Start(new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false });
    }

    public void Dispose()
    {
        _stop.Cancel();
        _screen.Dispose();
    }
}
