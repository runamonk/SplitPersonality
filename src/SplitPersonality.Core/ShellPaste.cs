using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace SplitPersonality.Core;

// Files on the clipboard as names and contents rather than paths, the way Remote Desktop and Outlook put them there.
// SP reads the list and the contents itself and writes them like any copy, with its own progress, Pause and Cancel.
public static class ShellPaste
{
    private const int HGlobal = 1, IStreamMedium = 4, ContentAspect = 1;
    private const uint FlagAttributes = 0x4, FlagCreated = 0x8, FlagWritten = 0x20, FlagSize = 0x40;
    private const int DescriptorSize = 592;

    public static bool HasVirtualFiles() =>
        OperatingSystem.IsWindows() && IsClipboardFormatAvailable(RegisterClipboardFormat("FileGroupDescriptorW"));

    // Done on a thread of its own, which the clipboard's data belongs to: over Remote Desktop each piece is fetched
    // as it is read, and that takes as long as the files take to come across. The caller waits for the whole copy.
    // The clipboard is taken first thing, so it's what was there when Paste was chosen.
    public static Task PasteInto(string folder, Operation op) => Run(() =>
    {
        op.Token.ThrowIfCancellationRequested();
        if (OleGetClipboard(out var data) != 0 || data == null) throw new IOException("The clipboard couldn't be read.");
        try { Copy(data, folder, op); }
        finally { if (OperatingSystem.IsWindows()) Marshal.ReleaseComObject(data); }
    });

    // One file or folder in the list, with what the list says about it. Index is where its contents are asked for.
    internal sealed record Entry(string Name, bool IsFolder, long? Size, DateTime? Created, DateTime? Written, FileAttributes? Attributes, int Index);

    internal static void Copy(ComDataObject data, string destination, Operation op)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (!Directory.Exists(root)) throw new IOException($"The folder {destination} isn't there any more.");
        var entries = Describe(data);
        // Every name is looked at before anything is written: one that would land outside the folder stops it all.
        var targets = entries.Select(e => Target(root, e.Name)).ToList();
        op.FilesTotal = entries.Count(e => !e.IsFolder);
        op.BytesTotal = entries.Where(e => !e.IsFolder).Sum(e => e.Size ?? 0);
        // Remote Desktop fetches in the background when told a copy has started, as Explorer does.
        var async = data as IDataObjectAsyncCapability;
        if (async != null && (async.GetAsyncMode(out var mode) != 0 || mode == 0)) async = null;
        async?.StartOperation(IntPtr.Zero);
        var result = 0;
        try
        {
            for (var i = 0; i < entries.Count; i++)
            {
                op.Token.ThrowIfCancellationRequested();
                var entry = entries[i];
                var target = targets[i];
                if (entry.IsFolder)
                {
                    Archives.Below(root, target, create: true, "pasting", "pasted");
                    continue;
                }
                Archives.Below(root, Path.GetDirectoryName(target)!, create: true, "pasting", "pasted");
                Archives.NotAFolder(target, entry.Name, "pasted");
                if (File.Exists(target))
                {
                    var existing = new FileInfo(target);
                    if (op.Decide(new ConflictInfo(target, Path.GetFileName(target), entry.Size, entry.Written?.ToLocalTime(),
                            existing.Length, existing.LastWriteTime)) is not { } decided)
                    {
                        op.Bytes(entry.Size ?? 0);
                        op.FileDone();
                        continue;
                    }
                    target = decided;
                }
                op.Starting(Path.GetFileName(target));
                // Written beside the target and swapped in only once whole, so a failure or Cancel leaves what was there.
                var temp = Archives.TempBeside(target);
                try
                {
                    long written;
                    using (var to = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                        written = Contents(data, entry, to, op);
                    op.Token.ThrowIfCancellationRequested();
                    // A connection that drops part way can end a stream early: what came isn't swapped in for what was there.
                    if (entry.Size is { } expected && written != expected)
                        throw new IOException($"{entry.Name} came across incomplete ({SizeText.Short(written)} of {SizeText.Short(expected)}), so it wasn't pasted.");
                    if (File.Exists(target)) Links.SetOwnAttributes(target, FileAttributes.Normal);
                    File.Move(temp, target, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(temp)) File.Delete(temp); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
                try
                {
                    if (entry.Written is { } written) File.SetLastWriteTimeUtc(target, written);
                    if (entry.Created is { } created) File.SetCreationTimeUtc(target, created);
                    const FileAttributes kept = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive;
                    if (entry.Attributes is { } attributes && (attributes & kept) != 0) File.SetAttributes(target, attributes & kept);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                op.FileDone();
            }
        }
        catch (Exception e)
        {
            result = e is OperationCanceledException ? unchecked((int)0x800704C7) : unchecked((int)0x80004005); // cancelled, failed
            throw;
        }
        finally { async?.EndOperation(result, IntPtr.Zero, 1); }
    }

    // Where a name from the list goes. Names are relative, folders split by backslashes; one that is rooted or climbs
    // out of the folder is refused.
    private static string Target(string root, string name)
    {
        var relative = name.Replace('/', '\\').TrimStart('\\');
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.Split('\\').Contains("..") || !PathRules.IsSameOrDescendant(full, root) || PathRules.AreEqual(full, root))
            throw new IOException($"\"{name}\" on the clipboard would land outside {root}, so nothing was pasted.");
        return full;
    }

    // The list of files: FileGroupDescriptorW is a count followed by one fixed-size FILEDESCRIPTORW each.
    internal static List<Entry> Describe(ComDataObject data)
    {
        var format = Format("FileGroupDescriptorW", -1, HGlobal);
        data.GetData(ref format, out var medium);
        try
        {
            if (medium.tymed != (TYMED)HGlobal) throw new IOException("The clipboard's list of files came in a form SP can't read.");
            var size = (long)GlobalSize(medium.unionmember);
            var at = GlobalLock(medium.unionmember);
            if (at == IntPtr.Zero) throw new IOException("The clipboard's list of files couldn't be read.");
            try
            {
                var count = Marshal.ReadInt32(at);
                if (count < 0 || 4 + (long)count * DescriptorSize > size) throw new IOException("The clipboard's list of files is damaged.");
                var entries = new List<Entry>(count);
                for (var i = 0; i < count; i++)
                {
                    var d = at + 4 + i * DescriptorSize;
                    var flags = (uint)Marshal.ReadInt32(d);
                    var attributes = (FileAttributes)Marshal.ReadInt32(d + 36);
                    DateTime? Time(int offset) => Marshal.ReadInt64(d + offset) is var t and > 0 ? DateTime.FromFileTimeUtc(t) : null;
                    var name = Marshal.PtrToStringUni(d + 72, 260).Split('\0')[0];
                    entries.Add(new Entry(name,
                        (flags & FlagAttributes) != 0 && attributes.HasFlag(FileAttributes.Directory),
                        (flags & FlagSize) != 0 ? (long)(uint)Marshal.ReadInt32(d + 64) << 32 | (uint)Marshal.ReadInt32(d + 68) : null,
                        (flags & FlagCreated) != 0 ? Time(40) : null,
                        (flags & FlagWritten) != 0 ? Time(56) : null,
                        (flags & FlagAttributes) != 0 ? attributes : null,
                        i));
                }
                return entries;
            }
            finally { GlobalUnlock(medium.unionmember); }
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    // One file's contents, as a stream (read piece by piece, so progress, Pause and Cancel work) or a block of memory.
    // Returns how much came.
    private static long Contents(ComDataObject data, Entry entry, Stream to, Operation op)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        long total = 0;
        var format = Format("FileContents", entry.Index, IStreamMedium | HGlobal);
        data.GetData(ref format, out var medium);
        try
        {
            if (medium.tymed == (TYMED)IStreamMedium)
            {
                var stream = (IStream)Marshal.GetObjectForIUnknown(medium.unionmember);
                var buffer = new byte[1 << 20];
                var read = Marshal.AllocCoTaskMem(4);
                try
                {
                    while (true)
                    {
                        op.WaitWhilePaused();
                        op.Token.ThrowIfCancellationRequested();
                        stream.Read(buffer, buffer.Length, read);
                        var count = Marshal.ReadInt32(read);
                        if (count <= 0) break;
                        to.Write(buffer, 0, count);
                        op.Bytes(count, copied: true);
                        total += count;
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(read);
                    Marshal.ReleaseComObject(stream);
                }
            }
            else if (medium.tymed == (TYMED)HGlobal)
            {
                // A block can be bigger than what it holds, so the list's size wins when it gives one.
                var size = Math.Min(entry.Size ?? long.MaxValue, (long)GlobalSize(medium.unionmember));
                if (size == 0) return 0;
                var at = GlobalLock(medium.unionmember);
                if (at == IntPtr.Zero) throw new IOException($"Can't read {entry.Name} from the clipboard.");
                try
                {
                    var buffer = new byte[1 << 20];
                    for (long done = 0; done < size;)
                    {
                        op.WaitWhilePaused();
                        op.Token.ThrowIfCancellationRequested();
                        var count = (int)Math.Min(buffer.Length, size - done);
                        Marshal.Copy(at + (nint)done, buffer, 0, count);
                        to.Write(buffer, 0, count);
                        op.Bytes(count, copied: true);
                        done += count;
                    }
                    total = size;
                }
                finally { GlobalUnlock(medium.unionmember); }
            }
            else throw new IOException($"{entry.Name} came in a form SP can't read.");
        }
        finally { ReleaseStgMedium(ref medium); }
        return total;
    }

    private static FORMATETC Format(string name, int index, int media) => new()
    {
        cfFormat = unchecked((short)RegisterClipboardFormat(name)), dwAspect = (DVASPECT)ContentAspect, lindex = index, tymed = (TYMED)media
    };

    // Each paste on an STA thread of its own (the clipboard's data belongs to the thread that took it), so one that is
    // paused or asking about a conflict never holds up another, and each takes the clipboard as it was when asked.
    internal static Task Run(Action action)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            OleInitialize(IntPtr.Zero);
            try
            {
                action();
                done.TrySetResult();
            }
            catch (Exception e) { done.TrySetException(e is COMException ? new IOException(e.Message, e) : e); }
            finally { OleUninitialize(); }
        }) { IsBackground = true, Name = "Paste" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    // Remote Desktop's clipboard data offers this: told a copy has started, it fetches without holding up the caller.
    [ComImport, Guid("3D8B0590-F691-11d2-8EA9-006097DF5BD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataObjectAsyncCapability
    {
        [PreserveSig] int SetAsyncMode(int async);
        [PreserveSig] int GetAsyncMode(out int async);
        [PreserveSig] int StartOperation(IntPtr context);
        [PreserveSig] int InOperation(out int busy);
        [PreserveSig] int EndOperation(int result, IntPtr context, uint effects);
    }




    [DllImport("ole32.dll")]
    private static extern int OleGetClipboard([MarshalAs(UnmanagedType.Interface)] out ComDataObject data);

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(IntPtr reserved);

    [DllImport("ole32.dll")]
    private static extern void OleUninitialize();

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr memory);

    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr memory);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string format);

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

}
