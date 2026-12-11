using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using SplitPersonality.Core;

namespace SplitPersonality;

// One row of a panel's list, with its text ready to show.
public sealed class FileRow : INotifyPropertyChanged
{
    internal FileRow(FileEntry entry, bool exactSizes, bool icons, long? folderSize = null)
    {
        Entry = entry;
        _exactSizes = exactSizes;
        _icons = icons;
        _folderSize = folderSize;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private long? _folderSize;
    private string? _working;

    // Shown in the Size column while the folder is being measured.
    internal string? Working
    {
        set
        {
            _working = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeLabel)));
        }
    }

    // A folder's size, once Calculate sizes has worked it out.
    internal long? FolderSize
    {
        get => _folderSize;
        set
        {
            _folderSize = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeLabel)));
        }
    }

    private readonly bool _exactSizes, _icons;
    private Bitmap? _icon;
    private bool _iconLooked;

    internal FileEntry Entry { get; }
    public bool IsFolder => Entry.IsFolder;
    public string Name => Entry.Name;
    public string SizeLabel => _working ?? ((Entry.IsFolder && !Entry.IsDrive ? _folderSize : Entry.Size) is not { } size ? ""
        : _exactSizes ? SizeText.Exact(size) : SizeText.Short(size));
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
            if (!_icons || _iconLooked) return _icon;
            _iconLooked = true;
            return _icon = IconCache.For(Entry);
        }
    }

    public bool ShowGlyph => Icon == null;
    public string Glyph => Entry.IsDrive ? "M 2,6 L 18,6 L 18,14 L 2,14 Z M 14,10 L 15,10"
        : Entry.IsFolder ? "M 2,4 L 8,4 L 10,6 L 18,6 L 18,16 L 2,16 Z"
        : "M 4,2 L 12,2 L 16,6 L 16,18 L 4,18 Z M 12,2 L 12,6 L 16,6";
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
