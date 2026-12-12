namespace SplitPersonality;

// What a panel's toolbar can hold: any command, the user's own commands, and the folder box (Path),
// which stretches to fill the space and can't be taken off.
internal static class ToolbarItems
{
    public const string Path = "Path";

    public static readonly string[] DefaultKeys = ["Back", "Forward", "Up", "Root", "Drives", Path, "Refresh", "Swap", "NewTab"];

    // Every built-in choice, in the list's order.
    // The star button is gone: Locations lists the favorites too.
    public static IEnumerable<string> All => MainWindow.Commands.Select(c => c.Key).Where(k => k != "Favorites").Prepend(Path);

    // Names from the settings file, built-in buttons by key and custom commands by key.
    // Ones this version doesn't know, and commands that were deleted, are dropped.
    public static List<string> Parse(string[]? names, IReadOnlyList<CustomCommand>? commands)
    {
        var keys = (names ?? DefaultKeys)
            // The toolbar's sizes button always did every folder.
            .Select(n => n == "CalculateSizes" ? "CalculateAllSizes" : n == "Favorites" ? "Drives" : MainWindow.Renamed(n))
            .Where(n => n == Path || MainWindow.FindCommand(n) != null || CustomCommands.Find(n, commands) != null)
            .Distinct().ToList();
        if (!keys.Contains(Path)) keys.Add(Path);
        return keys;
    }

    public static string Label(string key) => key == Path ? "Folder box" : MainWindow.FindCommand(key)?.Name ?? key;

    public static string Tip(string key) => MainWindow.FindCommand(key) is not { } command ? Label(key)
        : command.Tip ?? command.Name.TrimEnd('…') + (command.Shortcut != null ? $" ({command.Shortcut})" : "");

    public static string Icon(string key) => MainWindow.FindCommand(key)?.Icon ?? "";
}
