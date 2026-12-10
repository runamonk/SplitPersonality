using System.Text.Json;
using System.Text.Json.Serialization;
using SplitPersonality.Core;

namespace SplitPersonality;

// Everything lives in %LOCALAPPDATA%\SplitPersonality\settings.json. Missing values take the defaults here,
// so settings from an older version still load.
internal sealed record AppSettings(bool? DarkTheme = null, string? ColorTheme = null,
    int? WindowX = null, int? WindowY = null, double? WindowWidth = null, double? WindowHeight = null, bool WindowMaximized = false,
    bool AllowMultipleCopies = false, bool RunAsAdministrator = false, UpdateSettings? Updates = null,
    PanelState? Left = null, PanelState? Right = null, bool RightActive = false, double? LeftShare = null,
    StartupSettings? Startup = null, DisplaySettings? Display = null, OperationSettings? Operations = null,
    ArchiveSettings? Archives = null, QuickOpenSettings? QuickOpen = null, ProgramSettings? Programs = null,
    string[]? Favorites = null, string[]? RecentFolders = null, CustomCommand[]? Commands = null)
{
    // The quick-open list keeps this many recent folders.
    public const int RecentLimit = 20;

    public AppSettings RememberFolder(string path)
    {
        var recent = new[] { path }.Concat(RecentFolders ?? []).Distinct(PathRules.Comparer).Take(RecentLimit).ToArray();
        return this with { RecentFolders = recent };
    }

    public bool IsFavorite(string path) => (Favorites ?? []).Contains(path, PathRules.Comparer);

    public AppSettings ToggleFavorite(string path) => this with
    {
        Favorites = IsFavorite(path)
            ? (Favorites ?? []).Where(f => !PathRules.AreEqual(f, path)).ToArray()
            : (Favorites ?? []).Append(path).ToArray()
    };

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SplitPersonality", "settings.json");
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public static AppSettings Read(string? filePath = null)
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(filePath ?? FilePath), Json) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string? filePath = null) =>
        AtomicFile.WriteAllText(filePath ?? FilePath, JsonSerializer.Serialize(this, Json));
}

// Where a panel was and how it was sorted. Path may be inside an archive.
// With more than one tab, Tabs holds each of them and ActiveTab the one showing, which is also Path.
internal sealed record PanelState(string? Path = null, SortColumn Sort = SortColumn.Name, bool Descending = false,
    PanelState[]? Tabs = null, int ActiveTab = 0);

// Where a panel's tabs go. Center puts them against the splitter, written up and down.
internal enum TabPlacement { Top, Bottom, Center }

internal enum SortColumn { Name, Size, Type, Modified }

// Null start folders mean "where it was last time"; a folder that's gone falls back to the user's home folder.
internal sealed record StartupSettings(bool RememberFolders = true, string? LeftFolder = null, string? RightFolder = null);

// SizeFormat Short is "1.23 MB", Exact is every byte.
internal sealed record DisplaySettings(bool ShowHidden = false, bool ShowSystem = false, bool FoldersFirst = true,
    bool ShowIcons = true, bool ExactSizes = false, bool ClearFilterOnFolderChange = true,
    bool AutoRefresh = true, string[]? Toolbar = null, string[]? Menu = null, TabPlacement Tabs = TabPlacement.Top);

internal sealed record OperationSettings(bool ConfirmDelete = true, bool UseRecycleBin = true, bool ConfirmCopyMove = false,
    ConflictMode Conflicts = ConflictMode.Ask);

// OpenAsFolders browses archives inside the panel; otherwise Enter opens them with their Windows app.
internal sealed record ArchiveSettings(bool OpenAsFolders = true, ArchiveFormat Format = ArchiveFormat.Zip, int Level = 6,
    ZipEncryption Encryption = ZipEncryption.Aes256, bool RememberPasswords = true);

// Excluded null means the defaults, so new defaults reach everyone who never changed them.
internal sealed record QuickOpenSettings(bool UseEverything = true, bool IncludeFiles = false, int MaxResults = 50, string[]? Excluded = null)
{
    [JsonIgnore] public IReadOnlyList<string> ExcludedList => Excluded ?? QuickOpenSearch.DefaultExcluded;
}

// Empty means the built-in choice: Notepad for F4, Windows Terminal (or Command Prompt) for the terminal.
internal sealed record ProgramSettings(string? Editor = null, string? Terminal = null);

// EveryDays = 0 checks on every startup.
internal sealed record UpdateSettings(bool CheckOnStartup = true, int EveryDays = 0, DateTime? LastCheckUtc = null);
