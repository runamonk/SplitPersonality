namespace SplitPersonality.Core;

public enum LocationKind { Computer, Folder, Archive, Device, Search }

// Where a panel is. Archives read like folders: "C:\Downloads\photos.zip\2024\june" is the june folder inside photos.zip.
// Inner is the folder inside the archive with / between names, "" at its top.
// On a device, Path is the shell's name for the folder; Name is what people see, and Parent is how it was reached,
// since a device folder's parent can't be worked out from its path.
// A search's results are a place too: Path is the folder searched, and Search holds what was found.
// An archive inside an archive is browsed from a copy: ArchivePath is the copy, Name its name, Parent where it was opened.
public sealed record Location(LocationKind Kind, string Path, string? ArchivePath = null, string Inner = "", string? Name = null, Location? Parent = null,
    SearchRun? Search = null)
{
    public static readonly Location Computer = new(LocationKind.Computer, "");

    // The text shown in the path box: "fenix 8 Pro\Internal Storage\GARMIN" on a device.
    public string Display => Kind switch
    {
        LocationKind.Computer => "Computer",
        LocationKind.Search => $"Search: {Name} in {Path}",
        LocationKind.Device => Parent?.Kind == LocationKind.Device ? Parent.Display + "\\" + Name : Name ?? Path,
        LocationKind.Archive when Parent != null => Parent.Display.TrimEnd('\\') + "\\" + Name + (Inner.Length > 0 ? "\\" + Inner.Replace('/', '\\') : ""),
        _ => Path
    };

    // Null when nothing is there: no such folder, and no archive along the way.
    public static Location? Parse(string? text)
    {
        var trimmed = (text ?? "").Trim().Trim('"');
        if (trimmed.Length == 0 || trimmed.Equals("Computer", StringComparison.OrdinalIgnoreCase)) return Computer;
        string full;
        try { full = PathRules.Normalize(trimmed); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (Directory.Exists(full) || PathRules.IsServer(full)) return new Location(LocationKind.Folder, full);
        // Walk up until an archive file turns up; the rest is the folder inside it.
        for (var candidate = full; candidate != null; candidate = System.IO.Path.GetDirectoryName(candidate))
        {
            if (Directory.Exists(candidate)) return null;
            if (File.Exists(candidate))
            {
                if (!ArchiveFormats.IsArchive(candidate)) return null;
                var inner = full.Length > candidate.Length ? full[(candidate.Length + 1)..].Replace('\\', '/').Trim('/') : "";
                return InArchive(candidate, inner);
            }
        }
        return null;
    }

    public static Location Folder(string path) => new(LocationKind.Folder, PathRules.Normalize(path));

    public static Location Searching(SearchRun run) => new(LocationKind.Search, run.Query.Root, Name: run.Query.Describe(), Search: run);

    public static Location OnDevice(string path, string name, Location parent) => new(LocationKind.Device, path, Name: name, Parent: parent);

    // The device itself, from anywhere on it.
    public Location? DeviceRoot => Kind != LocationKind.Device ? null : Parent?.Kind == LocationKind.Device ? Parent.DeviceRoot : this;

    public static Location InArchive(string archive, string inner = "")
    {
        inner = inner.Replace('\\', '/').Trim('/');
        return new Location(LocationKind.Archive, inner.Length == 0 ? archive : System.IO.Path.Combine(archive, inner.Replace('/', '\\')), archive, inner);
    }

    // Another folder in the same archive, keeping how a nested one was reached.
    public Location Inside(string inner) => InArchive(ArchivePath!, inner) with { Name = Name, Parent = Parent };

    // One level up, and the name to select there so the cursor lands where it came from.
    // Null at Computer, which has nothing above it.
    public (Location Location, string? Select)? Up()
    {
        switch (Kind)
        {
            case LocationKind.Archive when Inner.Length > 0:
                var cut = Inner.LastIndexOf('/');
                return (Inside(cut < 0 ? "" : Inner[..cut]), cut < 0 ? Inner : Inner[(cut + 1)..]);
            case LocationKind.Archive when Parent != null:
                return (Parent, Name);
            case LocationKind.Archive:
                return (Folder(System.IO.Path.GetDirectoryName(ArchivePath!)!), System.IO.Path.GetFileName(ArchivePath!));
            case LocationKind.Folder:
                var parent = System.IO.Path.GetDirectoryName(Path);
                if (parent != null) return (Folder(parent), System.IO.Path.GetFileName(Path));
                // A share's parent is its server's list of shares; a drive's or server's is the list of drives.
                if (Path.StartsWith(@"\\", StringComparison.Ordinal) && !PathRules.IsServer(Path))
                {
                    var share = Path.TrimEnd('\\');
                    var slash = share.LastIndexOf('\\');
                    return (Folder(share[..slash]), share[(slash + 1)..]);
                }
                return (Computer, Path);
            case LocationKind.Device:
                return (Parent ?? Computer, Name);
            case LocationKind.Search:
                return (Folder(Path), null);
            default:
                return null;
        }
    }

    // The real folder on disk this location is in: itself, the archive's folder, or null for Computer.
    public string? DiskFolder => Kind switch
    {
        LocationKind.Folder => Path,
        LocationKind.Archive => Parent?.DiskFolder ?? System.IO.Path.GetDirectoryName(ArchivePath),
        _ => null
    };
}
