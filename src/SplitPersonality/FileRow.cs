using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using SplitPersonality.Core;

namespace SplitPersonality;

// One row of a panel's list, with its text ready to show.
public sealed class FileRow : INotifyPropertyChanged
{
    internal FileRow(FileEntry entry, bool exactSizes, long? folderSize = null)
    {
        Entry = entry;
        _exactSizes = exactSizes;
        _folderSize = folderSize;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private long? _folderSize;
    private bool _caret;

    // Outlined: the file a click beside its name landed on, while nothing is picked.
    public bool Caret
    {
        get => _caret;
        internal set
        {
            if (_caret == value) return;
            _caret = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Caret)));
        }
    }
    private string? _working;

    // Shown in the Size column while the folder is being measured.
    internal string? Working
    {
        set
        {
            _working = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShortSizeLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Measuring)));
        }
    }
    // Shows the bar under the size while it's being worked out.
    public bool Measuring => _working != null;

    // A folder's size, once Calculate sizes has worked it out.
    internal long? FolderSize
    {
        get => _folderSize;
        set
        {
            _folderSize = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShortSizeLabel)));
        }
    }

    private readonly bool _exactSizes;
    private Bitmap? _icon;
    private bool _iconLooked;

    internal FileEntry Entry { get; }
    public bool IsFolder => Entry.IsFolder;
    public string Name => Entry.Name;
    public string SizeLabel => _working ?? ((Entry.IsFolder && !Entry.IsDrive ? _folderSize : Entry.Size) is not { } size ? ""
        : Entry.Free is { } free ? $"{SizeOf(free)} free of {SizeOf(size)}" : SizeOf(size));
    // What Size shows when the column is too narrow for SizeLabel: a drive's "2.45 TB / 3.64 TB".
    public string ShortSizeLabel => _working == null && Entry.Free is { } free && Entry.Size is { } size
        ? $"{SizeOf(free)} / {SizeOf(size)}" : SizeLabel;
    private string SizeOf(long size) => _exactSizes ? SizeText.Exact(size) : SizeText.Short(size);
    public string TypeLabel => Entry.Note ?? (Entry.IsFolder ? "Folder" : Entry.Extension.Length == 0 ? "File" : Entry.Extension.ToUpperInvariant());
    public string ModifiedLabel => Entry.Modified is not { } modified ? "" : modified.ToString("g");
    // For search results: where each one is, and the line that matched.
    public string FolderLabel => Path.GetDirectoryName(Entry.Path) ?? "";
    public string MatchLabel => Entry.Snippet ?? "";
    // Hidden things show faded, like Explorer.
    public double Opacity => Entry.IsHidden ? 0.55 : 1;
    public bool IsLocked => Entry.IsEncrypted;
    public string LockTip => "Needs a password";

    // Looked up the first time the row is drawn, so long folders don't wait for every icon.
    public Bitmap? Icon
    {
        get
        {
            if (_iconLooked || AppThemes.LineIcons) return _icon;
            _iconLooked = true;
            return _icon = IconCache.For(Entry);
        }
    }

    public bool ShowGlyph => Icon == null;
    // Outlines by kind, for themes with line icons and wherever Windows has no icon to give.
    public string Glyph => Entry.IsDrive ? "M 2,6 L 18,6 L 18,14 L 2,14 Z M 14,10 L 15,10"
        : Entry.IsFolder ? "M 2,4 L 8,4 L 10,6 L 18,6 L 18,16 L 2,16 Z"
        : Glyphs.ForExtension(Entry.Extension);
}

internal static class Glyphs
{
    private const string Page = "M 4,2 L 12,2 L 16,6 L 16,18 L 4,18 Z M 12,2 L 12,6 L 16,6";

    private static readonly (string Marks, string[] Extensions)[] Kinds =
    [
        // A window: programs and scripts that run.
        ("", ["exe", "msi", "bat", "cmd", "com", "ps1", "appx", "msix"]),
        // An arrow out of the page: shortcuts.
        (" M 7,15 L 12,10 M 9,10 L 12,10 L 12,13", ["lnk", "url", "appref-ms"]),
        // A zipper.
        (" M 9,3 L 9,4 M 9,6 L 9,7 M 9,9 L 9,10 M 8,12 L 10,12 L 10,15 L 8,15 Z", ["zip", "7z", "rar", "tar", "gz", "tgz", "bz2", "xz", "cab", "iso"]),
        // A hill and the sun.
        (" M 6,16 L 9,12 L 11,14.5 L 12.5,13 L 14,16 M 12.5,9 A 1,1 0 1 1 10.5,9 A 1,1 0 1 1 12.5,9",
            ["png", "jpg", "jpeg", "gif", "bmp", "webp", "svg", "ico", "tif", "tiff", "heic", "psd"]),
        // Two notes.
        (" M 9,15 A 1.4,1.4 0 1 1 6.2,15 A 1.4,1.4 0 1 1 9,15 M 9,15 L 9,9 L 13,8 L 13,13 M 13,13 A 1.4,1.4 0 1 1 10.2,13 A 1.4,1.4 0 1 1 13,13",
            ["mp3", "wav", "flac", "ogg", "m4a", "aac", "wma", "opus"]),
        // Play.
        (" M 8,9 L 13,12 L 8,15 Z", ["mp4", "mkv", "avi", "mov", "wmv", "webm", "m4v", "mpg", "mpeg"]),
        // Angle brackets.
        (" M 8,9 L 6,12 L 8,15 M 12,9 L 14,12 L 12,15",
            ["cs", "js", "ts", "jsx", "tsx", "py", "java", "c", "cpp", "h", "hpp", "go", "rs", "rb", "php", "html", "htm", "css", "scss",
             "json", "xml", "yaml", "yml", "toml", "sql", "sh", "axaml", "xaml", "csproj", "sln", "slnx", "props", "code-workspace"]),
        // Lines of text.
        (" M 7,9 L 13,9 M 7,12 L 13,12 M 7,15 L 11,15", ["txt", "md", "log", "csv", "ini", "cfg", "conf", "doc", "docx", "rtf", "pdf", "odt"]),
    ];

    private static readonly Dictionary<string, string> ByExtension = Kinds
        .SelectMany(k => k.Extensions.Select(e => (e, k.Marks.Length == 0 ? "M 2,4 L 18,4 L 18,16 L 2,16 Z M 2,7 L 18,7" : Page + k.Marks)))
        .ToDictionary(p => p.e, p => p.Item2, StringComparer.OrdinalIgnoreCase);

    public static string ForExtension(string extension) => ByExtension.GetValueOrDefault(extension, Page);
}

// Explorer's icons. Files share one per extension, found from the first such file; programs, shortcuts and
// icons have their own. Entries inside archives borrow the extension's icon once one has been seen on disk.
internal static class IconCache
{
    private const int Size = 32;
    private static readonly Dictionary<string, Bitmap?> ByExtension = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> OwnIcon = new(StringComparer.OrdinalIgnoreCase) { "exe", "lnk", "ico", "url", "appref-ms", "msc", "cpl", "scr" };

    public static Bitmap? For(FileEntry entry)
    {
        // Inside archives and on devices there's no file for Windows to ask about: use what disk files already showed.
        if (entry.Key != null || Devices.IsDevicePath(entry.Path))
            return entry.IsDrive ? null : ByExtension.GetValueOrDefault(entry.IsFolder ? "<folder>" : entry.Extension);
        if (entry.IsDrive) return ShellIcons.Get(entry.Path, Size);
        if (!entry.IsFolder && OwnIcon.Contains(entry.Extension)) return ShellIcons.Get(entry.Path, Size);
        var key = entry.IsFolder ? "<folder>" : entry.Extension;
        if (ByExtension.TryGetValue(key, out var icon)) return icon;
        return ByExtension[key] = ShellIcons.Get(entry.Path, Size);
    }
}

// Names in the order Explorer puts them: "file 2" before "file 10".
internal sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? a, string? b) => OperatingSystem.IsWindows()
        ? StrCmpLogicalW(a ?? "", b ?? "")
        : StringComparer.OrdinalIgnoreCase.Compare(a, b);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);
}
