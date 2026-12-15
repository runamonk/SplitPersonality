using SplitPersonality.Core;

namespace SplitPersonality;

// What one change did, so Ctrl+Z can take it back. Created things go to the Recycle Bin, moves and renames go
// back the other way, recycled things come back out of the bin, made folders go if they're empty again, and
// changed times are set back. Anything that changed since is left alone and said so.
internal sealed record UndoStep(string What, IReadOnlyList<string>? Created = null, IReadOnlyList<(string From, string To)>? Moved = null,
    IReadOnlyList<(string Path, string Entry)>? Recycled = null, IReadOnlyList<(string Path, DateTime Time, UndoTime Which)>? Times = null,
    IReadOnlyList<string>? MadeFolders = null)
{
    public DateTime WhenUtc { get; init; } = DateTime.UtcNow;
}

internal enum UndoTime { Created, Modified, Accessed }

public partial class MainWindow
{
    private const int UndoDepth = 20;
    private readonly List<UndoStep> _undo = [];

    internal void RememberUndo(UndoStep step)
    {
        _undo.Add(step);
        if (_undo.Count > UndoDepth) _undo.RemoveAt(0);
    }

    internal string? NextUndo => _undo.Count > 0 ? _undo[^1].What : null;

    private bool _undoing;

    // Something written after the step was taken isn't what the step made, so it's left alone. A folder counts
    // as changed when anything in it, or any folder in it, was written since: adding or removing an entry writes
    // its folder, even when the entry itself is old. Anything it can't look through counts as changed.
    private static bool ChangedSince(string path, DateTime whenUtc)
    {
        var limit = whenUtc.AddSeconds(2);
        try
        {
            if (File.Exists(path)) return File.GetLastWriteTimeUtc(path) > limit;
            if (Directory.GetLastWriteTimeUtc(path) > limit) return true;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
            return new DirectoryInfo(path).EnumerateFileSystemInfos("*", options).Any(f => f.LastWriteTimeUtc > limit);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return true; }
    }

    internal async Task Undo()
    {
        if (_undoing) return;
        if (_undo.Count == 0) { StatusText.Text = "Nothing to undo"; return; }
        // A running job may be working on what the step made.
        if (_jobs.Count > 0) { ShowNotice("Undo waits until the running jobs finish."); return; }
        _undoing = true;
        try { await UndoLast(); }
        finally { _undoing = false; }
    }

    private async Task UndoLast()
    {
        var step = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        if (step is { Created: null or [], Moved: null or [], Recycled: null or [], Times: null or [], MadeFolders: null or [] })
        {
            ShowNotice($"{step.What} can't be undone: where it all ended up couldn't be told for sure.");
            return;
        }
        var missed = new List<string>();
        var touched = new List<string>();
        void Note(string path) => touched.Add(Path.GetDirectoryName(path) ?? path);
        // One item failing doesn't stop the rest.
        void Each(string path, Action undo)
        {
            try { undo(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { missed.Add($"{Path.GetFileName(path)} ({e.Message.TrimEnd('.')})"); }
        }
        await Task.Run(() =>
            {
                foreach (var (path, time, which) in step.Times ?? [])
                {
                    var folder = Directory.Exists(path);
                    if (!folder && !File.Exists(path)) { missed.Add(Path.GetFileName(path)); continue; }
                    Each(path, () =>
                    {
                        switch (which)
                        {
                            case UndoTime.Created: if (folder) Directory.SetCreationTime(path, time); else File.SetCreationTime(path, time); break;
                            case UndoTime.Modified: if (folder) Directory.SetLastWriteTime(path, time); else File.SetLastWriteTime(path, time); break;
                            default: if (folder) Directory.SetLastAccessTime(path, time); else File.SetLastAccessTime(path, time); break;
                        }
                        Note(path);
                    });
                }
                // Backwards, so a chain of renames unwinds in order.
                foreach (var (from, to) in (step.Moved ?? []).Reverse())
                {
                    var there = File.Exists(to) || Directory.Exists(to);
                    // A rename in other letters only is the same item under both names.
                    var taken = !PathRules.AreEqual(from, to) && (File.Exists(from) || Directory.Exists(from));
                    if (!there || taken || File.Exists(to) && ChangedSince(to, step.WhenUtc)) { missed.Add(Path.GetFileName(to)); continue; }
                    Each(to, () =>
                    {
                        if (PathRules.AreEqual(Path.GetDirectoryName(from) ?? "", Path.GetDirectoryName(to) ?? ""))
                            FileOperations.Rename(to, Path.GetFileName(from));
                        // The same move code as forwards, so another drive works too.
                        else FileOperations.Move([to], Path.GetDirectoryName(from)!, new Operation(), Path.GetFileName(from));
                        Note(from);
                        Note(to);
                    });
                }
                // Only to the Recycle Bin, never deleted for good, and only if unchanged since.
                var created = (step.Created ?? []).Where(p => (File.Exists(p) || Directory.Exists(p)) && FileOperations.CanRecycle(p) && !ChangedSince(p, step.WhenUtc)).ToList();
                missed.AddRange((step.Created ?? []).Except(created).Select(p => Path.GetFileName(p)));
                foreach (var path in created) Each(path, () =>
                {
                    FileOperations.Delete([path], recycle: true, new Operation());
                    Note(path);
                });
                foreach (var folder in step.MadeFolders ?? [])
                {
                    if (!Directory.Exists(folder)) continue;
                    if (Directory.EnumerateFileSystemEntries(folder).Any()) { missed.Add(Path.GetFileName(folder)); continue; }
                    Each(folder, () =>
                    {
                        Directory.Delete(folder);
                        Note(folder);
                    });
                }
                foreach (var (path, entry) in step.Recycled ?? [])
                {
                    Each(path, () =>
                    {
                        if (RecycleBin.Restore(path, entry)) Note(path);
                        else missed.Add(Path.GetFileName(path));
                    });
                }
            });
        foreach (var folder in touched.Distinct(PathRules.Comparer)) await RefreshShowing(folder);
        if (missed.Count > 0)
            ShowNotice($"Undid {step.What}, except {string.Join(", ", missed.Take(5))}{(missed.Count > 5 ? $" and {missed.Count - 5} more" : "")}: changed or gone since.");
        else StatusText.Text = $"Undid {step.What}";
    }
}
