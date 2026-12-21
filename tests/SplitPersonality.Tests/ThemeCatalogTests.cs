namespace SplitPersonality.Tests;

public class ThemeCatalogTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("SplitPersonality-themes-").FullName;

    [Fact]
    public void PreviewColorsStayReadableAndOlderThemesPickUpTheirDefaults()
    {
        foreach (var theme in AppThemes.All)
        {
            var old = theme with { CodeKeyword = null, CodeString = null, CodeNumber = null, CodeComment = null };
            var loaded = ThemeCatalog.Parse(ThemeCatalog.Serialize([old])).Single();
            Assert.Equal(theme.CodeKeyword, loaded.KeywordColor);
            Assert.Equal(theme.CodeString, loaded.StringColor);
            Assert.Equal(theme.CodeNumber, loaded.NumberColor);
            Assert.Equal(theme.CodeComment, loaded.CommentColor);
            foreach (var color in new[] { theme.KeywordColor, theme.StringColor, theme.NumberColor, theme.CommentColor })
                Assert.True(ThemeEditorDialog.Contrast(color, theme.Surface) >= 4.5, $"{theme.Name}: {color}");
        }
    }

    [Fact]
    public void ASavedListGetsNewBuiltInsAndLosesUnchangedRetiredOnes()
    {
        var settings = Path.Combine(_folder, "settings.json");
        var catalog = new ThemeCatalog(settings);
        var light = AppThemes.All[0];
        // As the old built-ins shipped: Titanium untouched, Futura edited, Midnight untouched but in use.
        var titanium = new AppColorTheme("Titanium", true, "#302F3F", "#F0EBF7", "#C293EF", "#514365", "#D3AEF2", "#75608C", "#E6A0D8", Code: "#3F3E4E");
        var futura = new AppColorTheme("Futura", true, "#292C34", "#F5F0E5", "#F2B134", "#514634", "#F2C66D", "#75613C", "#80CBC4", Code: "#000000");
        var midnight = new AppColorTheme("Midnight", true, "#182238", "#E2E9F7", "#729EFF", "#2D4269", "#91B7FF", "#405D8A", "#82CFFF", Code: "#283247");
        var mine = light with { Name = "Mine" };
        File.WriteAllText(catalog.FilePath, ThemeCatalog.Serialize([light, titanium, futura, midnight, mine]));

        catalog.Reload("Midnight");
        var names = catalog.Themes.Select(t => t.Name).ToList();
        Assert.DoesNotContain("Titanium", names);
        Assert.Contains(futura, catalog.Themes);
        Assert.Contains(midnight, catalog.Themes);
        Assert.Contains("Mine", names);
        // Every built-in is there, once, and the file was brought up to date.
        Assert.All(AppThemes.All, b => Assert.Single(names, b.Name));
        Assert.Equal(names, ThemeCatalog.Parse(File.ReadAllText(catalog.FilePath)).Select(t => t.Name));

        // Nothing more to do the second time: the file is left as it is.
        var written = File.GetLastWriteTimeUtc(catalog.FilePath);
        catalog.Reload("Midnight");
        Assert.Equal(written, File.GetLastWriteTimeUtc(catalog.FilePath));
    }

    // A restyled built-in: an unchanged old copy takes the new look in its place, even in use; an edited one is left alone.
    [Fact]
    public void AnUnchangedOldTokyoNightGetsTheNewLook()
    {
        var catalog = new ThemeCatalog(Path.Combine(_folder, "settings.json"));
        var old = new AppColorTheme("Tokyo Night", true, "#1A1B26", "#C0CAF5", "#7AA2F7", "#283457", "#7DCFFF", "#3B4261", "#BB9AF7", Code: "#24283B");
        var now = AppThemes.All.Single(t => t.Name == "Tokyo Night");
        Assert.NotEqual(old, now);
        File.WriteAllText(catalog.FilePath, ThemeCatalog.Serialize([AppThemes.All[0], old, AppThemes.All[1]]));
        catalog.Reload("Tokyo Night");
        Assert.Equal(now, catalog.Themes[1]);
        Assert.Single(catalog.Themes, t => t.Name == "Tokyo Night");

        var edited = old with { Accent = "#123456" };
        File.WriteAllText(catalog.FilePath, ThemeCatalog.Serialize([AppThemes.All[0], edited]));
        catalog.Reload();
        Assert.Contains(edited, catalog.Themes);
        Assert.DoesNotContain(now, catalog.Themes);
    }

    public void Dispose() => Directory.Delete(_folder, true);
}
