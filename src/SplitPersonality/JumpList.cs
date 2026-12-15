using System.Runtime.InteropServices;
using System.Text;

namespace SplitPersonality;

// The taskbar button's right-click menu: recent folders, then New window and Quick open.
// Each entry runs the app again; the open copy gets the folder or request over its pipe.
internal static class JumpList
{
    // Returns the folders taken off the menu since last time: Windows only says once, so the caller forgets them.
    public static IReadOnlyList<string> Update(string app, IReadOnlyList<string> recentFolders)
    {
        var gone = new List<string>();
        if (!OperatingSystem.IsWindows()) return gone;
        ICustomDestinationList? list = null;
        try
        {
            list = (ICustomDestinationList)new DestinationList();
            var arrayId = typeof(IObjectArray).GUID;
            list.BeginList(out _, ref arrayId, out var removedObject);
            // Ones the user took off the list can't be put back, or the whole category is refused.
            var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (removedObject is IObjectArray removedArray)
            {
                removedArray.GetCount(out var count);
                var linkId = typeof(IShellLinkW).GUID;
                for (uint i = 0; i < count; i++)
                {
                    removedArray.GetAt(i, ref linkId, out var item);
                    if (item is not IShellLinkW link) continue;
                    var arguments = new StringBuilder(1024);
                    link.GetArguments(arguments, arguments.Capacity);
                    removed.Add(arguments.ToString());
                    if (recentFolders.FirstOrDefault(f => Quote(Program.OpenFolder + f).Equals(arguments.ToString(), StringComparison.OrdinalIgnoreCase)) is { } folder)
                        gone.Add(folder);
                    Marshal.ReleaseComObject(item);
                }
                Marshal.ReleaseComObject(removedArray);
            }

            var folders = (IObjectCollection)new EnumerableObjectCollection();
            foreach (var folder in recentFolders)
            {
                var arguments = Quote(Program.OpenFolder + folder);
                if (removed.Contains(arguments)) continue;
                var name = Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : folder;
                folders.AddObject(Link(app, arguments, name, folder, Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\shell32.dll"), 3));
            }
            ((IObjectArray)folders).GetCount(out var shown);
            // Refused when Windows is set not to show recent items; the tasks still go in.
            if (shown > 0)
                try { list.AppendCategory("Recent folders", (IObjectArray)folders); }
                catch (COMException) { }

            var tasks = (IObjectCollection)new EnumerableObjectCollection();
            tasks.AddObject(Link(app, Program.NewWindow, "New window", "Another window, with a single panel", app, 0));
            tasks.AddObject(Link(app, Program.QuickOpen, "Quick open…", "Open a folder by name", app, 0));
            list.AddUserTasks((IObjectArray)tasks);
            list.CommitList();
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            list?.AbortList();
            System.Diagnostics.Trace.TraceWarning("Could not update the taskbar menu: " + e.Message);
        }
        finally
        {
            if (list != null) Marshal.ReleaseComObject(list);
        }
        return gone;
    }

    // One argument, as Windows splits a command line: a trailing \ would otherwise swallow the closing quote.
    private static string Quote(string argument) => "\"" + (argument.EndsWith('\\') ? argument + "\\" : argument) + "\"";

    private static IShellLinkW Link(string app, string arguments, string title, string tip, string icon, int iconIndex)
    {
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(app);
        link.SetArguments(arguments);
        link.SetWorkingDirectory(Path.GetDirectoryName(app)!);
        link.SetDescription(tip);
        link.SetIconLocation(icon, iconIndex);
        var store = (IPropertyStore)link;
        var key = new PropertyKey { Format = new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), Id = 2 };
        var value = new PropVariant { Type = 31 /* VT_LPWSTR */, Pointer = Marshal.StringToCoTaskMemUni(title) };
        try
        {
            Marshal.ThrowExceptionForHR(store.SetValue(ref key, ref value));
            Marshal.ThrowExceptionForHR(store.Commit());
        }
        finally { PropVariantClear(ref value); }
        return link;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        public ushort Reserved1, Reserved2, Reserved3;
        public IntPtr Pointer;
        public IntPtr Extra;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("77F10CF0-3DB5-4966-B520-B7C54FD35ED6")]
    private class DestinationList;

    [ComImport, Guid("2D3468C1-36A7-43B6-AC24-D3F02FD9607A")]
    private class EnumerableObjectCollection;

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, Guid("6332DEBF-87B5-4670-90C0-5E57B408A49E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICustomDestinationList
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string id);
        void BeginList(out uint minSlots, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out object removed);
        void AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string category, IObjectArray items);
        void AppendKnownCategory(int category);
        void AddUserTasks(IObjectArray tasks);
        void CommitList();
        void GetRemovedDestinations(ref Guid id, [MarshalAs(UnmanagedType.Interface)] out object removed);
        void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string? id);
        void AbortList();
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        void GetCount(out uint count);
        void GetAt(uint index, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out object item);
    }

    [ComImport, Guid("5632B1A4-E38A-400A-928A-D4CD63230295"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectCollection
    {
        void GetCount(out uint count);
        void GetAt(uint index, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out object item);
        void AddObject([MarshalAs(UnmanagedType.Interface)] object item);
        void AddFromArray(IObjectArray items);
        void RemoveObjectAt(uint index);
        void Clear();
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr data, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
