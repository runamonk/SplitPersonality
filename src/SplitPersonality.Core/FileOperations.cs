namespace SplitPersonality.Core;

// Copying, moving and deleting on disk. Every call runs on a worker thread and reports through its Operation.
public static class FileOperations
{
    private static readonly EnumerationOptions Shallow = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

    // A new name is for a single source: it lands as that name instead of its own.
    public static void Copy(IReadOnlyList<string> sources, string destination, Operation op, string? newName = null)
    {
        Check(sources, destination, "copy");
        Measure(sources, op, _ => true, "copied");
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
        // On the same drive a link to a folder is moved as itself. Elsewhere it would have to be copied through.
        Measure(sources, op, source => !SameVolume(source, destination), "moved to another drive");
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

    // Totals first, so the progress bar means something. Links to folders aren't followed; where refuseLinks
    // says a source can't carry them, one anywhere in it stops everything before anything is written.
    private static void Measure(IReadOnlyList<string> sources, Operation op, Func<string, bool> refuseLinks, string refused)
    {
        int files = 0;
        long bytes = 0;
        foreach (var source in sources)
        {
            op.Token.ThrowIfCancellationRequested();
            if (File.Exists(source)) { files++; bytes += new FileInfo(source).Length; continue; }
            if (!Directory.Exists(source)) continue;
            var root = new DirectoryInfo(source);
            var refuse = refuseLinks(source);
            if (IsLink(root))
            {
                if (refuse) throw LinkRefused(root, refused);
                continue;
            }
            foreach (var info in Walk(root, op.Token))
            {
                if (info is FileInfo file)
                {
                    files++;
                    bytes += file.Length;
                }
                else if (refuse && IsLink(info)) throw LinkRefused(info, refused);
            }
        }
        op.FilesTotal = files;
        op.BytesTotal = bytes;
    }

    // Everything below a folder. A link to a folder is listed but not gone into, so a tree is only ever its own
    // contents: never a folder somewhere else, and never round in a loop.
    internal static IEnumerable<FileSystemInfo> Walk(DirectoryInfo root, CancellationToken token)
    {
        var pending = new Queue<DirectoryInfo>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out var folder))
        {
            // Here as well as per entry, so a tree of empty folders still stops.
            token.ThrowIfCancellationRequested();
            foreach (var info in folder.EnumerateFileSystemInfos("*", Shallow))
            {
                token.ThrowIfCancellationRequested();
                // Decided before handing it out, so a caller that removes a link it's given doesn't have the
                // emptied path looked at again (a deleted link no longer reads as one).
                if (info is DirectoryInfo sub && !IsLink(sub)) pending.Enqueue(sub);
                yield return info;
            }
        }
    }

    // Junctions and symbolic links to folders. Other reparse points, such as cloud placeholders, are ordinary folders.
    internal static bool IsLink(FileSystemInfo info) =>
        info is DirectoryInfo && info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget != null;

    internal static IOException LinkRefused(FileSystemInfo link, string refused) =>
        new($"{link.FullName} is a link to another folder ({link.LinkTarget}). Links to folders can't be {refused}, so nothing was changed.");

    private static void CopyFolder(string source, string target, Operation op)
    {
        op.Token.ThrowIfCancellationRequested();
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
        // The same file reached by another path, through a link or another drive letter: a second copy beside it.
        if (Identity(target) is { } existing && existing == Identity(source))
            target = PathRules.FreeName(Path.GetDirectoryName(target)!, Path.GetFileName(target));
        if (Resolve(info, target, op) is not { } destination)
        {
            op.Bytes(info.Length);
            op.FileDone();
            return false;
        }
        op.Starting(info.Name);
        // Written beside the destination and swapped in only once whole, so a failure or Cancel leaves
        // whatever was there before as it was.
        var temp = Archives.TempBeside(destination);
        try
        {
            using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            {
                using (var to = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    to.SetLength(info.Length);
                    op.Pump(from, to);
                }
                // Pump checks only before each write, so Cancel after the last block (or on an empty file) is caught here.
                op.Token.ThrowIfCancellationRequested();
                ClearReadOnly(destination);
                // The source stays open until here, so a destination that is the source after all can't be replaced.
                File.Move(temp, destination, overwrite: true);
            }
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        // After the swap, so the replaced file's creation time doesn't come back with its name.
        File.SetLastWriteTimeUtc(destination, info.LastWriteTimeUtc);
        File.SetCreationTimeUtc(destination, info.CreationTimeUtc);
        File.SetAttributes(destination, info.Attributes);
        op.FileDone();
        return true;
    }

    private static void MoveFile(string source, string target, Operation op)
    {
        op.Token.ThrowIfCancellationRequested();
        var info = new FileInfo(source);
        var existing = Identity(target);
        var from = existing != null ? Identity(source) : null;
        // Already there under another path: moving it onto itself would only risk it.
        if (from != null && from == existing)
        {
            op.Bytes(info.Length);
            op.FileDone();
            return;
        }
        // A link can put another drive behind the same letter, so a file already there has the last word.
        if (!SameVolume(source, target) || from != null && existing != null && from.Value.Volume != existing.Value.Volume)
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
        op.Token.ThrowIfCancellationRequested();
        if (File.Exists(target)) target = PathRules.FreeName(Path.GetDirectoryName(target)!, Path.GetFileName(target));
        var root = new DirectoryInfo(source);
        var link = IsLink(root);
        // The quick way: one rename, when it's on the same drive and nothing is in the way.
        if (!Directory.Exists(target) && SameVolume(source, target))
        {
            // Sizes first: once moved, the old paths are gone. A link moves as itself and holds nothing of its own.
            var sizes = link ? new List<long>() : Walk(root, op.Token).OfType<FileInfo>().Select(f => f.Length).ToList();
            op.Starting(Path.GetFileName(source));
            Directory.Move(source, target);
            foreach (var size in sizes)
            {
                op.Bytes(size);
                op.FileDone();
            }
            return;
        }
        // Emptying a link would take the files out of the folder it points to.
        if (link) throw new IOException($"{source} is a link to another folder, and there's already a folder called {Path.GetFileName(target)} where it's going. " +
            "A link can only be moved where nothing has its name.");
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

    // A link to a folder goes as a link: what it points to isn't touched, not even its attributes.
    // Links inside are removed first, one by one as links, since Directory.Delete's own handling of
    // junctions part way down a tree can fail after taking them away.
    private static void DeleteFolder(string path)
    {
        var root = new DirectoryInfo(path);
        if (IsLink(root))
        {
            root.Delete();
            return;
        }
        foreach (var info in Walk(root, CancellationToken.None))
        {
            if (info is FileInfo) ClearReadOnly(info.FullName);
            else if (IsLink(info)) ((DirectoryInfo)info).Delete();
            else info.Attributes = FileAttributes.Directory;
        }
        root.Attributes = FileAttributes.Directory;
        Directory.Delete(path, true);
    }

    // Which file a path really is, by its drive's serial number and the file's number there; null where that
    // can't be told. Two paths can name one file through links or a second drive letter.
    private static (uint Volume, ulong Index)? Identity(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) return null;
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(handle, out var info) ? (info.VolumeSerialNumber, (ulong)info.FileIndexHigh << 32 | info.FileIndexLow) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out FileInformation information);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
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
