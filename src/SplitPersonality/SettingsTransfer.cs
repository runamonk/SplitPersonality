using System.Text.Json;
using System.Text.Json.Serialization;

namespace SplitPersonality;

// What an export carries besides the settings themselves. All on by default; the export dialog can turn them off.
internal sealed record SettingsParts(bool Commands = true, bool Themes = true, bool Favorites = true, bool StartupFolders = true);

// The file: which parts it has, the settings, the themes file's array when themes were included, and the
// commands' copied icons by file name, in base64.
internal sealed record SettingsExport(string? App, int Version, SettingsParts? Parts, AppSettings? Settings, JsonElement? Themes,
    Dictionary<string, string>? Icons = null);

// Configuration to carry to another PC. Window placement, open folders and tabs, history and the last
// update check belong to this PC: they never leave it, and an import keeps this PC's.
internal static class SettingsTransfer
{
    private const string AppName = "SplitPersonality";
    private const int Version = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Export(AppSettings settings, SettingsParts parts, string themesJson)
    {
        var startup = settings.Startup ?? new();
        var clean = WithStateOf(settings, new AppSettings()) with
        {
            Startup = parts.StartupFolders ? startup : startup with { LeftFolder = null, RightFolder = null },
            Favorites = parts.Favorites ? settings.Favorites : null,
            FavoriteNames = parts.Favorites ? settings.FavoriteNames : null,
            Commands = parts.Commands ? settings.Commands : null
        };
        var themes = parts.Themes ? JsonDocument.Parse(themesJson).RootElement.Clone() : (JsonElement?)null;
        var icons = parts.Commands ? CommandIcons.Embed(settings.Commands) : null;
        return JsonSerializer.Serialize(new SettingsExport(AppName, Version, parts, clean, themes, icons), Json) + Environment.NewLine;
    }

    // The settings to save, with this PC's state and any parts the file doesn't have kept from current.
    // Themes is the themes file's new text, or null to leave it; Icons are the commands' pictures to write.
    // Throws InvalidDataException for a bad file.
    public static (AppSettings Settings, string? Themes, SettingsParts Parts, Dictionary<string, string>? Icons) Import(string json, AppSettings current)
    {
        SettingsExport? file;
        try { file = JsonSerializer.Deserialize<SettingsExport>(json, Json); }
        catch (JsonException) { file = null; }
        if (file is not { App: AppName, Parts: { } parts, Settings: { } settings })
            throw new InvalidDataException("That isn't a Split Personality settings file.");
        if (file.Version > Version)
            throw new InvalidDataException("That settings file is from a newer version of Split Personality. Update this copy first.");
        string? themes = null;
        if (parts.Themes && file.Themes is { } element)
        {
            try { themes = ThemeCatalog.Serialize(ThemeCatalog.Parse(element.GetRawText())); }
            catch (Exception e) when (e is JsonException or InvalidDataException) { throw new InvalidDataException("The themes in that file are damaged: " + e.Message); }
        }
        var startup = settings.Startup ?? new();
        var here = current.Startup ?? new();
        var merged = WithStateOf(settings, current) with
        {
            Startup = parts.StartupFolders ? startup : startup with { LeftFolder = here.LeftFolder, RightFolder = here.RightFolder },
            Favorites = parts.Favorites ? settings.Favorites : current.Favorites,
            FavoriteNames = parts.Favorites ? settings.FavoriteNames : current.FavoriteNames,
            Commands = parts.Commands ? settings.Commands : current.Commands
        };
        // An export from before commands had shortcuts may still have an editor and terminal, and one from before
        // dropdowns a menu without them.
        return (merged.MovePrograms(), themes, parts, parts.Commands ? file.Icons : null);
    }

    // Settings with the PC-only state taken from another set of settings. New state fields go here.
    private static AppSettings WithStateOf(AppSettings settings, AppSettings state) => settings with
    {
        WindowX = state.WindowX, WindowY = state.WindowY, WindowWidth = state.WindowWidth, WindowHeight = state.WindowHeight,
        WindowMaximized = state.WindowMaximized, Left = state.Left, Right = state.Right, RightActive = state.RightActive,
        LeftShare = state.LeftShare, RecentFolders = state.RecentFolders, DefaultFavoritesAdded = state.DefaultFavoritesAdded,
        RecentNames = state.RecentNames, RecentTexts = state.RecentTexts, RecentSearchFolders = state.RecentSearchFolders,
        CustomizeWindow = state.CustomizeWindow,
        Updates = (settings.Updates ?? new()) with { LastCheckUtc = state.Updates?.LastCheckUtc }
    };
}
