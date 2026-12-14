using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Localization;

namespace ImageToImageConverter.Core.Tests;

public class LocalizationTests
{
    public static TheoryData<string> ResourceFolders => new()
    {
        "src/ImageToImageConverter.Core/Resources",
        "src/ImageToImageConverter/Resources",
    };

    [Theory]
    [MemberData(nameof(ResourceFolders))]
    public void ItalianResources_MatchEnglishKeysAndPlaceholders(string folder)
    {
        string dir = Path.Combine(RepoRoot(), folder);
        var en = Read(Path.Combine(dir, "Strings.resx"));
        var it = Read(Path.Combine(dir, "Strings.it.resx"));

        Assert.NotEmpty(en);
        Assert.Equal(en.Keys.Order(), it.Keys.Order());
        foreach (var (key, value) in en)
        {
            Assert.False(string.IsNullOrWhiteSpace(it[key]), key + " is empty in Italian");
            Assert.True(Placeholders(value).SetEquals(Placeholders(it[key])), key + " has different placeholders");
        }
    }

    [Fact]
    public void LocalizedText_FollowsCurrentUiCulture()
    {
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            var text = LocalizedText.Of("Plan_AlreadyExists", "a.jpg");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            Assert.Equal("a.jpg already exists", text.ToString());
            Assert.Equal("Windows icon", FormatRegistry.GetById("ico")!.DisplayName);

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("it");
            Assert.Equal("Esiste già a.jpg", text.ToString());
            Assert.Equal("Icona Windows", FormatRegistry.GetById("ico")!.DisplayName);
        }
        finally
        {
            CultureInfo.CurrentUICulture = saved;
        }
    }

    private static Dictionary<string, string> Read(string path) =>
        XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? string.Empty);

    private static HashSet<string> Placeholders(string s) =>
        Regex.Matches(s, @"\{(\d+)(?::[^}]*)?\}").Select(m => m.Groups[1].Value).ToHashSet();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ImageToImageConverter.sln")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
