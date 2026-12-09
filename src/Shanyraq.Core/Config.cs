using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shanyraq.Core;

/// <summary>
/// The shared JSON config file (default %USERPROFILE%\.shanyraq.json), same keys as earlier versions.
/// If it does not exist yet, the previous %USERPROFILE%\.synyp_zhelisi.json is read once as a migration source.
/// Unknown keys (e.g. old license stamps) are preserved on save.
/// </summary>
public sealed class ShanyraqConfig
{
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string DefaultPath => System.IO.Path.Combine(Home, ".shanyraq.json");
    public static string PreviousPath => System.IO.Path.Combine(Home, ".synyp_zhelisi.json");

    public static string DefaultSaveDir => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop", "Мұғалімнен келген файлдар");

    private static readonly JsonSerializerOptions SaveOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly object _lock = new();

    public string Path { get; }
    public JsonObject Root { get; private set; }

    private ShanyraqConfig(string path, JsonObject root) { Path = path; Root = root; }

    public static ShanyraqConfig Load(string? path = null, string? previousPath = null)
    {
        previousPath ??= path is null ? PreviousPath : null;
        path ??= DefaultPath;
        var source = !File.Exists(path) && previousPath is not null && File.Exists(previousPath) ? previousPath : path;
        JsonObject root;
        try { root = JsonNode.Parse(File.ReadAllText(source)) as JsonObject ?? []; }
        catch { root = []; }
        return new ShanyraqConfig(path, root);
    }

    /// <summary>In-memory config that is never written (demo mode).</summary>
    public static ShanyraqConfig InMemory() => new("", []);

    public void Save()
    {
        if (Path.Length == 0) return;
        lock (_lock)
        {
            var tmp = Path + ".tmp";
            File.WriteAllText(tmp, Root.ToJsonString(SaveOptions));
            File.Move(tmp, Path, overwrite: true);
        }
    }

    public void Update(Action<JsonObject> change)
    {
        lock (_lock) change(Root);
        Save();
    }

    // ---- student ----
    public sealed record StudentSettings(string Cab, int Pc, string Pw);

    public StudentSettings? Student
    {
        get => Root["student"] is JsonObject s && Json.Str(s["cab"]).Length > 0
            ? new StudentSettings(Json.Str(s["cab"]), Json.Int(s["pc"], 0), Json.Str(s["pw"]))
            : null;
        set => Root["student"] = value is null ? null : new JsonObject { ["cab"] = value.Cab, ["pc"] = value.Pc, ["pw"] = value.Pw };
    }

    public (bool On, List<string> Ban) Policy
    {
        get => Root["policy"] is JsonObject p
            ? (Json.Truthy(p["on"]), Json.Items(p["ban"]).Select(n => Json.Str(n)).ToList())
            : (false, []);
        set => Root["policy"] = new JsonObject { ["on"] = value.On, ["ban"] = new JsonArray(value.Ban.Select(b => (JsonNode)b).ToArray()) };
    }

    // ---- teacher ----
    public sealed record TeacherSettings(string Cab, string Pw);

    public TeacherSettings? Teacher
    {
        get => Root["teacher"] is JsonObject t && Json.Str(t["cab"]).Length > 0
            ? new TeacherSettings(Json.Str(t["cab"]), Json.Str(t["pw"]))
            : null;
        set => Root["teacher"] = value is null ? null : new JsonObject { ["cab"] = value.Cab, ["pw"] = value.Pw };
    }

    public Dictionary<string, (int Pc, string Mac)> Known
    {
        get => Root["known"] is JsonObject k
            ? k.Where(kv => kv.Value is JsonObject).ToDictionary(kv => kv.Key, kv => (Json.Int(kv.Value!["pc"], 0), Json.Str(kv.Value!["mac"])))
            : [];
        set
        {
            var o = new JsonObject();
            foreach (var (ip, d) in value) o[ip] = new JsonObject { ["pc"] = d.Pc, ["mac"] = d.Mac };
            Root["known"] = o;
        }
    }

    public List<string> Blocklist
    {
        get => Json.Items(Root["blocklist"]).Select(n => Json.Str(n)).Where(s => s.Length > 0).ToList();
        set => Root["blocklist"] = new JsonArray(value.Select(b => (JsonNode)b).ToArray());
    }

    /// <summary>Teacher UI theme id: system, light or dark (older palette ids are read as system).</summary>
    public string? Theme
    {
        get => Root["theme"] is null ? null : Json.Str(Root["theme"]);
        set => Root["theme"] = value;
    }

    /// <summary>UI language: kk, ru or en (key "lang"; missing = Windows language if ru/en, else kk).</summary>
    public string? Lang
    {
        get => Root["lang"] is null ? null : Json.Str(Root["lang"]);
        set => Root["lang"] = value;
    }

    /// <summary>"Оқушыларға жазуға рұқсат": students may start a chat (key "chat_students", default true).</summary>
    public bool StudentsMayWrite
    {
        get => Root["chat_students"] is null || Json.Truthy(Root["chat_students"]);
        set => Root["chat_students"] = value;
    }

    /// <summary>"Жапқанда трейге жасыру": the teacher window's X hides it to the tray (key "close_to_tray", default true).</summary>
    public bool CloseToTray
    {
        get => Root["close_to_tray"] is null || Json.Truthy(Root["close_to_tray"]);
        set => Root["close_to_tray"] = value;
    }

    /// <summary>The one-time "running in the tray" notice was shown (key "tray_hint_shown").</summary>
    public bool TrayHintShown
    {
        get => Json.Truthy(Root["tray_hint_shown"]);
        set => Root["tray_hint_shown"] = value;
    }

    public bool Enforce
    {
        get => Json.Truthy(Root["enforce"]);
        set => Root["enforce"] = value;
    }
}
