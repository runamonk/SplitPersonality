namespace SplitPersonality;

// What the right-click menu can hold: any command, the user's own commands, separators and lines of buttons.
// Each shows only when it makes sense for what's picked.
internal static class MenuItems
{
    // A line of buttons in the menu is one entry: "Group:" and its items' keys joined by "|".
    public const string GroupPrefix = "Group:";
    public const int MaxButtons = 5;
    public const string Separator = "Separator";

    // Every built-in choice, in the list's order.
    public static IEnumerable<string> All => MainWindow.Commands.Select(c => c.Key).Append(Separator);

    public static string Group(IEnumerable<string> keys) => GroupPrefix + string.Join("|", keys);
    public static bool IsGroup(string key) => key.StartsWith(GroupPrefix);
    public static string[] Members(string key) => IsGroup(key) ? key[GroupPrefix.Length..].Split('|', StringSplitOptions.RemoveEmptyEntries) : [key];

    private static readonly string DefaultRow = Group(["CopyToOther", "MoveToOther", "Rename"]);

    // Short on purpose; everything else can be added in Settings > Menu.
    public static readonly string[] DefaultKeys =
    [
        "CopyPath", "NewTab", "Separator",
        "Copy", "Cut", "Paste", "Separator",
        DefaultRow, "Separator",
        "Properties", "Separator",
        "Customize"
    ];

    // Like the toolbar: unknown names and deleted commands are dropped. Separators can repeat; nothing else can,
    // in a line of buttons or out of one. A line left with one item becomes that item.
    public static List<string> Parse(string[]? names, IReadOnlyList<CustomCommand>? commands)
    {
        var keys = new List<string>();
        var used = new HashSet<string>();
        string? Known(string name) =>
            name == Separator || MainWindow.FindCommand(name) != null || CustomCommands.Find(name, commands) != null ? name : null;
        foreach (var raw in names ?? DefaultKeys)
        {
            // The first version had the Copy, Move and Rename line as an item of its own.
            var name = raw == "CopyMoveRename" ? DefaultRow : raw;
            if (IsGroup(name))
            {
                var members = Members(name).Select(Known).OfType<string>()
                    .Where(k => k != Separator && !used.Contains(k)).Distinct().Take(MaxButtons).ToList();
                used.UnionWith(members);
                if (members.Count > 1) keys.Add(Group(members));
                else keys.AddRange(members);
            }
            else if (Known(name) is { } key && (key == Separator || used.Add(key))) keys.Add(key);
        }
        return keys;
    }

    // The text on a button in a line of buttons.
    public static string ButtonLabel(string key) => MainWindow.FindCommand(key) is { } command ? command.Button ?? command.Name.TrimEnd('…') : key;

    public static string Label(string key) => key == Separator ? "──────────" : MainWindow.FindCommand(key)?.Name ?? key;
}
