using System.Text.Json;
using System.Text.Json.Serialization;
using SplitPersonality.Core;

namespace SplitPersonality;

internal enum WindowPlacement { Cascade, MatchCurrent, LastSaved }

// Everything lives in %LOCALAPPDATA%\SplitPersonality\settings.json. Missing values take the defaults here,
// so settings from an older version still load.
// Adding a setting: it goes in exports by itself. If it's this PC's state instead (window, open folders, history,
// one-time flags), add it to SettingsTransfer.WithStateOf. A file it needs (like command icons) has to be carried
// in SettingsTransfer too.
internal sealed record AppSettings(bool? DarkTheme = null, string? ColorTheme = null,
    int? WindowX = null, int? WindowY = null, double? WindowWidth = null, double? WindowHeight = null, bool WindowMaximized = false,
    bool AllowMultipleCopies = false, bool RunAsAdministrator = false, UpdateSettings? Updates = null,
    PanelState? Left = null, PanelState? Right = null, bool RightActive = false, double? LeftShare = null, bool SinglePane = false,
    StartupSettings? Startup = null, DisplaySettings? Display = null, OperationSettings? Operations = null,
    ArchiveSettings? Archives = null, QuickOpenSettings? QuickOpen = null, ProgramSettings? Programs = null,
    string[]? Favorites = null, string[]? RecentFolders = null, CustomCommand[]? Commands = null, bool DefaultFavoritesAdded = false,
    SearchSettings? Search = null, string[]? RecentNames = null, string[]? RecentTexts = null, string[]? RecentSearchFolders = null,
    Dictionary<string, string>? FavoriteNames = null, DialogBounds? CustomizeWindow = null,
    WindowPlacement NewWindows = WindowPlacement.Cascade)
{
    // The quick-open list keeps this many recent folders.
    public const int RecentLimit = 20;

    // The search box's dropdowns, newest first.
    public AppSettings RememberSearch(string name, string? text, string root) => this with
    {
        RecentNames = name.Trim().Length == 0 ? RecentNames : Recent(name.Trim(), RecentNames),
        RecentTexts = text is not { Length: > 0 } ? RecentTexts : Recent(text, RecentTexts),
        RecentSearchFolders = Recent(root, RecentSearchFolders, PathRules.Comparer)
    };

    private static string[] Recent(string item, string[]? list, StringComparer? comparer = null) =>
        new[] { item }.Concat(list ?? []).Distinct(comparer ?? StringComparer.Ordinal).Take(RecentLimit).ToArray();

    public AppSettings RememberFolder(string path)
    {
        var recent = new[] { path }.Concat(RecentFolders ?? []).Distinct(PathRules.Comparer).Take(RecentLimit).ToArray();
        return this with { RecentFolders = recent };
    }

    // Null until the favorites are first changed, so a fresh start has these. Stored as shell: names,
    // so they work on any PC (and in an export).
    public static readonly string[] DefaultFavorites = ["shell:Desktop", "shell:Downloads"];

    // A line between favorites in the star's menu.
    public const string FavoriteSeparator = "-";

    // As stored: a path, a shell:Name or a separator.
    [JsonIgnore] public string[] FavoriteList => Favorites ?? DefaultFavorites;

    // Puts the default favorites in front of a list saved before there were any, once, so taking one out sticks.
    public AppSettings AddDefaultFavorites()
    {
        if (DefaultFavoritesAdded) return this;
        if (Favorites == null) return this with { DefaultFavoritesAdded = true };
        var missing = DefaultFavorites.Where(d => !Favorites.Any(f => PathRules.AreEqual(KnownFolders.Resolve(f), KnownFolders.Resolve(d))));
        return this with { Favorites = [.. missing, .. Favorites], DefaultFavoritesAdded = true };
    }

    public bool IsFavorite(string path) => FavoriteList.Any(f => PathRules.AreEqual(KnownFolders.Resolve(f), path));

    // The name shown for a favorite instead of its folder's, by the favorite as saved; null shows the folder's.
    public string? FavoriteName(string favorite) => FavoriteNames?.GetValueOrDefault(favorite);

    public AppSettings ToggleFavorite(string path) => this with
    {
        Favorites = IsFavorite(path)
            ? FavoriteList.Where(f => !PathRules.AreEqual(KnownFolders.Resolve(f), path)).ToArray()
            : FavoriteList.Append(path).ToArray()
    };

    // Settings > Programs used to pick F4's editor and the terminal. Now those are the user's own commands:
    // the editor on F4, and both in place of the built-in Edit and Terminal on the toolbar and in the menu.
    public AppSettings MovePrograms()
    {
        if (Programs is not { } programs) return this;
        var commands = (Commands ?? []).ToList();
        var display = Display;
        if (programs.Editor is { Length: > 0 } editor)
        {
            var program = editor.Trim('"');
            var edit = new CustomCommand(CustomCommands.NewId(), $"Edit in {Path.GetFileNameWithoutExtension(program)}",
                (program.Contains(' ') ? $"\"{program}\"" : program) + " {file}", Shortcut: "F4");
            commands.Add(edit);
            display = Swap(display, "Edit", CustomCommands.Key(edit));
        }
        if (programs.Terminal is { Length: > 0 } terminal)
        {
            // {folder} means the same in a command, which also starts in the panel's folder.
            var open = new CustomCommand(CustomCommands.NewId(), "Open terminal here", terminal);
            commands.Add(open);
            display = Swap(display, "Terminal", CustomCommands.Key(open));
        }
        return this with { Programs = null, Commands = commands.Count == 0 ? null : commands.ToArray(), Display = display };
    }

    // Null lists are the standard ones, which have neither Edit nor Terminal.
    private static DisplaySettings? Swap(DisplaySettings? display, string from, string to)
    {
        string Replace(string key) => MenuItems.IsGroup(key) ? MenuItems.Group(MenuItems.Members(key).Select(Replace), MenuItems.LookOf(key))
            : MenuItems.IsSplit(key) ? MenuItems.Split(MenuItems.Choices(key).Select(Replace)) : key == from ? to : key;
        return display == null ? null : display with { Toolbar = display.Toolbar?.Select(Replace).ToArray(), Menu = display.Menu?.Select(Replace).ToArray() };
    }

    internal static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SplitPersonality", "settings.json");
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public static AppSettings Read(string? filePath = null) => TryRead(filePath) ?? new();

    internal static AppSettings? TryRead(string? filePath)
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(filePath ?? FilePath), Json); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public void Save(string? filePath = null) =>
        AtomicFile.WriteAllText(filePath ?? FilePath, JsonSerializer.Serialize(this, Json));
}

// Where a panel was and how it was sorted. Path may be inside an archive.
// With more than one tab, Tabs holds each of them and ActiveTab the one showing, which is also Path.
internal sealed record PanelState(string? Path = null, SortColumn Sort = SortColumn.Name, bool Descending = false,
    PanelState[]? Tabs = null, int ActiveTab = 0, bool Pinned = false, SearchQuery? LastSearch = null, Guid? Results = null);

// Where a panel's tabs go. Center puts them against the splitter, written up and down.
internal enum TabPlacement { Top, Bottom, Center }

// How the right-click menu's lines of buttons show each command.
internal enum ButtonLook { Labels, Icons, Both }

internal enum SortColumn { Name, Size, Type, Modified, Folder }

// Null start folders mean "where it was last time"; a folder that's gone falls back to the user's home folder.
// Where a resizable window was left: its top-left in pixels and its size.
internal sealed record DialogBounds(int X, int Y, double Width, double Height);

internal sealed record StartupSettings(bool RememberFolders = true, string? LeftFolder = null, string? RightFolder = null);

// SizeFormat Short is "1.23 MB", Exact is every byte. Outlines or Windows' icons is the theme's choice (Line icons).
internal sealed record DisplaySettings(bool ShowHidden = false, bool ShowSystem = false, bool FoldersFirst = true,
    bool ExactSizes = false, bool ClearFilterOnFolderChange = true,
    bool AutoRefresh = true, string[]? Toolbar = null, string[]? Menu = null, TabPlacement Tabs = TabPlacement.Top,
    int ConfirmTabsOver = 10, Density Density = Density.Comfortable,
    // Columns turned off from the header's right-click menu: in folders, and in search results (null: Type).
    // MenuButtons is the look of a menu group that hasn't one of its own; it was once set for all of them in Settings.
    // PickByName: only the name picks a row; clicks beside it are about the folder, as on blank space (like Directory Opus).
    string[]? HiddenColumns = null, string[]? HiddenResultColumns = null, ButtonLook MenuButtons = ButtonLook.Both,
    bool PickByName = true,
    // PinnedOpenWindows: a pinned tab sends other folders to a new window instead of a new tab.
    bool PinnedOpenWindows = false,
    // HoverPreview: resting the mouse on a file shows Windows' thumbnail of it.
    bool HoverPreview = true);

internal sealed record OperationSettings(bool ConfirmDelete = true, bool UseRecycleBin = true, bool ConfirmCopyMove = false,
    ConflictMode Conflicts = ConflictMode.Ask);

// OpenAsFolders browses archives inside the panel; otherwise Enter opens them with their Windows app.
internal sealed record ArchiveSettings(bool OpenAsFolders = true, ArchiveFormat Format = ArchiveFormat.Zip, int Level = 6,
    ZipEncryption Encryption = ZipEncryption.Aes256, bool RememberPasswords = true);

internal enum PreviewPlacement { Below, Right, Auto }

// Ctrl+F. Excluded null means the defaults; text is only looked for in files up to MaxTextMB.
// EverythingInstance: null for whichever Everything is running, "" for the main one, or an -instance name.
internal sealed record SearchSettings(string[]? Excluded = null, int MaxTextMB = 50, bool UseEverything = true,
    string? EverythingInstance = null, PreviewPlacement Preview = PreviewPlacement.Auto)
{
    [JsonIgnore] public IReadOnlyList<string> ExcludedList => Excluded ?? SearchRun.DefaultExcluded;
}

// Excluded null means the defaults, so new defaults reach everyone who never changed them.
internal sealed record QuickOpenSettings(bool UseEverything = true, bool IncludeFiles = false, int MaxResults = 50, string[]? Excluded = null)
{
    [JsonIgnore] public IReadOnlyList<string> ExcludedList => Excluded ?? QuickOpenSearch.DefaultExcluded;
}

// From before commands had shortcuts; only read, to turn into commands (AppSettings.MovePrograms).
internal sealed record ProgramSettings(string? Editor = null, string? Terminal = null);

// EveryDays = 0 checks on every startup.
internal sealed record UpdateSettings(bool CheckOnStartup = true, int EveryDays = 0, DateTime? LastCheckUtc = null);
