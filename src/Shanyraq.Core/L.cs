using System.Globalization;
using System.Resources;

namespace Shanyraq.Core;

/// <summary>
/// UI strings for both apps (Strings.resx = Kazakh, Strings.ru.resx, Strings.en.resx).
/// The language is "kk", "ru" or "en"; anything else falls back to the Windows UI language (ru/en) or Kazakh.
/// </summary>
public static class L
{
    private static readonly ResourceManager Rm = new("Shanyraq.Core.Strings", typeof(L).Assembly);
    private static readonly string WindowsLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    /// <summary>Language ids with their names as shown in the picker.</summary>
    public static readonly (string Id, string Name)[] Languages = [("kk", "Қазақша"), ("ru", "Русский"), ("en", "English")];

    public static string Lang { get; private set; } = "kk";
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("kk");

    /// <summary>Raised after <see cref="Set"/> changes the language.</summary>
    public static event Action? Changed;

    /// <summary>A saved id if valid, otherwise the default: the Windows UI language if it is Russian or English, else Kazakh.</summary>
    public static string Normalize(string? id) =>
        id is "kk" or "ru" or "en" ? id : WindowsLang is "ru" or "en" ? WindowsLang : "kk";

    public static void Set(string? id)
    {
        var lang = Normalize(id);
        var changed = lang != Lang;
        Lang = lang;
        Culture = CultureInfo.GetCultureInfo(lang);
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = Culture;
        if (changed) Changed?.Invoke();
    }

    public static string T(string key) => Rm.GetString(key, Culture) ?? key;

    public static string F(string key, params object?[] args) => string.Format(Culture, T(key), args);

    /// <summary>"ПК-07" / "PC-07".</summary>
    public static string Pc(int n) => F("PcName", n);
}
