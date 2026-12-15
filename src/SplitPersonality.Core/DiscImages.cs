using DiscUtils;
using DiscUtils.Iso9660;
using DiscUtils.Udf;

namespace SplitPersonality.Core;

// ISO images read like an archive: UDF when the image has it (Windows' own images keep their files there), else ISO 9660
// with its long Joliet names. They can only be read; an image can't be changed in place.
public static partial class Archives
{
    private static DiscFileSystem OpenDisc(Stream image) => UdfReader.Detect(image) ? new UdfReader(image) : new CDReader(image, joliet: true);

    private static List<ArchiveItem> ReadDisc(string path, CancellationToken token)
    {
        var items = new List<ArchiveItem>();
        using var image = File.OpenRead(path);
        using var disc = OpenDisc(image);
        var plain = disc is CDReader;
        var folders = new Stack<string>([""]);
        while (folders.Count > 0)
        {
            var folder = folders.Pop();
            foreach (var sub in disc.GetDirectories(folder))
            {
                token.ThrowIfCancellationRequested();
                if (DiscKey(sub, plain) is not { Length: > 0 } key) continue;
                items.Add(new ArchiveItem(key, sub, true, 0, DiscTime(disc, sub), false));
                folders.Push(sub);
            }
            foreach (var file in disc.GetFiles(folder))
            {
                token.ThrowIfCancellationRequested();
                if (DiscKey(file, plain) is { Length: > 0 } key)
                    items.Add(new ArchiveItem(key, file, false, disc.GetFileLength(file), DiscTime(disc, file), false));
            }
        }
        return items;
    }

    // Files are opened by the name the image gave them; what's still wanted afterwards has gone from it.
    private static void ExtractDisc(string path, Dictionary<(string Raw, int Occurrence), ArchiveItem> wanted, Action<ArchiveItem, Func<Stream>> write, CancellationToken token)
    {
        using var image = File.OpenRead(path);
        using var disc = OpenDisc(image);
        foreach (var (key, item) in wanted.ToList())
        {
            token.ThrowIfCancellationRequested();
            if (!disc.FileExists(key.Raw)) continue;
            wanted.Remove(key);
            write(item, () => disc.OpenFile(key.Raw, FileMode.Open, FileAccess.Read));
        }
        if (wanted.Count > 0) throw new IOException($"{wanted.Values.First().Key} is no longer in the image.");
    }

    // Plain ISO 9660 can end a name with its version (";1") and a bare dot; neither is part of the name.
    // UDF names are kept as they are.
    private static string DiscKey(string raw, bool plain)
    {
        var key = Clean(raw);
        if (!plain) return key;
        var version = key.LastIndexOf(';');
        if (version > key.LastIndexOf('/') && version < key.Length - 1 && key[(version + 1)..].All(char.IsAsciiDigit)) key = key[..version];
        return key.EndsWith('.') && !key.EndsWith("..") ? key[..^1] : key;
    }

    private static DateTime? DiscTime(DiscFileSystem disc, string path)
    {
        try { return disc.GetLastWriteTimeUtc(path).ToLocalTime(); }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return null; }
    }
}
