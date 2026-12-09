using System.Collections;
using System.Globalization;
using System.Resources;
using Shanyraq.Core;
using Xunit;

namespace Shanyraq.Core.Tests;

public class StringsTests
{
    private static Dictionary<string, string> Read(string culture)
    {
        var rm = new ResourceManager("Shanyraq.Core.Strings", typeof(L).Assembly);
        var set = rm.GetResourceSet(culture.Length == 0 ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(culture), true, false)!;
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    [Fact]
    public void AllLanguagesHaveTheSameKeysAndNoEmptyValues()
    {
        var kk = Read("");
        Assert.NotEmpty(kk);
        foreach (var lang in new[] { "ru", "en" })
        {
            var other = Read(lang);
            Assert.Equal(kk.Keys.Order(), other.Keys.Order());
            Assert.All(other, e => Assert.False(string.IsNullOrWhiteSpace(e.Value), $"{lang}: {e.Key} is empty"));
        }
        Assert.All(kk, e => Assert.False(string.IsNullOrWhiteSpace(e.Value), $"kk: {e.Key} is empty"));
    }

    [Fact]
    public void LanguageSwitchesAndUnknownIdsFallBack()
    {
        L.Set("en");
        Assert.Equal("PC-07", L.Pc(7));
        L.Set("ru");
        Assert.Equal("Учитель", L.T("Teacher"));
        L.Set("kk");
        Assert.Equal("Мұғалім", L.T("Teacher"));
        Assert.Contains(L.Normalize("shanyraq"), new[] { "kk", "ru", "en" });
    }
}
