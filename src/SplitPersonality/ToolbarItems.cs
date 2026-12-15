namespace SplitPersonality;

// What a panel's toolbar can hold: any command, the user's own commands, and the folder box (Path),
// which stretches to fill the space and can't be taken off.
internal static class ToolbarItems
{
    public const string Path = "Path";

    public static readonly string[] DefaultKeys = ["Back", "Forward", "Up", "Root", "Drives", Path, "Refresh", "Swap", "NewTab"];

    // Every built-in choice, in the list's order.
    // The star button is gone: Locations lists the favorites too.
    public static IEnumerable<string> All => MainWindow.Commands.Select(c => c.Key).Where(k => k != "Favorites").Prepend(Path).Concat(MenuItems.ReadySplits);

    // Names from the settings file, built-in buttons by key and custom commands by key.
    // Ones this version doesn't know, and commands that were deleted, are dropped.
    public static List<string> Parse(string[]? names, IReadOnlyList<CustomCommand>? commands)
    {
        // The toolbar's sizes button always did every folder.
        string Rename(string n) => n == "CalculateSizes" ? "CalculateAllSizes" : n == "Favorites" ? "Drives" : MainWindow.Renamed(n);
        string? Known(string n) => Rename(n) is var k && (k == Path || MainWindow.FindCommand(k) != null || CustomCommands.Find(k, commands) != null) ? k : null;
        var used = new HashSet<string>();
        var keys = new List<string>();
        foreach (var name in names ?? DefaultKeys)
        {
            // The folder box can't go in a dropdown.
            if (MenuItems.IsSplit(name)) { if (MenuItems.CleanSplit(name, k => Known(k) is { } known && known != Path ? known : null, null) is { } split) keys.Add(split); }
            else if (Known(name) is { } key && used.Add(key)) keys.Add(key);
        }
        if (!keys.Contains(Path)) keys.Add(Path);
        return keys;
    }

    public static string Label(string key) => key == Path ? "Folder box" : MainWindow.FindCommand(key)?.Name ?? key;

    // Built-in and the user's own commands, for dropdowns.
    public static string Name(string key, IReadOnlyList<CustomCommand>? commands) => CustomCommands.Find(key, commands)?.Name ?? Label(key);

    public static string Tip(string key) => MainWindow.FindCommand(key) is not { } command ? Label(key)
        : command.Tip ?? command.Name.TrimEnd('…') + (command.Shortcut != null ? $" ({CustomCommands.KeyText(command.Shortcut)})" : "");

    public static string Icon(string key) => MainWindow.FindCommand(key)?.Icon ?? "";
}
