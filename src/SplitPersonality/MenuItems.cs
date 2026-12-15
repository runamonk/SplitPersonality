namespace SplitPersonality;

// What the right-click menu can hold: any command, the user's own commands, separators and lines of buttons.
// Each shows only when it makes sense for what's picked.
internal static class MenuItems
{
    // A line of buttons in the menu is one entry: "Group:" and its items' keys joined by "|". One with a look of its own
    // has it in brackets, "Group[Icons]:Copy|Cut"; without one it shows icons and labels.
    public const string GroupPrefix = "Group:";
    private const string LookedPrefix = "Group[";
    public const int MaxButtons = 5;
    public const string Separator = "Separator";

    // Every built-in choice, in the list's order.
    public static IEnumerable<string> All => MainWindow.Commands.Select(c => c.Key).Append(Separator).Concat(ReadySplits);

    public static string Group(IEnumerable<string> keys, ButtonLook? look = null) =>
        (look is { } own ? $"{LookedPrefix}{own}]:" : GroupPrefix) + string.Join("|", keys);
    // Only a whole header counts: "Group[Icons" with no "]:" is a name like any other, and dropped as unknown.
    public static bool IsGroup(string key) => key.StartsWith(GroupPrefix) || key.StartsWith(LookedPrefix) && key.IndexOf("]:", StringComparison.Ordinal) > 0;
    // The first colon ends the prefix; the keys after it can hold colons of their own ("Command:bash").
    public static string[] Members(string key) => IsGroup(key) ? key[(key.IndexOf(':') + 1)..].Split('|', StringSplitOptions.RemoveEmptyEntries) : [key];
    public static ButtonLook? LookOf(string key) =>
        IsGroup(key) && key.StartsWith(LookedPrefix) && key[LookedPrefix.Length..key.IndexOf("]:", StringComparison.Ordinal)] is var name
            && Enum.GetNames<ButtonLook>().Contains(name) ? Enum.Parse<ButtonLook>(name) : null;

    // A button with a dropdown: "Split:" and its choices' keys joined by "+". The first is what the button does;
    // the arrow beside it lists them all. It works on the toolbar, in a line of buttons and on its own in the menu.
    public const string SplitPrefix = "Split:";
    public static bool IsSplit(string key) => key.StartsWith(SplitPrefix, StringComparison.Ordinal);
    public static string Split(IEnumerable<string> keys) => SplitPrefix + string.Join("+", keys);
    public static string[] Choices(string key) => IsSplit(key) ? key[SplitPrefix.Length..].Split('+', StringSplitOptions.RemoveEmptyEntries) : [key];
    // Every command an entry holds, through its lines and dropdowns.
    public static IEnumerable<string> Leaves(string key) => Members(key).SelectMany(Choices);

    // Ready-made dropdowns, offered in Customize.
    public static readonly string[] ReadySplits =
    [
        Split(["CopyToOther", "CopyAs"]),
        Split(["MoveToOther", "MoveAs"]),
        Split(["NewFolder", "NewFile", "MoveToNewFolder", "NewArchive"]),
        Split(["Delete", "DeletePermanently"]),
        Split(["ExtractHere", "ExtractToOther", "MountImage", "UnmountImage"]),
        Split(["Properties", "WindowsProperties", "WindowsMenu"]),
        Split(["Open", "OpenWith", "RunPowerShell", "RunAsAdmin", "OpenInNewTab", "OpenInNewWindow", "OpenInOtherPanel"]),
        Split(["CopyPath", "CopyName"])
    ];

    // A dropdown's choices that are known and not used elsewhere. One left is a plain item; none is nothing.
    public static string? CleanSplit(string key, Func<string, string?> known, ISet<string>? used)
    {
        var choices = Choices(key).Select(known).OfType<string>().Where(k => k != Separator && !IsGroup(k) && !IsSplit(k) && (used == null || !used.Contains(k)))
            .Distinct().ToList();
        used?.UnionWith(choices);
        return choices.Count switch { 0 => null, 1 => choices[0], _ => Split(choices) };
    }

    // What the first version's "CopyMoveRename" item was.
    private static readonly string DefaultRow = Group(["CopyToOther", "MoveToOther", "Rename"]);

    // Short on purpose, but enough for most things without customizing; the rest can be added in Customize.
    // Only what can be used shows, so the extract line appears for archives and stays out of the way otherwise.
    public static readonly string[] DefaultKeys =
    [
        Group([Split(["CopyToOther", "CopyAs"]), Split(["MoveToOther", "MoveAs"]), "Rename", Split(["Delete", "DeletePermanently"])]),
        Split(["Open", "OpenWith", "RunPowerShell", "RunAsAdmin", "OpenInNewTab", "OpenInNewWindow", "OpenInOtherPanel"]),
        Split(["ExtractHere", "ExtractToOther", "MountImage", "UnmountImage"]), "Separator",
        "AddToArchive", "Separator",
        Split(["NewFolder", "NewFile", "MoveToNewFolder", "NewArchive"]), "PinTab", "Separator",
        Group(["Copy", Split(["CopyPath", "CopyName"]), "Cut", "Paste"]), "Separator",
        Split(["Properties", "WindowsProperties", "WindowsMenu"]), "Customize"
    ];

    // Like the toolbar: unknown names and deleted commands are dropped. Separators can repeat; nothing else can,
    // in a line of buttons or out of one. A line left with one item becomes that item.
    public static List<string> Parse(string[]? names, IReadOnlyList<CustomCommand>? commands)
    {
        var keys = new List<string>();
        var used = new HashSet<string>();
        string? Known(string name) =>
            MainWindow.Renamed(name) is var renamed && (renamed == Separator || MainWindow.FindCommand(renamed) != null || CustomCommands.Find(renamed, commands) != null) ? renamed : null;
        foreach (var raw in names ?? DefaultKeys)
        {
            // The first version had the Copy, Move and Rename line as an item of its own.
            var name = raw == "CopyMoveRename" ? DefaultRow : raw;
            if (IsGroup(name))
            {
                var members = new List<string>();
                foreach (var member in Members(name))
                {
                    if (members.Count == MaxButtons) break;
                    // A dropdown may hold a command that's also on its own; only singles can't repeat.
                    if (IsSplit(member)) { if (CleanSplit(member, Known, null) is { } split) members.Add(split); }
                    else if (Known(member) is { } key && key != Separator && used.Add(key)) members.Add(key);
                }
                if (members.Count > 1) keys.Add(Group(members, LookOf(name)));
                else keys.AddRange(members);
            }
            else if (IsSplit(name)) { if (CleanSplit(name, Known, null) is { } split) keys.Add(split); }
            else if (Known(name) is { } key && (key == Separator || used.Add(key))) keys.Add(key);
        }
        return keys;
    }

    // The text on a button in a line of buttons.
    public static string ButtonLabel(string key) => MainWindow.FindCommand(key) is { } command ? command.Button ?? command.Name.TrimEnd('…') : key;

    public static string Label(string key) => key == Separator ? "──────────" : MainWindow.FindCommand(key)?.Name ?? key;

    // "Copy to the other panel ▾  Copy as…": what it does, then what else the arrow offers.
    public static string SplitLabel(IReadOnlyList<string> names) => names[0] + " ▾  " + string.Join(", ", names.Skip(1));
}
