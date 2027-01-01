using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace SplitPersonality.Core;

// Phones, watches and cameras that connect over MTP. They have no drive letter, so they are reached through
// the Windows shell, the way Explorer's This PC does, and copies to and from them go through Windows' own
// copy engine, which knows how to talk to them. A device path here is the shell's item ID written out as text
// ("shell:" and base64): the shell's text names for things on a device don't always find them again.
// Shell calls run on a thread of their own, because the shell wants a single-threaded apartment.
public static class Devices
{
    private const string ThisPc = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    private const uint SfgaoFolder = 0x20000000, SfgaoFileSystem = 0x40000000, SfgaoStream = 0x00400000;
    private const uint SigdnNormalDisplay = 0, SigdnDesktopAbsoluteParsing = 0x80028000;
    private const uint FofNoConfirmation = 0x10, FofNoConfirmMkdir = 0x200, FofAllowUndo = 0x40;
    private static readonly Guid EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
    private static readonly Guid PropertyFormat = new("B725F130-47EF-101A-A5F1-02608C9EEBAC");
    private static readonly Guid FileNameFormat = new("41CF5AE0-F75A-4806-BD87-59C7D9248EB9");

    private const string Prefix = "shell:";

    // shell:Downloads and the like are folders on disk, not devices.
    public static bool IsDevicePath(string path) => path.StartsWith(Prefix, StringComparison.Ordinal) && !KnownFolders.IsKnown(path);

    // The devices plugged in now: This PC's entries that aren't drives on disk but lead to a USB device.
    public static List<FileEntry> List() => Sta(() => Children(ThisPc)
        .Where(c => (c.Attributes & SfgaoFolder) != 0 && (c.Attributes & SfgaoFileSystem) == 0 && c.Parsing.Contains(@"\\?\", StringComparison.Ordinal))
        .Select(c => new FileEntry(c.Name, c.Path, true, IsDrive: true, Note: "Portable device"))
        .ToList());

    // Computers network discovery finds, as \\NAME. Slow: discovery can take half a minute.
    // Nothing waits on it, so it doesn't keep the app open either.
    internal static List<string> NetworkServers() => Sta(() => Children("::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}")
        .Select(c => c.Parsing).Where(p => p.StartsWith(@"\\", StringComparison.Ordinal) && PathRules.IsServer(p)).ToList(), background: true);

    // What one folder on a device holds.
    public static List<FileEntry> Folder(string path) => Sta(() => Children(path)
        .Select(c => new FileEntry(c.Name, c.Path, (c.Attributes & SfgaoFolder) != 0 && (c.Attributes & SfgaoStream) == 0, c.Size, c.Modified))
        .ToList());

    // Sources and destination can each be on disk or on a device. Windows shows its own progress and asks
    // about names already there. False when it was cancelled.
    public static bool Transfer(IReadOnlyList<string> sources, string destination, bool move, IntPtr owner) => Operate(owner, FofNoConfirmMkdir | FofAllowUndo, op =>
    {
        var folder = Item(destination);
        foreach (var source in sources)
        {
            if (move) op.MoveItem(Item(source), folder, null, IntPtr.Zero);
            else op.CopyItem(Item(source), folder, null, IntPtr.Zero);
        }
    });

    // Gone for good: devices have no Recycle Bin. The caller asks first.
    public static bool Delete(IReadOnlyList<string> items, IntPtr owner) => Operate(owner, FofNoConfirmation, op =>
    {
        foreach (var item in items) op.DeleteItem(Item(item), IntPtr.Zero);
    });

    public static void Rename(string item, string name, IntPtr owner) => Operate(owner, 0, op => op.RenameItem(Item(item), name, IntPtr.Zero));

    public static void NewFolder(string folder, string name, IntPtr owner) =>
        Operate(owner, 0, op => op.NewItem(Item(folder), (uint)FileAttributes.Directory, name, null, IntPtr.Zero));

    private static bool Operate(IntPtr owner, uint flags, Action<IFileOperation> queue) => Sta(() =>
    {
        var op = (IFileOperation)new FileOperation();
        try
        {
            if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
            op.SetOperationFlags(flags);
            queue(op);
            op.PerformOperations();
            op.GetAnyOperationsAborted(out var aborted);
            return !aborted;
        }
        // Cancelling in Windows' own window: the copy engine's cancel, or plain "cancelled".
        catch (COMException e) when ((uint)e.HResult is 0x80270000 or 0x800704C7) { return false; }
        finally { if (OperatingSystem.IsWindows()) Marshal.ReleaseComObject(op); }
    });

    private sealed record Child(string Name, string Path, string Parsing, uint Attributes, long? Size, DateTime? Modified);

    private static List<Child> Children(string path)
    {
        var children = new List<Child>();
        var bhid = EnumItems;
        var iid = typeof(IEnumShellItems).GUID;
        var parent = Item(path);
        using var releaseParent = new ShellReference(parent);
        parent.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out var found);
        using var releaseItems = new ShellReference(found);
        var items = (IEnumShellItems)found;
        while (items.Next(1, out var item, out var fetched) == 0 && fetched == 1)
        {
            using var releaseItem = new ShellReference(item);
            item.GetAttributes(SfgaoFolder | SfgaoFileSystem | SfgaoStream, out var attributes);
            long? size = null;
            DateTime? modified = null;
            // The display name drops extensions when Explorer hides them; the file name keeps them.
            var name = Name(item, SigdnNormalDisplay);
            if (item is IShellItem2 more)
            {
                var nameKey = new PropertyKey(FileNameFormat, 100);
                if (more.GetString(ref nameKey, out var pointer) == 0)
                {
                    try { if (Marshal.PtrToStringUni(pointer) is { Length: > 0 } fileName) name = fileName; }
                    finally { Marshal.FreeCoTaskMem(pointer); }
                }
                var sizeKey = new PropertyKey(PropertyFormat, 12);
                if (more.GetUInt64(ref sizeKey, out var bytes) == 0) size = (long)bytes;
                var dateKey = new PropertyKey(PropertyFormat, 14);
                if (more.GetFileTime(ref dateKey, out var time) == 0 && time != 0) modified = DateTime.FromFileTime(time);
            }
            children.Add(new Child(name, PathOf(item), Name(item, SigdnDesktopAbsoluteParsing), attributes, size, modified));
        }
        return children;
    }

    private readonly struct ShellReference(object value) : IDisposable
    {
        public void Dispose()
        {
            if (OperatingSystem.IsWindows()) Marshal.ReleaseComObject(value);
        }
    }

    private static string Name(IShellItem item, uint kind)
    {
        item.GetDisplayName(kind, out var pointer);
        try { return Marshal.PtrToStringUni(pointer) ?? ""; }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }

    private static string PathOf(IShellItem item)
    {
        if (SHGetIDListFromObject(item, out var list) != 0) return "";
        try
        {
            var bytes = new byte[ILGetSize(list)];
            Marshal.Copy(list, bytes, 0, bytes.Length);
            return Prefix + Convert.ToBase64String(bytes);
        }
        finally { Marshal.FreeCoTaskMem(list); }
    }

    // A device path back to its shell item, or a path on disk to its own.
    private static IShellItem Item(string path)
    {
        var iid = typeof(IShellItem).GUID;
        int result;
        IShellItem? item;
        if (IsDevicePath(path))
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(path[Prefix.Length..]); }
            catch (FormatException e) { throw new IOException("Invalid device path.", e); }
            var offset = 0;
            while (true)
            {
                if (offset > bytes.Length - 2) throw new IOException("Invalid device path.");
                var size = BitConverter.ToUInt16(bytes, offset);
                if (size == 0 && offset == bytes.Length - 2) break;
                if (size < 2 || size > bytes.Length - offset - 2) throw new IOException("Invalid device path.");
                offset += size;
            }
            var list = Marshal.AllocCoTaskMem(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, list, bytes.Length);
                result = SHCreateItemFromIDList(list, ref iid, out item);
            }
            finally { Marshal.FreeCoTaskMem(list); }
        }
        else result = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item);
        if (result != 0 || item == null) throw new IOException(IsDevicePath(path) ? "The device isn't there any more, or it's locked." : $"Can't find {path}.");
        return item;
    }

    // Runs shell work on a thread of its own and hands back what it made, or what it threw.
    // Shell errors become IOExceptions with Windows' own wording.
    private static T Sta<T>(Func<T> work, bool background = false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Devices are reached through the Windows shell.");
        T result = default!;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (COMException e) { error = ExceptionDispatchInfo.Capture(new IOException(e.Message, e)); }
            catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = background;
        thread.Start();
        thread.Join();
        error?.Throw();
        return result;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [DllImport("shell32.dll")]
    private static extern int SHCreateItemFromIDList(IntPtr list, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [DllImport("shell32.dll")]
    private static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object item, out IntPtr list);

    [DllImport("shell32.dll")]
    private static extern uint ILGetSize(IntPtr list);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid format, uint id)
    {
        public Guid Format = format;
        public uint Id = id;
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object found);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint kind, out IntPtr name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
    }

    // IShellItem's methods come first again: COM interop doesn't follow interface inheritance. Unused ones are placeholders.
    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName();
        void GetAttributes();
        void Compare();
        void GetPropertyStore();
        void GetPropertyStoreWithCreateObject();
        void GetPropertyStoreForKeys();
        void GetPropertyDescriptionList();
        void Update();
        void GetProperty();
        void GetCLSID();
        [PreserveSig] int GetFileTime(ref PropertyKey key, out long time);
        void GetInt32();
        [PreserveSig] int GetString(ref PropertyKey key, out IntPtr value);
        void GetUInt32();
        [PreserveSig] int GetUInt64(ref PropertyKey key, out ulong value);
        void GetBool();
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, [MarshalAs(UnmanagedType.Interface)] out IShellItem item, out uint fetched);
    }

    [ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
    private class FileOperation;

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise();
        void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage();
        void SetProgressDialog();
        void SetProperties();
        void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem();
        void ApplyPropertiesToItems();
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
        void RenameItems();
        void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        void MoveItems();
        void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        void CopyItems();
        void DeleteItem(IShellItem item, IntPtr sink);
        void DeleteItems();
        void NewItem(IShellItem folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IntPtr sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
