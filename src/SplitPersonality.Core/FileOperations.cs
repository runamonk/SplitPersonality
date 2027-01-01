namespace SplitPersonality.Core;

// Copying, moving and deleting on disk. Every call runs on a worker thread and reports through its Operation.
public static class FileOperations
{
    private static readonly EnumerationOptions Shallow = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };
    // For Walk, which says which folders it couldn't look into rather than passing over them unnoticed.
    private static readonly EnumerationOptions Listing = new() { IgnoreInaccessible = false, AttributesToSkip = 0 };

    // A new name is for a single source: it lands as that name instead of its own.
    // Symbolic links and junctions are copied and moved as links, never followed: see CopyLink and MoveLink.
    public static void Copy(IReadOnlyList<string> sources, string destination, Operation op, string? newName = null)
    {
        // Until Measure has looked through everything and found none, there may be links.
        op.HasLinks = true;
        Check(sources, destination, "copy");
        Measure(sources, op, "copied");
        var made = new HashSet<(uint, ulong)>();
        foreach (var source in sources)
        {
            op.Token.ThrowIfCancellationRequested();
            var name = newName ?? Path.GetFileName(source);
            var target = Path.Combine(destination, name);
            // Copying something into the folder it's already in makes a second copy beside it.
            if (PathRules.AreEqual(source, target)) target = PathRules.FreeName(destination, name);
            if (Links.Read(source) is { } link) CopyLink(source, link, target, op);
            else if (Directory.Exists(source)) CopyFolder(source, target, op, made);
            else CopyFile(source, target, op);
        }
    }

    public static bool AllSourcesGone(IEnumerable<string> sources) =>
        sources.All(path => Links.AttributesOf(path) == null);

    public static void Move(IReadOnlyList<string> sources, string destination, Operation op, string? newName = null)
    {
        op.HasLinks = true;
        Check(sources, destination, "move");
        Measure(sources, op, "moved");
        foreach (var source in sources)
        {
            op.Token.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, newName ?? Path.GetFileName(source));
            if (PathRules.AreEqual(source, target)) continue;
            if (Links.Read(source) is { } link) MoveLink(source, link, target, op);
            else if (Directory.Exists(source)) MoveFolder(source, target, op);
            else MoveFile(source, target, op);
        }
    }

    // To the Recycle Bin where it can be, so a slip can be undone from there.
    // Network and removable drives have none: Windows would delete those for good anyway.
    public static void Delete(IReadOnlyList<string> paths, bool recycle, Operation op)
    {
        op.FilesTotal = paths.Count;
        // Asked once per drive, not once per file.
        var bins = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool HasBin(string path)
        {
            var root = Path.GetPathRoot(path) ?? "";
            if (!bins.TryGetValue(root, out var has)) bins[root] = has = CanRecycle(path);
            return has;
        }
        for (var i = 0; i < paths.Count;)
        {
            op.Token.ThrowIfCancellationRequested();
            if (recycle && OperatingSystem.IsWindows() && RecycleBatch(paths, i, HasBin, op) is var n and > 0)
            {
                i += n;
                continue;
            }
            DeleteOne(paths[i++], recycle, HasBin, op);
        }
    }

    private static void DeleteOne(string path, bool recycle, Func<string, bool> hasBin, Operation op)
    {
        op.Starting(Path.GetFileName(path));
        op.Try(Path.GetFileName(path), () =>
        {
            if (recycle && OperatingSystem.IsWindows() && hasBin(path)) Recycle(path);
            else if (Directory.Exists(path)) DeleteFolder(path);
            else if (File.Exists(path)) DeleteFile(path);
        }, new FailedItem(recycle ? FailedStep.Recycle : FailedStep.Delete, path, ""));
        op.FileDone();
    }

    // Up to a hundred files in a row bound for the same Recycle Bin go to Windows in one call, far quicker than one
    // call each. Folders go on their own, so Cancel isn't held up behind a big one. If anything in the batch fails,
    // the batch is done again one by one, so only what really failed is listed. How many it took, or 0 for none.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int RecycleBatch(IReadOnlyList<string> paths, int from, Func<string, bool> hasBin, Operation op)
    {
        var root = Path.GetPathRoot(paths[from]);
        var batch = new List<string>();
        for (var i = from; i < paths.Count && batch.Count < 100; i++)
        {
            var path = paths[i];
            if (!string.Equals(Path.GetPathRoot(path), root, StringComparison.OrdinalIgnoreCase) || !File.Exists(path) || !hasBin(path)) break;
            batch.Add(path);
        }
        if (batch.Count < 2) return 0;
        op.Starting(Path.GetFileName(batch[0]));
        var (code, aborted) = ShellRecycle(batch);
        if (code == 0 && !aborted)
            foreach (var _ in batch) op.FileDone();
        else
            foreach (var path in batch)
            {
                op.Token.ThrowIfCancellationRequested();
                DeleteOne(path, true, hasBin, op);
            }
        return batch.Count;
    }

    // Tries again what a job couldn't do, each one to where it was going.
    public static void Retry(IReadOnlyList<FailedItem> items, Operation op)
    {
        foreach (var item in items)
        {
            op.Token.ThrowIfCancellationRequested();
            if (item.Step is FailedStep.Recycle or FailedStep.Delete)
            {
                Delete([item.Source], item.Step == FailedStep.Recycle, op);
                continue;
            }
            var folder = Path.GetDirectoryName(item.Target)!;
            var name = Path.GetFileName(item.Target);
            switch (item.Step)
            {
                case FailedStep.Copy: Copy([item.Source], folder, op, name); break;
                case FailedStep.Move: Move([item.Source], folder, op, name); break;
                // A folder left behind is moved again: whatever is still in it goes, then the folder.
                case FailedStep.RemoveOriginal when Directory.Exists(item.Source): Move([item.Source], folder, op, name); break;
                default:
                    op.Starting(Path.GetFileName(item.Source));
                    op.Try(Path.GetFileName(item.Source), () => DeleteFile(item.Source), item);
                    op.FileDone();
                    break;
            }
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
                try { Directory.Move(step, target); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Don't leave it on the temporary name.
                    try { Directory.Move(step, path); }
                    catch (Exception again) when (again is IOException or UnauthorizedAccessException) { throw new IOException($"{e.Message} It's now called {Path.GetFileName(step)}.", e); }
                    throw;
                }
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
        // Also compared where Windows says they really are, so a junction or another name for the drive
        // can't lead a folder into itself. A link on its own is only a link, and can go anywhere.
        var real = Links.FinalPath(destination);
        foreach (var source in sources.Where(Directory.Exists))
            if (PathRules.IsSameOrDescendant(destination, source)
                || real != null && Links.Read(source) == null && Links.FinalPath(source) is { } from && PathRules.IsSameOrDescendant(real, from))
                throw new IOException($"Can't {verb} {Path.GetFileName(source)} into itself.");
    }

    // Totals first, so the progress bar means something. A link counts as one item of no bytes and isn't followed.
    // A folder where another drive is mounted, or a link of a kind not known here, stops everything before anything is written.
    // HasLinks ends up false only when everything was looked through and no link was found.
    private static void Measure(IReadOnlyList<string> sources, Operation op, string verb)
    {
        int files = 0;
        long bytes = 0;
        bool links = false, complete = true;
        void Link(LinkInfo link, string path)
        {
            if (link.Kind == LinkKind.Mount)
                throw new IOException($"{path} is a folder where another drive is mounted. That can't be {verb}, so nothing was changed.");
            if (link.Kind == LinkKind.Other)
                throw new IOException($"{path} is a kind of link Split Personality can't keep as a link ({link.Print}). It can't be {verb}, so nothing was changed.");
            files++;
            links = true;
        }
        foreach (var source in sources)
        {
            op.Token.ThrowIfCancellationRequested();
            if (Links.Read(source) is { } link) { Link(link, source); continue; }
            if (File.Exists(source)) { files++; bytes += new FileInfo(source).Length; continue; }
            if (!Directory.Exists(source)) continue;
            foreach (var info in Walk(new DirectoryInfo(source), op.Token, _ => complete = false))
            {
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && Links.Read(info.FullName) is { } inner) Link(inner, info.FullName);
                else if (info is FileInfo file)
                {
                    files++;
                    bytes += file.Length;
                }
            }
        }
        op.FilesTotal = files;
        op.BytesTotal = bytes;
        op.HasLinks = links || !complete;
    }

    // Everything below a folder. A link to a folder (of any kind, see Links.Read) is listed but not gone into, so a
    // tree is only ever its own contents: never a folder somewhere else, and never round in a loop.
    // A folder that can't be looked into is passed over, and told to unreadable when that is given.
    internal static IEnumerable<FileSystemInfo> Walk(DirectoryInfo root, CancellationToken token, Action<DirectoryInfo>? unreadable = null)
    {
        var pending = new Queue<DirectoryInfo>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out var folder))
        {
            // Here as well as per entry, so a tree of empty folders still stops.
            token.ThrowIfCancellationRequested();
            List<FileSystemInfo> entries;
            try { entries = folder.EnumerateFileSystemInfos("*", Listing).ToList(); }
            // The errors IgnoreInaccessible would pass over: access denied and a sharing violation.
            catch (Exception e) when (e is UnauthorizedAccessException || e is IOException && e.HResult == unchecked((int)0x80070020))
            {
                unreadable?.Invoke(folder);
                continue;
            }
            foreach (var info in entries)
            {
                token.ThrowIfCancellationRequested();
                // Decided before handing it out, so a caller that removes a link it's given doesn't have the
                // emptied path looked at again (a deleted link no longer reads as one).
                if (info is DirectoryInfo sub && !IsLink(sub)) pending.Enqueue(sub);
                yield return info;
            }
        }
    }

    // Junctions and symbolic links, to folders or files, and other reparse points that stand for another name.
    // Ones that don't, such as cloud placeholders, are ordinary.
    internal static bool IsLink(FileSystemInfo info) =>
        info.Attributes.HasFlag(FileAttributes.ReparsePoint) && Links.Read(info.FullName) != null;

    // Only a real folder is merged into. A link, a mounted drive or a file in the way gets a free name instead.
    private static bool IsRealFolder(string path) =>
        Links.AttributesOf(path) is { } there && there.HasFlag(FileAttributes.Directory) && Links.Read(path) == null;

    // Whether two paths are one folder on disk, reached through a junction or another name for its drive.
    // Null when that can't be told.
    private static bool? SameFolder(string a, string b)
    {
        if (!OperatingSystem.IsWindows()) return false;
        return Links.Id(a, own: false) is { } x && Links.Id(b, own: false) is { } y ? x == y : null;
    }

    private static void CopyFolder(string source, string target, Operation op, HashSet<(uint, ulong)> made)
    {
        op.Token.ThrowIfCancellationRequested();
        // A folder this copy made, reached again through a junction or another name for the drive.
        if (Links.Id(source, own: false) is { } id && made.Contains(id)) throw new IOException($"Can't copy {Path.GetFileName(source)} into itself.");
        // A folder already there is merged into; only files ask. A link, a mounted drive or a file in the way gets a
        // free name instead, and so does the source itself reached by another path: merging it into itself would only
        // copy each file over itself, so it gets a second copy beside it as a copy into its own folder does.
        if (Links.AttributesOf(target) != null && (!IsRealFolder(target) || SameFolder(source, target) != false))
            target = PathRules.FreeName(Path.GetDirectoryName(target)!, Path.GetFileName(target));
        Directory.CreateDirectory(target);
        if (Links.Id(target, own: false) is { } created) made.Add(created);
        // Folders first, as before. Listed whole before any of it is copied.
        foreach (var info in new DirectoryInfo(source).EnumerateFileSystemInfos("*", Shallow).OrderBy(i => i is FileInfo).ToList())
        {
            var to = Path.Combine(target, info.Name);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && Links.Read(info.FullName) is { } link) CopyLink(info.FullName, link, to, op);
            else if (info is DirectoryInfo) CopyFolder(info.FullName, to, op, made);
            else CopyFile(info.FullName, to, op);
        }
        try { new DirectoryInfo(target).Attributes = new DirectoryInfo(source).Attributes; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // A link is copied as itself: the same kind and the same stored target, even one that is missing or
    // leads back up the tree. A relative one may lead somewhere else from its new folder, as with any copy of it.
    private static void CopyLink(string source, LinkInfo link, string target, Operation op)
    {
        op.Token.ThrowIfCancellationRequested();
        if (ResolveLink(source, target, op) is not { } destination)
        {
            op.FileDone();
            return;
        }
        op.Starting(Path.GetFileName(source));
        // Cancel while asking, or from whatever shows the progress, stops before anything is made.
        op.Token.ThrowIfCancellationRequested();
        PlaceLink(link, destination, op.Token);
        op.FileDone();
    }

    // A link is moved as itself. Windows renames it when it can; on another volume a new one is made and
    // checked first, and the original goes only after that. Skip, Cancel or a failure leave the original.
    private static void MoveLink(string source, LinkInfo link, string target, Operation op)
    {
        op.Token.ThrowIfCancellationRequested();
        // The same link under another path: moving it onto itself would only risk it.
        if (Links.AttributesOf(target) != null && Links.Id(target, own: true) is { } there && there == Links.Id(source, own: true))
        {
            op.FileDone();
            return;
        }
        if (ResolveLink(source, target, op) is not { } destination)
        {
            op.FileDone();
            return;
        }
        op.Starting(Path.GetFileName(source));
        op.Token.ThrowIfCancellationRequested();
        if (SameVolume(source, Path.GetDirectoryName(destination)!))
        {
            if (Links.AttributesOf(destination) == null)
            {
                if (Links.TryRename(source, destination))
                {
                    op.FileDone();
                    return;
                }
            }
            else
            {
                // Taken out of the source folder under a temporary name beside the destination, then swapped in.
                var temp = Archives.TempBeside(destination);
                if (Links.TryRename(source, temp))
                {
                    try
                    {
                        op.Token.ThrowIfCancellationRequested();
                        PutInPlace(temp, destination);
                    }
                    // In place already: the move happened, only the replaced one was left behind.
                    catch (Committed) { throw; }
                    catch (Exception e) when (Links.AttributesOf(temp) != null)
                    {
                        PutBack(temp, source, e);
                        throw;
                    }
                    op.FileDone();
                    return;
                }
            }
        }
        // Another volume: a new link is made and put in place, and the original goes only after that.
        PlaceLink(link, destination, op.Token);
        // Cancel here leaves both, rather than taking the original away after Cancel.
        op.Token.ThrowIfCancellationRequested();
        Links.Remove(source);
        op.FileDone();
    }

    // Where a link goes, or null to skip. A real folder in the way is never replaced: the link goes beside it.
    // Anything else there, another link or a broken one included, is a single item and asks like a file.
    private static string? ResolveLink(string source, string target, Operation op)
    {
        if (Links.AttributesOf(target) is not { } there) return target;
        if (IsRealFolder(target) || Links.Read(target) is { Kind: LinkKind.Mount or LinkKind.Other }
            || Links.Id(target, own: true) is { } existing && existing == Links.Id(source, own: true))
            return PathRules.FreeName(Path.GetDirectoryName(target)!, Path.GetFileName(target));
        FileSystemInfo from = Directory.Exists(source) ? new DirectoryInfo(source) : new FileInfo(source);
        FileSystemInfo to = there.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(target) : new FileInfo(target);
        long? size = to is FileInfo file && !there.HasFlag(FileAttributes.ReparsePoint) ? file.Length : null;
        return op.Decide(new ConflictInfo(target, from.Name, null, from.LastWriteTime, size, to.LastWriteTime));
    }

    // Made under a temporary name beside the destination and checked there, then swapped in.
    // Cancel before the swap takes the new one away again and leaves the destination as it was.
    private static void PlaceLink(LinkInfo link, string destination, CancellationToken token)
    {
        var temp = Archives.TempBeside(destination);
        Links.Make(link, temp, Path.GetFileName(destination));
        try
        {
            token.ThrowIfCancellationRequested();
            PutInPlace(temp, destination);
        }
        catch (Exception e) when (e is not Committed)
        {
            try { if (Links.AttributesOf(temp) != null) Links.Remove(temp); }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    // The new one is in place, but what it replaced couldn't be removed. Nothing is to be undone after this.
    private sealed class Committed(string message, Exception inner) : IOException(message, inner);

    // Puts ready, which sits beside destination, in its place. Whatever was there is moved aside first and
    // removed only once the new one is in, or put back if it can't be. A real folder is never replaced.
    private static void PutInPlace(string ready, string destination)
    {
        if (Links.AttributesOf(destination) is not { } there)
        {
            Links.Rename(ready, destination);
            return;
        }
        if (there.HasFlag(FileAttributes.Directory) && Links.Read(destination) is not { Kind: LinkKind.Symlink or LinkKind.Junction })
            throw new IOException($"{destination} is a folder, so it wasn't replaced.");
        var aside = Archives.TempBeside(destination);
        Links.Rename(destination, aside);
        try { Links.Rename(ready, destination); }
        catch (Exception e)
        {
            PutBack(aside, destination, e);
            throw;
        }
        try { Links.Remove(aside); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new Committed($"{Path.GetFileName(destination)} was replaced, but the one it replaced couldn't be removed. It is at {aside}.", e);
        }
    }

    // After cause, puts from back as to. When even that fails, the message says where it is now, as well as what went wrong first.
    private static void PutBack(string from, string to, Exception cause)
    {
        try { Links.Rename(from, to); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"{cause.Message} Then {Path.GetFileName(to)} couldn't be put back where it was: it is at {from}.", e);
        }
    }

    // False when it was skipped. Step says whether it's a copy or part of a move, for trying it again.
    private static bool CopyFile(string source, string target, Operation op, FailedStep step = FailedStep.Copy)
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
        if (op.Try(info.Name, () => WriteCopy(info, destination, op), new FailedItem(step, info.FullName, destination))) return true;
        op.Bytes(info.Length);
        op.FileDone();
        return false;
    }

    // Written beside the destination and swapped in only once whole, so a failure or Cancel leaves
    // whatever was there before as it was.
    private static void WriteCopy(FileInfo info, string destination, Operation op)
    {
        op.Starting(info.Name);
        op.Token.ThrowIfCancellationRequested();
        var temp = Archives.TempBeside(destination);
        try
        {
            using (var from = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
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
                // Temp is beside the destination, so this is only ever a rename.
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
    }

    private static void MoveFile(string source, string target, Operation op)
    {
        op.Token.ThrowIfCancellationRequested();
        var info = new FileInfo(source);
        var existing = Identity(target);
        // Already there under another path: moving it onto itself would only risk it.
        if (existing != null && existing == Identity(source))
        {
            op.Bytes(info.Length);
            op.FileDone();
            return;
        }
        // Another volume, by where the destination folder really is: a drive mounted in a folder, or a junction to
        // one, can sit under the same letter. Windows would copy there behind the scenes and replace what's in the
        // way before the copy is whole, so it's copied the staged way instead and the original deleted after.
        if (!SameVolume(source, Path.GetDirectoryName(target)!))
        {
            if (CopyFile(source, target, op, FailedStep.Move))
            {
                op.Token.ThrowIfCancellationRequested();
                // Skipped, the original stays: the copy is already there.
                op.Try(info.Name, () => DeleteFile(source), new FailedItem(FailedStep.RemoveOriginal, source, target));
            }
            return;
        }
        if (Resolve(info, target, op) is not { } destination)
        {
            op.Bytes(info.Length);
            op.FileDone();
            return;
        }
        op.Starting(info.Name);
        op.Token.ThrowIfCancellationRequested();
        var size = info.Length;
        ClearReadOnly(destination);
        // A rename only: never Windows' copy behind the scenes.
        var renamed = false;
        if (!op.Try(info.Name, () => renamed = Links.TryRename(source, destination, replace: true), new FailedItem(FailedStep.Move, source, destination)) || renamed)
        {
            op.Bytes(size);
            op.FileDone();
            return;
        }
        // On another volume after all.
        if (!op.Try(info.Name, () => WriteCopy(info, destination, op), new FailedItem(FailedStep.Move, source, destination)))
        {
            op.Bytes(size);
            op.FileDone();
            return;
        }
        op.Token.ThrowIfCancellationRequested();
        op.Try(info.Name, () => DeleteFile(source), new FailedItem(FailedStep.RemoveOriginal, source, destination));
    }

    private static void MoveFolder(string source, string target, Operation op)
    {
        op.Token.ThrowIfCancellationRequested();
        if (Links.AttributesOf(target) != null)
        {
            // Never merged into a link, which would write through it into the folder it leads to.
            if (!IsRealFolder(target)) target = PathRules.FreeName(Path.GetDirectoryName(target)!, Path.GetFileName(target));
            // The source itself, reached by another path: it is already where it's going, and merging it into itself
            // would only empty it and then delete it.
            else if (SameFolder(source, target) ?? throw new IOException($"Couldn't tell whether {target} is {Path.GetFileName(source)} itself, so it wasn't moved."))
            {
                Done(op, Tally(source, op.Token));
                return;
            }
        }
        // The quick way: one rename, when nothing is in the way. Under the same root Windows still has the last
        // word, since a drive mounted in a folder is another volume.
        if (Links.AttributesOf(target) == null && SameVolume(source, Path.GetDirectoryName(target)!))
        {
            op.Starting(Path.GetFileName(source));
            // Counted before the rename, so Cancel while counting comes before anything moves and never after.
            var tally = Tally(source, op.Token);
            op.Token.ThrowIfCancellationRequested();
            // Something inside in use stops the one rename; then it goes piece by piece, so only that file is asked about.
            try
            {
                if (Links.TryRename(source, target))
                {
                    Done(op, tally);
                    return;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && op.HandlesTrouble) { }
        }
        // Otherwise piece by piece, merging into what's there. The source goes only once it's empty,
        // so anything skipped stays where it was.
        Directory.CreateDirectory(target);
        foreach (var info in new DirectoryInfo(source).EnumerateFileSystemInfos("*", Shallow).OrderBy(i => i is FileInfo).ToList())
        {
            var to = Path.Combine(target, info.Name);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && Links.Read(info.FullName) is { } link) MoveLink(info.FullName, link, to, op);
            else if (info is DirectoryInfo) MoveFolder(info.FullName, to, op);
            else MoveFile(info.FullName, to, op);
        }
        // A folder still in use (a window open in it, say) stays and goes on the list like any file.
        if (!Directory.EnumerateFileSystemEntries(source).Any())
            op.Try(Path.GetFileName(source), () =>
            {
                new DirectoryInfo(source).Attributes = FileAttributes.Directory;
                Directory.Delete(source);
            }, new FailedItem(FailedStep.RemoveOriginal, source, target));
    }

    // What Measure counted in a folder: each file, and each link as one item of no bytes.
    private static (int Items, long Bytes) Tally(string folder, CancellationToken token)
    {
        int items = 0;
        long bytes = 0;
        foreach (var info in Walk(new DirectoryInfo(folder), token))
        {
            var link = IsLink(info);
            if (info is not FileInfo && !link) continue;
            items++;
            if (!link && info is FileInfo file) bytes += file.Length;
        }
        return (items, bytes);
    }

    // Reported as done without checking for Cancel: by now they are.
    private static void Done(Operation op, (int Items, long Bytes) tally)
    {
        op.Bytes(tally.Bytes);
        for (var i = 0; i < tally.Items; i++) op.FileDone();
    }

    // Where to write, or null to skip. Only asks when something is really in the way.
    private static string? Resolve(FileInfo source, string target, Operation op)
    {
        if (Directory.Exists(target)) return PathRules.FreeName(Path.GetDirectoryName(target)!, Path.GetFileName(target));
        if (!File.Exists(target)) return target;
        var existing = new FileInfo(target);
        return op.Decide(new ConflictInfo(target, source.Name, source.Length, source.LastWriteTime, existing.Length, existing.LastWriteTime));
    }

    // Whether the entry at source (itself, not where a link leads) is on the same volume as the folder, where that
    // folder really is: a junction or a drive mounted in a folder can put another volume under the same letter.
    // When that can't be told, it's taken as another volume, which only means the slower, staged way.
    private static bool SameVolume(string source, string folder)
    {
        if (!OperatingSystem.IsWindows())
            return string.Equals(Path.GetPathRoot(Path.GetFullPath(source)), Path.GetPathRoot(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase);
        return Links.Id(source, own: true) is { } from && Links.Id(folder, own: false) is { } to && from.Volume == to.Volume;
    }

    // A link's own flag, not its target's.
    private static void ClearReadOnly(string path)
    {
        if (File.Exists(path) && Links.AttributesOf(path) is { } attributes && attributes.HasFlag(FileAttributes.ReadOnly))
            Links.SetOwnAttributes(path, attributes & ~FileAttributes.ReadOnly);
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
            Links.Remove(path);
            return;
        }
        foreach (var info in Walk(root, CancellationToken.None))
        {
            if (info is FileInfo) ClearReadOnly(info.FullName);
            else if (IsLink(info)) Links.Remove(info.FullName);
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
    internal static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out FileInformation information);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal struct FileInformation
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

    // Windows' own Recycle Bin move, without its error boxes: a file in use comes back as an IOException,
    // so the job can ask about it (and skip the rest like it) itself. Something too big for the bin still
    // gets Windows' warning before it would go for good.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Recycle(string path)
    {
        if (!Directory.Exists(path) && !File.Exists(path)) return;
        var (code, aborted) = ShellRecycle([path]);
        // Aborted with no error: the warning that it would go for good was turned down, so it stays.
        if (code == 0 && aborted) throw new IOException("Too big for the Recycle Bin, and not deleted for good.");
        if (code == 0) return;
        throw code == 5 ? new UnauthorizedAccessException(new System.ComponentModel.Win32Exception(code).Message)
            : code < 0x71 ? new IOException(new System.ComponentModel.Win32Exception(code).Message, unchecked((int)0x80070000) | code)
            : new IOException($"Windows couldn't move it to the Recycle Bin (error 0x{code:X}).");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (int Code, bool Aborted) ShellRecycle(IEnumerable<string> paths)
    {
        const ushort silent = 0x4, noConfirmation = 0x10, allowUndo = 0x40, noErrorUi = 0x400, wantNukeWarning = 0x4000;
        var request = new ShFileOp { Func = 3, From = string.Concat(paths.Select(p => Path.GetFullPath(p) + "\0")), Flags = silent | noConfirmation | allowUndo | noErrorUi | wantNukeWarning };
        var code = SHFileOperation(ref request);
        return (code, request.AnyAborted);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct ShFileOp
    {
        public IntPtr Owner;
        public uint Func;
        public string From;
        public string? To;
        public ushort Flags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] public bool AnyAborted;
        public IntPtr Mappings;
        public string? Title;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOp request);
}
