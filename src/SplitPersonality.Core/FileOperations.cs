namespace SplitPersonality.Core;

// Copying, moving and deleting on disk. Every call runs on a worker thread and reports through its Operation.
public static class FileOperations
{
    private static readonly EnumerationOptions All = new() { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = true };

    // A new name is for a single source: it lands as that name instead of its own.
    public static void Copy(IReadOnlyList<string> sources, string destination, Operation op, string? newName = null)
    {
        Check(sources, destination, "copy");
        Measure(sources, op);
        foreach (var source in sources)
        {
            op.Token.ThrowIfCancellationRequested();
            var name = newName ?? Path.GetFileName(source);
            var target = Path.Combine(destination, name);
            // Copying something into the folder it's already in makes a second copy beside it.
            if (PathRules.AreEqual(source, target)) target = PathRules.FreeName(destination, name);
            if (Directory.Exists(source)) CopyFolder(source, target, op);
            else CopyFile(source, target, op);
        }
    }

    public static void Move(IReadOnlyList<string> sources, string destination, Operation op, string? newName = null)
    {
        Check(sources, destination, "move");
        Measure(sources, op);
        foreach (var source in sources)
        {
            op.Token.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, newName ?? Path.GetFileName(source));
            if (PathRules.AreEqual(source, target)) continue;
            if (Directory.Exists(source)) MoveFolder(source, target, op);
            else MoveFile(source, target, op);
        }
    }

    // To the Recycle Bin where it can be, so a slip can be undone from there.
    // Network and removable drives have none: Windows would delete those for good anyway.
    public static void Delete(IReadOnlyList<string> paths, bool recycle, Operation op)
    {
        op.FilesTotal = paths.Count;
        foreach (var path in paths)
        {
            op.Token.ThrowIfCancellationRequested();
            op.Starting(Path.GetFileName(path));
            if (recycle && OperatingSystem.IsWindows() && CanRecycle(path)) Recycle(path);
            else if (Directory.Exists(path)) DeleteFolder(path);
            else if (File.Exists(path)) DeleteFile(path);
            op.FileDone();
        }
    }

    public static string Rename(string path, string newName)
    {
        newName = FolderListing.ValidateName(newName);
        var target = Path.Combine(Path.GetDirectoryName(path)!, newName);
        if (PathRules.AreEqual(path, target) && Path.GetFileName(path) == newName) return path;
        var caseOnly = PathRules.AreEqual(path, target);
        if (!caseOnly && (File.Exists(target) || Directory.Exists(target))) throw new IOException($"There is already something called {newName} here.");
        if (Directory.Exists(path))
        {
            // Windows won't move a folder onto its own name in other letters, so it goes through a temporary name.
            if (caseOnly)
            {
                var step = path + "." + Guid.NewGuid().ToString("N")[..8];
                Directory.Move(path, step);
                Directory.Move(step, target);
            }
            else Directory.Move(path, target);
        }
        else File.Move(path, target);
        return target;
    }

    public static string CreateFolder(string parent, string name)
    {
        var path = Path.Combine(parent, FolderListing.ValidateName(name));
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException($"There is already something called {Path.GetFileName(path)} here.");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Check(IReadOnlyList<string> sources, string destination, string verb)
    {
        if (!Directory.Exists(destination)) throw new IOException($"The folder {destination} isn't there any more.");
        foreach (var source in sources.Where(Directory.Exists))
            if (PathRules.IsSameOrDescendant(destination, source))
                throw new IOException($"Can't {verb} {Path.GetFileName(source)} into itself.");
    }

    // Totals first, so the progress bar means something.
    private static void Measure(IReadOnlyList<string> sources, Operation op)
    {
        int files = 0;
        long bytes = 0;
        foreach (var source in sources)
        {
            op.Token.ThrowIfCancellationRequested();
            if (File.Exists(source)) { files++; bytes += new FileInfo(source).Length; continue; }
            if (!Directory.Exists(source)) continue;
            foreach (var file in new DirectoryInfo(source).EnumerateFiles("*", All))
            {
                files++;
                bytes += file.Length;
            }
        }
        op.FilesTotal = files;
        op.BytesTotal = bytes;
    }

    private static void CopyFolder(string source, string target, Operation op)
    {
        // A folder already there is merged into; only files ask.
        if (File.Exists(target)) target = PathRules.FreeName(Path.GetDirectoryName(target)!, Path.GetFileName(target));
        Directory.CreateDirectory(target);
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var folder in Directory.EnumerateDirectories(source, "*", options))
            CopyFolder(folder, Path.Combine(target, Path.GetFileName(folder)), op);
        foreach (var file in Directory.EnumerateFiles(source, "*", options))
            CopyFile(file, Path.Combine(target, Path.GetFileName(file)), op);
        try { new DirectoryInfo(target).Attributes = new DirectoryInfo(source).Attributes; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // False when it was skipped.
    private static bool CopyFile(string source, string target, Operation op)
    {
        op.Token.ThrowIfCancellationRequested();
        var info = new FileInfo(source);
        if (Resolve(info, target, op) is not { } destination)
        {
            op.Bytes(info.Length);
            op.FileDone();
            return false;
        }
        op.Starting(info.Name);
        ClearReadOnly(destination);
        try
        {
            using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            using (var to = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                to.SetLength(info.Length);
                op.Pump(from, to);
            }
            File.SetLastWriteTimeUtc(destination, info.LastWriteTimeUtc);
            File.SetCreationTimeUtc(destination, info.CreationTimeUtc);
            File.SetAttributes(destination, info.Attributes);
        }
        catch
        {
            // Half a file is worse than none.
            try { File.Delete(destination); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        op.FileDone();
        return true;
    }

    private static void MoveFile(string source, string target, Operation op)
    {
        op.Token.ThrowIfCancellationRequested();
        var info = new FileInfo(source);
        if (!SameVolume(source, target))
        {
            if (CopyFile(source, target, op)) DeleteFile(source);
            return;
        }
        if (Resolve(info, target, op) is not { } destination)
        {
            op.FileDone();
            return;
        }
        op.Starting(info.Name);
        var size = info.Length;
        ClearReadOnly(destination);
        File.Move(source, destination, overwrite: true);
        op.Bytes(size);
        op.FileDone();
    }

    private static void MoveFolder(string source, string target, Operation op)
    {
        if (File.Exists(target)) target = PathRules.FreeName(Path.GetDirectoryName(target)!, Path.GetFileName(target));
        // The quick way: one rename, when it's on the same drive and nothing is in the way.
        if (!Directory.Exists(target) && SameVolume(source, target))
        {
            // Sizes first: once moved, the old paths are gone.
            var sizes = Directory.EnumerateFiles(source, "*", All).Select(f => new FileInfo(f).Length).ToList();
            op.Starting(Path.GetFileName(source));
            Directory.Move(source, target);
            foreach (var size in sizes)
            {
                op.Bytes(size);
                op.FileDone();
            }
            return;
        }
        // Otherwise piece by piece, merging into what's there. The source goes only once it's empty,
        // so anything skipped stays where it was.
        Directory.CreateDirectory(target);
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var folder in Directory.EnumerateDirectories(source, "*", options).ToList())
            MoveFolder(folder, Path.Combine(target, Path.GetFileName(folder)), op);
        foreach (var file in Directory.EnumerateFiles(source, "*", options).ToList())
            MoveFile(file, Path.Combine(target, Path.GetFileName(file)), op);
        if (!Directory.EnumerateFileSystemEntries(source).Any())
        {
            new DirectoryInfo(source).Attributes = FileAttributes.Directory;
            Directory.Delete(source);
        }
    }

    // Where to write, or null to skip. Only asks when something is really in the way.
    private static string? Resolve(FileInfo source, string target, Operation op)
    {
        if (Directory.Exists(target)) return PathRules.FreeName(Path.GetDirectoryName(target)!, Path.GetFileName(target));
        if (!File.Exists(target)) return target;
        var existing = new FileInfo(target);
        return op.Decide(new ConflictInfo(target, source.Name, source.Length, source.LastWriteTime, existing.Length, existing.LastWriteTime));
    }

    private static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private static void ClearReadOnly(string path)
    {
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
    }

    private static void DeleteFile(string path)
    {
        ClearReadOnly(path);
        File.Delete(path);
    }

    private static void DeleteFolder(string path)
    {
        foreach (var file in Directory.EnumerateFiles(path, "*", All)) ClearReadOnly(file);
        foreach (var folder in Directory.EnumerateDirectories(path, "*", All)) new DirectoryInfo(folder).Attributes = FileAttributes.Directory;
        new DirectoryInfo(path).Attributes = FileAttributes.Directory;
        Directory.Delete(path, true);
    }

    // Only fixed local drives keep a Recycle Bin.
    public static bool CanRecycle(string path)
    {
        if (path.StartsWith(@"\\")) return false;
        try { return new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Fixed; }
        catch (Exception e) when (e is ArgumentException or IOException) { return false; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Recycle(string path)
    {
        if (Directory.Exists(path))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin, Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
        else if (File.Exists(path))
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin, Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
    }
}
