using System.IO.Enumeration;

namespace SplitPersonality.Core;

public static class FolderSize
{
    // Every file under the folder, hidden ones too. Links and junctions aren't followed, so nothing counts twice
    // and a loop can't run forever. Folders it can't read are skipped. Null when cancelled: it stops quietly rather
    // than throwing, since the debugger breaks on exceptions leaving a background task even when they're caught.
    // Counted hears the running total now and then, for showing progress on big folders.
    // Folders, when given, gets the size of every folder underneath too, from the same pass.
    public static long? Measure(string path, CancellationToken cancel = default, Action<long>? counted = null, IDictionary<string, long>? folders = null)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        // What's directly in each folder. A folder's files come together, so that's a string per folder, not per file.
        var own = new Dictionary<string, long>(StringComparer.Ordinal);
        string? current = null;
        var files = new FileSystemEnumerable<long>(path, (ref FileSystemEntry entry) =>
        {
            if (folders == null) return entry.Length;
            if (entry.IsDirectory)
            {
                own.TryAdd(entry.ToFullPath(), 0);
                return 0;
            }
            if (current == null || !entry.Directory.SequenceEqual(current)) current = entry.Directory.ToString();
            own[current] = own.GetValueOrDefault(current) + entry.Length;
            return entry.Length;
        }, options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => folders != null || !entry.IsDirectory
        };
        long total = 0;
        var seen = 0;
        foreach (var length in files)
        {
            if (cancel.IsCancellationRequested) return null;
            total += length;
            if (++seen % 256 == 0) counted?.Invoke(total);
        }
        if (cancel.IsCancellationRequested) return null;
        if (folders != null)
        {
            // Each folder's own files count towards every folder above it, up to where this started.
            var totals = new Dictionary<string, long>(own, StringComparer.Ordinal);
            foreach (var (folder, bytes) in own)
                for (var up = Path.GetDirectoryName(folder); up != null && up.Length > path.Length; up = Path.GetDirectoryName(up))
                    totals[up] = totals.GetValueOrDefault(up) + bytes;
            foreach (var (folder, bytes) in totals)
                if (folder.Length > path.Length) folders[folder] = bytes;
        }
        return total;
    }
}
