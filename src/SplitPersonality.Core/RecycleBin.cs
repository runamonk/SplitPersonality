using System.Security.Principal;
using System.Text;

namespace SplitPersonality.Core;

// Putting things back from the Recycle Bin. Each drive keeps the user's deleted items in
// \$Recycle.Bin\<their SID>: a $R file holding the item and a $I file beside it saying where it came from.
public static class RecycleBin
{
    // The bin entry ($I file) for the one thing deleted from this path at or after since, or null. Looked up straight
    // after a delete, so Undo puts back that one and not something deleted from the same path later. Two or more
    // means something else deleted from there meanwhile, and which is which can't be told, so it's null then too.
    public static string? Find(string path, DateTime sinceUtc)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var root = Path.GetPathRoot(path);
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (string.IsNullOrEmpty(root) || sid == null) return null;
        var bin = Path.Combine(root, "$Recycle.Bin", sid);
        if (!Directory.Exists(bin)) return null;
        string? found = null;
        try
        {
            foreach (var info in Directory.EnumerateFiles(bin, "$I*"))
            {
                if (Read(info) is not { } entry || !PathRules.AreEqual(entry.Original, path) || entry.DeletedUtc < sinceUtc) continue;
                if (found != null) return null;
                found = info;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        return found;
    }

    // Find for many at once: each drive's bin is read once, not once per path, and entries written before
    // sinceUtc aren't even opened. Only paths with exactly one match are in the answer.
    public static Dictionary<string, string> FindAll(IEnumerable<string> paths, DateTime sinceUtc)
    {
        var found = new Dictionary<string, string>(PathRules.Comparer);
        if (!OperatingSystem.IsWindows()) return found;
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (sid == null) return found;
        foreach (var drive in paths.GroupBy(p => Path.GetPathRoot(p) ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var bin = Path.Combine(drive.Key, "$Recycle.Bin", sid);
            if (drive.Key.Length == 0 || !Directory.Exists(bin)) continue;
            var wanted = drive.ToHashSet(PathRules.Comparer);
            var matches = new Dictionary<string, string?>(PathRules.Comparer);
            try
            {
                foreach (var info in new DirectoryInfo(bin).EnumerateFiles("$I*"))
                {
                    if (info.LastWriteTimeUtc < sinceUtc || Read(info.FullName) is not { } entry || entry.DeletedUtc < sinceUtc || !wanted.Contains(entry.Original)) continue;
                    // Two entries for one path can't be told apart, so neither is used.
                    matches[entry.Original] = matches.ContainsKey(entry.Original) ? null : info.FullName;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var (path, info) in matches) if (info != null) found[path] = info;
        }
        return found;
    }

    // Puts back the entry Find gave. False when it's gone from the bin. Throws IOException when something is
    // in the way, or it can't be moved back.
    public static bool Restore(string path, string info)
    {
        if (Read(info) is not { } entry || !PathRules.AreEqual(entry.Original, path)) return false;
        var data = Path.Combine(Path.GetDirectoryName(info)!, "$R" + Path.GetFileName(info)[2..]);
        if (!File.Exists(data) && !Directory.Exists(data)) return false;
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException($"Something called {Path.GetFileName(path)} is already there.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (Directory.Exists(data)) Directory.Move(data, path);
        else File.Move(data, path);
        File.Delete(info);
        return true;
    }

    // Version 1 (Vista to 8) holds a fixed 260-character path; version 2 (10 on) gives its length.
    private static (string Original, DateTime DeletedUtc)? Read(string info)
    {
        try
        {
            var bytes = File.ReadAllBytes(info);
            if (bytes.Length < 24) return null;
            var version = BitConverter.ToInt64(bytes, 0);
            var deleted = DateTime.FromFileTimeUtc(BitConverter.ToInt64(bytes, 16));
            string original;
            if (version == 1 && bytes.Length >= 24 + 520) original = Encoding.Unicode.GetString(bytes, 24, 520);
            else if (version == 2 && bytes.Length >= 28)
            {
                var chars = BitConverter.ToInt32(bytes, 24);
                if (chars <= 0 || 28 + chars * 2 > bytes.Length) return null;
                original = Encoding.Unicode.GetString(bytes, 28, chars * 2);
            }
            else return null;
            return (original.TrimEnd('\0'), deleted);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}
