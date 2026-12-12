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
        set
        {
            if (value is null) { Root["student"] = null; return; }
            // other keys of "student" (pinned teachers) are kept
            if (Root["student"] is not JsonObject s) Root["student"] = s = [];
            (s["cab"], s["pc"], s["pw"]) = (value.Cab, value.Pc, value.Pw);
        }
    }

    /// <summary>Pinned teacher keys: "student" → "teachers" [{pk, fp, name, added}] and "pending" {pk, fp, name, seen}.</summary>
    public TeacherTrust LoadTrust()
    {
        lock (_lock)
        {
            var s = Root["student"] as JsonObject;
            return new TeacherTrust(
                Json.Items(s?["teachers"]).Select(n => TrustedTeacher.FromJson(n, "added")).OfType<TrustedTeacher>(),
                TrustedTeacher.FromJson(s?["pending"], "seen"));
        }
    }

    /// <summary>Writes <paramref name="trust"/> into "student" and saves the file.</summary>
    public void SaveTrust(TeacherTrust trust)
    {
        var (list, pending) = (trust.Trusted, trust.Pending);
        Update(root =>
        {
            if (root["student"] is not JsonObject s) root["student"] = s = [];
            s["teachers"] = new JsonArray(list.Select(t => (JsonNode)t.ToJson("added")).ToArray());
            s["pending"] = pending?.ToJson("seen");
        });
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

    /// <summary>Last successful check for a new release on GitHub (key "update_checked", Unix seconds).</summary>
    public DateTimeOffset? UpdateChecked
    {
        get => Root["update_checked"] is null ? null : DateTimeOffset.FromUnixTimeSeconds((long)Json.Double(Root["update_checked"], 0));
        set { if (value is { } v) Root["update_checked"] = v.ToUnixTimeSeconds(); else Root.Remove("update_checked"); }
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

    // ---- roles, cabinets, sections ----

    /// <summary>Saved role of this computer: "teacher", "student" or null (ask). Key "role".</summary>
    public string? Role
    {
        get => Json.Str(Root["role"]) is "teacher" or "student" ? Json.Str(Root["role"]) : null;
        set => Root["role"] = value;
    }

    /// <summary>
    /// Extra addresses the teacher probes besides the broadcast (key "scan_ranges"), e.g. "10.0.6.0/24",
    /// "10.0.7.10-10.0.7.90" or a single IP. See <see cref="IpRanges"/>.
    /// </summary>
    public List<string> ScanRanges
    {
        get => Json.Items(Root["scan_ranges"]).Select(n => Json.Str(n).Trim()).Where(s => s.Length > 0).ToList();
        set => Root["scan_ranges"] = new JsonArray(value.Select(b => (JsonNode)b).ToArray());
    }

    /// <summary>
    /// The teacher's saved cabinets (key "cabinets"). Configs written before cabinets existed get one entry built
    /// from "teacher" and the top-level "known" map; nothing is written until a cabinet is saved.
    /// </summary>
    public List<CabinetConfig> Cabinets
    {
        get
        {
            lock (_lock)
            {
                if (Root["cabinets"] is JsonArray a)
                    return a.OfType<JsonObject>().Select(CabinetConfig.FromJson).Where(c => c.Cab.Length > 0)
                        .GroupBy(c => c.Cab).Select(g => g.First()).ToList();
                return Teacher is { } t ? [new CabinetConfig(t.Cab, t.Pw) { Known = Known }] : [];
            }
        }
    }

    /// <summary>Adds or replaces a cabinet (matched by number). Keys of the stored entry this version does not know are kept.</summary>
    public void SaveCabinet(CabinetConfig cabinet)
    {
        Update(root =>
        {
            var list = EnsureCabinetArray(root);
            var existing = list.OfType<JsonObject>().FirstOrDefault(o => Json.Str(o["cab"]) == cabinet.Cab);
            if (existing is null) list.Add(existing = new JsonObject());
            cabinet.WriteTo(existing);
        });
    }

    public void RemoveCabinet(string cab)
    {
        Update(root =>
        {
            var list = EnsureCabinetArray(root);
            foreach (var o in list.OfType<JsonObject>().Where(o => Json.Str(o["cab"]) == cab).ToList()) list.Remove(o);
        });
    }

    // called under _lock: turns the implicit (migrated) cabinet list into a stored one
    private JsonArray EnsureCabinetArray(JsonObject root)
    {
        if (root["cabinets"] is JsonArray a) return a;
        var arr = new JsonArray();
        if (root["teacher"] is JsonObject t && Json.Str(t["cab"]).Length > 0)
        {
            var o = new JsonObject();
            new CabinetConfig(Json.Str(t["cab"]), Json.Str(t["pw"])) { Known = Known }.WriteTo(o);
            arr.Add(o);
        }
        root["cabinets"] = arr;
        return arr;
    }
}

/// <summary>A named group of PCs inside a cabinet (teacher side only). Color is "#RRGGBB" or "".</summary>
public sealed record SectionConfig(string Name, string Color, List<int> Pcs)
{
    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["color"] = Color,
        ["pcs"] = new JsonArray(Pcs.Distinct().Order().Select(p => (JsonNode)p).ToArray()),
    };

    public static SectionConfig? FromJson(JsonNode? n) => n is JsonObject o && Json.Str(o["name"]).Trim().Length > 0
        ? new SectionConfig(Json.Str(o["name"]).Trim(), Json.Str(o["color"]), Json.Items(o["pcs"]).Select(p => Json.Int(p, -1)).Where(p => p >= 0).Distinct().ToList())
        : null;
}

/// <summary>One saved cabinet of the teacher: number, password, sections and the PCs seen in it (ip → pc, mac).</summary>
public sealed record CabinetConfig(string Cab, string Pw)
{
    public List<SectionConfig> Sections { get; init; } = [];
    public Dictionary<string, (int Pc, string Mac)> Known { get; init; } = [];

    public static CabinetConfig FromJson(JsonObject o) => new(Json.Str(o["cab"]), Json.Str(o["pw"]))
    {
        Sections = Json.Items(o["sections"]).Select(SectionConfig.FromJson).OfType<SectionConfig>().ToList(),
        Known = o["known"] is JsonObject k
            ? k.Where(kv => kv.Value is JsonObject).ToDictionary(kv => kv.Key, kv => (Json.Int(kv.Value!["pc"], 0), Json.Str(kv.Value!["mac"])))
            : [],
    };

    /// <summary>Writes the known fields into <paramref name="o"/>, leaving its other keys alone.</summary>
    public void WriteTo(JsonObject o)
    {
        o["cab"] = Cab;
        o["pw"] = Pw;
        o["sections"] = new JsonArray(Sections.Select(s => (JsonNode)s.ToJson()).ToArray());
        var k = new JsonObject();
        foreach (var (ip, d) in Known) k[ip] = new JsonObject { ["pc"] = d.Pc, ["mac"] = d.Mac };
        o["known"] = k;
    }
}
