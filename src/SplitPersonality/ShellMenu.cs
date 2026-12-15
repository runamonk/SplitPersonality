using System.Runtime.InteropServices;

namespace SplitPersonality;

// Windows' own right-click menu for files and folders, the one Explorer shows: what other programs add
// (7-Zip, Git, Open with Code, Scan with…) comes with it. Submenus such as Send to and Open with draw
// themselves, so while the menu is up the window's messages are passed to them first.
internal static class ShellMenu
{
    // Shows it at the mouse for these items, which must all be in one folder. Extended adds what
    // Shift+right-click adds in Explorer. Returns false when Windows couldn't make a menu for them.
    public static bool Show(IntPtr window, IReadOnlyList<string> paths, bool extended)
    {
        if (paths.Count == 0) return false;
        var absolute = new List<IntPtr>();
        IShellFolder? parent = null;
        IContextMenu? menu = null;
        var handle = IntPtr.Zero;
        try
        {
            var children = new IntPtr[paths.Count];
            for (var i = 0; i < paths.Count; i++)
            {
                if (SHParseDisplayName(paths[i], IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero) return false;
                absolute.Add(pidl);
                var shellFolder = typeof(IShellFolder).GUID;
                if (SHBindToParent(pidl, ref shellFolder, out var folder, out children[i]) != 0) return false;
                // Every item gets the same parent; the first one's is kept.
                if (parent == null) parent = (IShellFolder)folder;
                else Marshal.ReleaseComObject(folder);
            }
            var contextMenu = typeof(IContextMenu).GUID;
            if (parent!.GetUIObjectOf(window, (uint)children.Length, children, ref contextMenu, IntPtr.Zero, out var ui) != 0) return false;
            menu = (IContextMenu)ui;
            handle = CreatePopupMenu();
            const uint normal = 0, extendedVerbs = 0x100;
            if (menu.QueryContextMenu(handle, 0, First, Last, normal | (extended ? extendedVerbs : 0)) < 0) return false;
            GetCursorPos(out var at);
            var chosen = WithMenuMessages(window, menu, () =>
                TrackPopupMenuEx(handle, 0x0100 /* return the choice */ | 0x0002 /* right button too */, at.X, at.Y, window, IntPtr.Zero));
            if (chosen >= First)
            {
                var invoke = new InvokeInfo
                {
                    Size = Marshal.SizeOf<InvokeInfo>(), Mask = 0x4000 /* unicode */ | 0x20000000 /* at a point */,
                    Window = window, Verb = chosen - (int)First, VerbW = chosen - (int)First, Show = 1,
                    Directory = Path.GetDirectoryName(paths[0]), DirectoryW = Path.GetDirectoryName(paths[0]), At = at
                };
                menu.InvokeCommand(ref invoke);
            }
            return true;
        }
        catch (COMException) { return false; }
        finally
        {
            if (handle != IntPtr.Zero) DestroyMenu(handle);
            if (menu != null) Marshal.ReleaseComObject(menu);
            if (parent != null) Marshal.ReleaseComObject(parent);
            foreach (var pidl in absolute) Marshal.FreeCoTaskMem(pidl);
        }
    }

    private const uint First = 1, Last = 0x7FFF;

    // While the menu is open, the window's messages go past the menu first, so its own submenus can fill and draw.
    private static int WithMenuMessages(IntPtr window, IContextMenu menu, Func<int> track)
    {
        var two = menu as IContextMenu2;
        var three = menu as IContextMenu3;
        IntPtr previous = IntPtr.Zero;
        WindowProc procedure = (hwnd, message, wParam, lParam) =>
        {
            if (message is 0x0117 /* init popup */ or 0x002B /* draw item */ or 0x002C /* measure item */ or 0x0120 /* menu char */)
            {
                if (three != null && three.HandleMenuMsg2(message, wParam, lParam, out var result) == 0) return result;
                if (two != null && message != 0x0120 && two.HandleMenuMsg(message, wParam, lParam) == 0) return IntPtr.Zero;
            }
            return CallWindowProc(previous, hwnd, message, wParam, lParam);
        };
        previous = SetWindowLongPtr(window, -4 /* window procedure */, Marshal.GetFunctionPointerForDelegate(procedure));
        try { return track(); }
        finally
        {
            SetWindowLongPtr(window, -4, previous);
            GC.KeepAlive(procedure);
        }
    }

    private delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct InvokeInfo
    {
        public int Size;
        public int Mask;
        public IntPtr Window;
        public nint Verb;
        [MarshalAs(UnmanagedType.LPStr)] public string? Parameters;
        [MarshalAs(UnmanagedType.LPStr)] public string? Directory;
        public int Show;
        public int HotKey;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.LPStr)] public string? Title;
        public nint VerbW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ParametersW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? DirectoryW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? TitleW;
        public Point At;
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        void ParseDisplayName(IntPtr window, IntPtr bind, [MarshalAs(UnmanagedType.LPWStr)] string name, out uint eaten, out IntPtr pidl, ref uint attributes);
        void EnumObjects(IntPtr window, int flags, out IntPtr list);
        void BindToObject(IntPtr pidl, IntPtr bind, ref Guid id, out IntPtr result);
        void BindToStorage(IntPtr pidl, IntPtr bind, ref Guid id, out IntPtr result);
        [PreserveSig] int CompareIDs(IntPtr how, IntPtr first, IntPtr second);
        void CreateViewObject(IntPtr owner, ref Guid id, out IntPtr result);
        void GetAttributesOf(uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, ref uint attributes);
        [PreserveSig] int GetUIObjectOf(IntPtr owner, uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, ref Guid id, IntPtr reserved,
            [MarshalAs(UnmanagedType.Interface)] out object result);
        void GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr name);
        void SetNameOf(IntPtr window, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IntPtr result);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(nint command, uint type, IntPtr reserved, IntPtr name, uint size);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(nint command, uint type, IntPtr reserved, IntPtr name, uint size);
        [PreserveSig] int HandleMenuMsg(uint message, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(nint command, uint type, IntPtr reserved, IntPtr name, uint size);
        [PreserveSig] int HandleMenuMsg(uint message, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint message, IntPtr wParam, IntPtr lParam, out IntPtr result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr pidl, uint want, out uint attributes);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(IntPtr pidl, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out object folder, out IntPtr last);

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point at);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")] private static extern IntPtr CallWindowProc(IntPtr previous, IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
