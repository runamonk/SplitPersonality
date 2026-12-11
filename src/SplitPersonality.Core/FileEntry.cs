namespace SplitPersonality.Core;

// One row in a panel: a drive, folder or file on disk, or something inside an archive.
// Path is what the row opens: a full path, or for archive rows the archive's path plus the entry ("C:\a.zip\docs\b.txt").
// Key is the entry's name inside the archive ("docs/b.txt"), null on disk. Size and Modified are null where unknown.
// Note is extra text for the Type column, such as a drive's kind. Free is a drive's free space. Snippet is a search's matching line.
public sealed record FileEntry(string Name, string Path, bool IsFolder, long? Size = null, DateTime? Modified = null,
    FileAttributes Attributes = 0, string? Key = null, bool IsDrive = false, bool IsEncrypted = false, string? Note = null, string? Snippet = null, long? Free = null)
{
    public bool IsHidden => (Attributes & FileAttributes.Hidden) != 0;
    public bool IsSystem => (Attributes & FileAttributes.System) != 0;

    public string Extension => IsFolder ? "" : System.IO.Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();
}
