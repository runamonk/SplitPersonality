using System.Text.RegularExpressions;
using Avalonia.Input;
using InputKey = Avalonia.Input.Key;
using Avalonia.Media.Imaging;

namespace SplitPersonality;

// A program the user runs from a toolbar button, the right-click menu or its shortcut. Label is the button's text;
// empty shows only the icon. Shortcut is a key gesture ("F4", "Ctrl+Shift+E"); one a built-in command has, it takes over.
// IconFile null shows the program's own icon; otherwise an exe or dll (with IconIndex) or an image, which is a copy
// kept with the settings (see CommandIcons). RunAsAdmin asks Windows to elevate it every time.
internal sealed record CustomCommand(string Id, string Name, string Command, string? Label = null, string? Description = null,
    string? Shortcut = null, string? IconFile = null, int IconIndex = 0, bool RunAsAdmin = false);

// What the codes stand for when a command runs. Null when there's nothing on disk to point at.
internal sealed record CommandContext(string? Folder, string? OtherFolder, string? File, IReadOnlyList<string> Files, string? OtherFile = null,
    Core.SearchHit? Hit = null);

internal static partial class CustomCommands
{
    public const string KeyPrefix = "Command:";

    public static string Key(CustomCommand command) => KeyPrefix + command.Id;

    public static CustomCommand? Find(string key, IEnumerable<CustomCommand>? commands) =>
        key.StartsWith(KeyPrefix) ? commands?.FirstOrDefault(c => KeyPrefix + c.Id == key) : null;

    public static string NewId() => Guid.NewGuid().ToString("N")[..8];

    // Every code, grouped for the command box's right-click menu. Directory Opus's {sourcepath}, {destpath}
    // and {filepath} work too, so its commands paste straight in; they're left out here to keep the menu short.
    public static readonly (string Group, (string Code, string About)[] Codes)[] Codes =
    [
        ("This panel", [("{folder}", "Its folder"), ("{foldername}", "Its folder's name")]),
        ("Under the cursor", [("{file}", "Its full path"), ("{name}", "Its name"), ("{basename}", "Its name without the extension"),
            ("{ext}", "Its extension, without the dot"), ("{row}", "Current matching line, otherwise 1"),
            ("{column}", "Current matching column, otherwise 1")]),
        ("Everything picked", [("{files}", "Their full paths"), ("{names}", "Their names")]),
        ("Once per picked item", [("{eachfile}", "Runs the command for each one in turn, with its full path; {name} and the rest follow it")]),
        ("The other panel", [("{other}", "Its folder"), ("{otherfile}", "The full path under its cursor")]),
        ("Windows folders", [("%USERPROFILE%", "Your home folder"), ("%APPDATA%", "Roaming app data"),
            ("%LOCALAPPDATA%", "Local app data"), ("%PROGRAMFILES%", "Program Files"), ("%TEMP%", "Temp")])
    ];

    public const string Help = "Right-click the command to put in a code: the folder, the file under the cursor, everything picked, the other panel. " +
        "Paths with spaces get quotes. Directory Opus's {sourcepath}, {destpath} and {filepath} work too. " +
        "Run from blank space or a tab's menu, the file codes stand for the folder itself. Hold Shift when clicking to run it as administrator.";

    // Fills in the codes. Line is null when a code has nothing to stand for here, and Missing says what was needed.
    public static (string? Line, string? Missing) Expand(string command, CommandContext context)
    {
        string? missing = null;
        var input = Environment.ExpandEnvironmentVariables(command);
        var line = Code().Replace(input, match =>
        {
            var end = match.Index + match.Length;
            var quoted = match.Index > 0 && input[match.Index - 1] == '"' && end < input.Length && input[end] == '"';
            string Value(string? value, string need)
            {
                if (value == null) missing ??= need;
                return value == null ? "" : quoted ? EndSlash(value) : Quote(value);
            }
            return match.Groups[1].Value.ToLowerInvariant() switch
            {
                "folder" or "sourcepath" => Value(context.Folder, "a folder on disk"),
                "other" or "destpath" => Value(context.OtherFolder, "a folder on disk in the other panel"),
                "file" or "filepath" => Value(context.File, "a file under the cursor"),
                "row" or "line" => (context.Hit?.Row ?? 1).ToString(),
                "column" => (context.Hit?.Column ?? 1).ToString(),
                "eachfile" => Value(context.File, "something picked"),
                "foldername" => Value(context.Folder == null ? null : NameOf(context.Folder), "a folder on disk"),
                "name" => Value(context.File == null ? null : NameOf(context.File), "a file under the cursor"),
                "basename" => Value(context.File == null ? null : Path.GetFileNameWithoutExtension(NameOf(context.File)), "a file under the cursor"),
                "ext" => Value(context.File == null ? null : Path.GetExtension(NameOf(context.File)).TrimStart('.'), "a file under the cursor"),
                "files" => context.Files.Count == 0 ? Value(null, "something picked") : string.Join(" ", context.Files.Select(Quote)),
                "names" => context.Files.Count == 0 ? Value(null, "something picked") : string.Join(" ", context.Files.Select(f => Quote(NameOf(f)))),
                "otherfile" => Value(context.OtherFile, "a file under the cursor in the other panel"),
                _ => match.Value
            };
        });
        return missing == null ? (line, null) : (null, missing);
    }

    // A drive's name is the drive itself.
    private static string NameOf(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

    // Quotes only when needed. A trailing backslash would escape the closing quote, so it's doubled.
    private static string Quote(string value) =>
        value.Length > 0 && !value.Any(c => c is ' ' or '\t' or '&' or '(' or ')') ? value : $"\"{EndSlash(value)}\"";

    private static string EndSlash(string value) => value.EndsWith('\\') ? value + "\\" : value;

    // The program the command starts, for its icon. Null when it can't be found.
    public static string? Program(string command)
    {
        var (file, _) = MainWindow.SplitCommand(Environment.ExpandEnvironmentVariables(command));
        if (file.Length == 0) return null;
        if (Path.IsPathRooted(file)) return File.Exists(file) ? file : null;
        return MainWindow.FindOnPath(file) ?? (Path.HasExtension(file) ? null : MainWindow.FindOnPath(file + ".exe"));
    }

    public static Bitmap? Icon(CustomCommand command, int size = 16) => CommandIcons.Get(command, size);

    // A function key, with or without modifiers, or anything with Ctrl or Alt. A plain letter would take
    // the key away from typing to jump to a name. Null when it's fine.
    public static string? ShortcutProblem(KeyGesture gesture)
    {
        if (gesture.Key is InputKey.None or InputKey.LeftCtrl or InputKey.RightCtrl or InputKey.LeftShift or InputKey.RightShift
            or InputKey.LeftAlt or InputKey.RightAlt or InputKey.LWin or InputKey.RWin)
            return "Hold the modifiers and press a key with them.";
        if (gesture.Key is >= InputKey.F1 and <= InputKey.F24) return null;
        return gesture.KeyModifiers.HasFlag(KeyModifiers.Control) || gesture.KeyModifiers.HasFlag(KeyModifiers.Alt)
            ? null : "Use a function key (F1–F12), or add Ctrl or Alt.";
    }

    public static KeyGesture? Gesture(CustomCommand command) => ParseKeys(command.Shortcut);

    // Shortcuts are read and shown one way everywhere: "Del", "Enter", "Backspace", "Ctrl+,", "Alt+Left".
    // Avalonia's own names ("Return", "OemComma") are still read, as older settings hold them.
    private static readonly Dictionary<string, InputKey> KeyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Del"] = InputKey.Delete, ["Ins"] = InputKey.Insert, ["Esc"] = InputKey.Escape, ["PgUp"] = InputKey.PageUp,
        ["PgDn"] = InputKey.PageDown, ["Backspace"] = InputKey.Back, [","] = InputKey.OemComma, ["="] = InputKey.OemPlus,
        ["-"] = InputKey.OemMinus, ["."] = InputKey.OemPeriod, ["/"] = InputKey.OemQuestion, ["\\"] = InputKey.OemPipe,
        ["*"] = InputKey.Multiply, [";"] = InputKey.OemSemicolon, ["'"] = InputKey.OemQuotes, ["["] = InputKey.OemOpenBrackets,
        ["]"] = InputKey.OemCloseBrackets, ["`"] = InputKey.OemTilde,
    };

    public static KeyGesture? ParseKeys(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Split('+');
        var name = parts[^1].Trim();
        if (name.Length == 0) return null;
        InputKey key;
        if (KeyNames.TryGetValue(name, out var known)) key = known;
        else if (name.Length == 1 && char.IsDigit(name[0])) key = InputKey.D0 + (name[0] - '0');
        else if (!Enum.TryParse(name, ignoreCase: true, out key) || int.TryParse(name, out _)) return null;
        var modifiers = KeyModifiers.None;
        foreach (var part in parts[..^1])
            modifiers |= part.Trim().ToLowerInvariant() switch
            {
                "ctrl" or "control" => KeyModifiers.Control,
                "shift" => KeyModifiers.Shift,
                "alt" => KeyModifiers.Alt,
                "win" or "meta" or "cmd" => KeyModifiers.Meta,
                _ => (KeyModifiers)(-1),
            };
        return modifiers == (KeyModifiers)(-1) ? null : new KeyGesture(key, modifiers);
    }

    public static string KeyText(KeyGesture gesture)
    {
        var name = gesture.Key switch
        {
            InputKey.Enter => "Enter",
            InputKey.Delete => "Del",
            InputKey.Insert => "Ins",
            InputKey.Escape => "Esc",
            InputKey.PageUp => "PgUp",
            InputKey.PageDown => "PgDn",
            InputKey.Back => "Backspace",
            InputKey.OemComma => ",",
            InputKey.OemPlus => "=",
            InputKey.OemMinus => "-",
            InputKey.OemPeriod => ".",
            InputKey.OemQuestion => "/",
            InputKey.OemPipe => "\\",
            InputKey.Multiply => "*",
            InputKey.OemSemicolon => ";",
            InputKey.OemQuotes => "'",
            InputKey.OemOpenBrackets => "[",
            InputKey.OemCloseBrackets => "]",
            InputKey.OemTilde => "`",
            >= InputKey.D0 and <= InputKey.D9 => ((char)('0' + (gesture.Key - InputKey.D0))).ToString(),
            >= InputKey.NumPad0 and <= InputKey.NumPad9 => "Num " + (gesture.Key - InputKey.NumPad0),
            _ => gesture.Key.ToString(),
        };
        var m = gesture.KeyModifiers;
        return (m.HasFlag(KeyModifiers.Control) ? "Ctrl+" : "") + (m.HasFlag(KeyModifiers.Shift) ? "Shift+" : "")
            + (m.HasFlag(KeyModifiers.Alt) ? "Alt+" : "") + (m.HasFlag(KeyModifiers.Meta) ? "Win+" : "") + name;
    }

    public static string KeyText(string text) => ParseKeys(text) is { } gesture ? KeyText(gesture) : text;

    // {eachfile} makes the command run once per picked item.
    public static bool RunsForEach(string command) => EachCode().IsMatch(Environment.ExpandEnvironmentVariables(command));

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Code();

    [GeneratedRegex(@"\{eachfile\}", RegexOptions.IgnoreCase)]
    private static partial Regex EachCode();
}
