using System.Text.Json;
using System.Text.Json.Serialization;
using SplitPersonality.Core;

namespace SplitPersonality;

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
    SearchSettings? Search = null, string[]? RecentNames = null, string[]? RecentTexts = null,
    Dictionary<string, string>? FavoriteNames = null)
{
    // The quick-open list keeps this many recent folders.
    public const int RecentLimit = 20;

    // The search box's dropdowns, newest first.
    public AppSettings RememberSearch(string name, string? text) => this with
    {
        RecentNames = name.Trim().Length == 0 ? RecentNames : Recent(name.Trim(), RecentNames),
        RecentTexts = text is not { Length: > 0 } ? RecentTexts : Recent(text, RecentTexts)
    };

    private static string[] Recent(string item, string[]? list) =>
        new[] { item }.Concat(list ?? []).Distinct(StringComparer.Ordinal).Take(RecentLimit).ToArray();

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

    // Copy, Move and Delete got dropdowns (Copy as…, Move as…, Delete permanently). A menu customized before then
    // gets them once, wherever those items are; one whose partner is already in the menu elsewhere is left alone.
    // Marked done after, so a dropdown taken apart later stays apart.
    public AppSettings AddMenuDropdowns()
    {
        var display = Display ?? new DisplaySettings();
        if (display.MenuDropdowns) return this;
        if (display.Menu is not { } menu) return this with { Display = display with { MenuDropdowns = true } };
        (string Key, string Partner)[] pairs = [("CopyToOther", "CopyAs"), ("MoveToOther", "MoveAs"), ("Delete", "DeletePermanently")];
        // The menu as it shows, renamed and tidied, so something it would drop doesn't count as there.
        var keys = MenuItems.Parse(menu, Commands);
        var used = keys.SelectMany(MenuItems.Leaves).ToHashSet();
        string Replace(string key)
        {
            if (MenuItems.IsGroup(key)) return MenuItems.Group(MenuItems.Members(key).Select(Replace), MenuItems.LookOf(key));
            return pairs.FirstOrDefault(p => p.Key == key) is { Key: not null } pair && !used.Contains(pair.Partner) ? MenuItems.Split([key, pair.Partner]) : key;
        }
        return this with { Display = display with { Menu = keys.Select(Replace).ToArray(), MenuDropdowns = true } };
    }

    // Pin tab came later; a customized menu gets it once, after New folder (or at the end), unless it's there already.
    public AppSettings AddMenuPinTab()
    {
        var display = Display ?? new DisplaySettings();
        if (display.MenuPinTab) return this;
        if (display.Menu is not { } menu) return this with { Display = display with { MenuPinTab = true } };
        var keys = MenuItems.Parse(menu, Commands);
        if (!keys.SelectMany(MenuItems.Leaves).Contains("PinTab"))
        {
            var at = keys.FindIndex(k => MenuItems.Leaves(k).Contains("NewFolder"));
            keys.Insert(at < 0 ? keys.Count : at + 1, "PinTab");
        }
        return this with { Display = display with { Menu = keys.ToArray(), MenuPinTab = true } };
    }

    // Items that have a ready-made dropdown are folded into it once: the dropdown takes the place of the first of them,
    // in a line or not, and the rest leave. One the user already put in a dropdown of their own is left alone.
    // Choices that came with this (Run as administrator, Run with PowerShell, Mount, Unmount) join a dropdown made before, after their neighbour.
    public AppSettings AddMenuReadyDropdowns()
    {
        var display = Display ?? new DisplaySettings();
        if (display.MenuReadyDropdowns) return this;
        if (display.Menu is not { } menu) return this with { Display = display with { MenuReadyDropdowns = true } };
        var keys = MenuItems.Parse(menu, Commands).Select(k => MenuItems.Members(k).ToList()).ToList();
        var looks = MenuItems.Parse(menu, Commands).Select(k => MenuItems.IsGroup(k) ? (MenuItems.LookOf(k), true) : (null, false)).ToList();
        foreach (var ready in MenuItems.ReadySplits)
        {
            var choices = MenuItems.Choices(ready);
            if (keys.SelectMany(m => m).Any(k => MenuItems.IsSplit(k) && MenuItems.Choices(k).Intersect(choices).Any())) continue;
            var first = keys.SelectMany((m, i) => m.Select((k, j) => (i, j, k))).FirstOrDefault(x => choices.Contains(x.k));
            if (first.k == null) continue;
            keys[first.i][first.j] = ready;
            for (var i = 0; i < keys.Count; i++) keys[i].RemoveAll(k => k != ready && choices.Contains(k));
        }
        foreach (var (added, after) in new[] { ("RunAsAdmin", "OpenWith"), ("RunPowerShell", "OpenWith"), ("MountImage", "ExtractToOther"), ("UnmountImage", "MountImage") })
        {
            var split = keys.SelectMany(m => m).FirstOrDefault(k => MenuItems.IsSplit(k) && MenuItems.Choices(k).Contains(after));
            if (split == null || keys.SelectMany(m => m).SelectMany(MenuItems.Choices).Contains(added)) continue;
            var list = MenuItems.Choices(split).ToList();
            list.Insert(list.IndexOf(after) + 1, added);
            foreach (var m in keys) { var at = m.IndexOf(split); if (at >= 0) m[at] = MenuItems.Split(list); }
        }
        var result = new List<string>();
        for (var i = 0; i < keys.Count; i++)
        {
            if (keys[i].Count == 0) continue;
            result.Add(looks[i].Item2 && keys[i].Count > 1 ? MenuItems.Group(keys[i], looks[i].Item1) : keys[i][0]);
        }
        return this with { Display = display with { Menu = result.ToArray(), MenuReadyDropdowns = true } };
    }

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
    PanelState[]? Tabs = null, int ActiveTab = 0, bool Pinned = false);

// Where a panel's tabs go. Center puts them against the splitter, written up and down.
internal enum TabPlacement { Top, Bottom, Center }

// How the right-click menu's lines of buttons show each command.
internal enum ButtonLook { Labels, Icons, Both }

internal enum SortColumn { Name, Size, Type, Modified, Folder }

// Null start folders mean "where it was last time"; a folder that's gone falls back to the user's home folder.
internal sealed record StartupSettings(bool RememberFolders = true, string? LeftFolder = null, string? RightFolder = null);

// SizeFormat Short is "1.23 MB", Exact is every byte. Outlines or Windows' icons is the theme's choice (Line icons).
internal sealed record DisplaySettings(bool ShowHidden = false, bool ShowSystem = false, bool FoldersFirst = true,
    bool ExactSizes = false, bool ClearFilterOnFolderChange = true,
    bool AutoRefresh = true, string[]? Toolbar = null, string[]? Menu = null, TabPlacement Tabs = TabPlacement.Top,
    int ConfirmTabsOver = 10, Density Density = Density.Comfortable,
    // Columns turned off from the header's right-click menu: in folders, and in search results (null: Type).
    // MenuButtons is the look of a menu group that hasn't one of its own; it was once set for all of them in Settings.
    // MenuDropdowns: the menu has had Copy, Move and Delete turned into dropdowns once (AddMenuDropdowns).
    // PickByName: only the name picks a row; clicks beside it are about the folder, as on blank space (like Directory Opus).
    string[]? HiddenColumns = null, string[]? HiddenResultColumns = null, ButtonLook MenuButtons = ButtonLook.Both, bool MenuDropdowns = false,
    bool PickByName = true,
    // PinnedOpenWindows: a pinned tab sends other folders to a new window instead of a new tab.
    bool PinnedOpenWindows = false,
    // MenuPinTab: Pin tab has been added once to a menu customized before it existed (AddMenuPinTab).
    bool MenuPinTab = false,
    // MenuReadyDropdowns: a customized menu has had its loose items folded into the ready-made dropdowns once (AddMenuReadyDropdowns).
    bool MenuReadyDropdowns = false,
    // HoverPreview: resting the mouse on a file shows Windows' thumbnail of it.
    bool HoverPreview = true);

internal sealed record OperationSettings(bool ConfirmDelete = true, bool UseRecycleBin = true, bool ConfirmCopyMove = false,
    ConflictMode Conflicts = ConflictMode.Ask);

// OpenAsFolders browses archives inside the panel; otherwise Enter opens them with their Windows app.
internal sealed record ArchiveSettings(bool OpenAsFolders = true, ArchiveFormat Format = ArchiveFormat.Zip, int Level = 6,
    ZipEncryption Encryption = ZipEncryption.Aes256, bool RememberPasswords = true);

// Ctrl+F. Excluded null means the defaults; text is only looked for in files up to MaxTextMB.
// EverythingInstance: null for whichever Everything is running, "" for the main one, or an -instance name.
internal sealed record SearchSettings(string[]? Excluded = null, int MaxTextMB = 50, bool UseEverything = true,
    string? EverythingInstance = null)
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
