using System.IO.Enumeration;

namespace SplitPersonality.Core;

public static class FolderSize
{
    // Every file under the folder, hidden ones too. Links and junctions aren't followed, so nothing counts twice
    // and a loop can't run forever. Folders it can't read are skipped. Null when cancelled: it stops quietly rather
    // than throwing, since the debugger breaks on exceptions leaving a background task even when they're caught.
    // Counted hears the running total now and then, for showing progress on big folders.
    public static long? Measure(string path, CancellationToken cancel = default, Action<long>? counted = null)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var files = new FileSystemEnumerable<long>(path, (ref FileSystemEntry entry) => entry.Length, options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory
        };
        long total = 0;
        var seen = 0;
        foreach (var length in files)
        {
            if (cancel.IsCancellationRequested) return null;
            total += length;
            if (++seen % 256 == 0) counted?.Invoke(total);
        }
        return cancel.IsCancellationRequested ? null : total;
    }
}
