using System.Runtime.InteropServices;
using SplitPersonality.Core;

namespace SplitPersonality;

// Windows' own right-click menu for files and folders, the one Explorer shows: what other programs add
// (7-Zip, Git, Open with Code, Scan with…) comes with it. Submenus such as Send to and Open with draw
// themselves, so while the menu is up the window's messages are passed to them first.
internal static class ShellMenu
{
    // Shows it at the mouse for these items, which must all be in one folder. Extended adds what
    // Shift+right-click adds in Explorer. Returns false when Windows couldn't make a menu for them.
    public static bool Show(IntPtr window, IReadOnlyList<string> paths, bool extended) =>
        RunMenu(window, paths, extended, null) == MenuResult.Handled;

    internal enum MenuResult { Unavailable, Handled, AlreadyPinned }

    internal static MenuResult Pin(IntPtr window, string path, bool taskbar) =>
        RunMenu(window, [path], true, taskbar);

    private static MenuResult RunMenu(IntPtr window, IReadOnlyList<string> paths, bool extended, bool? pinTaskbar)
    {
        if (!OperatingSystem.IsWindows() || paths.Count == 0) return MenuResult.Unavailable;
        var absolute = new List<IntPtr>();
        IShellFolder? parent = null;
        IContextMenu? menu = null;
        var handle = IntPtr.Zero;
        try
        {
            var children = new IntPtr[paths.Count];
            for (var i = 0; i < paths.Count; i++)
            {
                if (SHParseDisplayName(paths[i], IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero) return MenuResult.Unavailable;
                absolute.Add(pidl);
                var shellFolder = typeof(IShellFolder).GUID;
                if (SHBindToParent(pidl, ref shellFolder, out var folder, out children[i]) != 0) return MenuResult.Unavailable;
                // Every item gets the same parent; the first one's is kept.
                if (parent == null) parent = (IShellFolder)folder;
                else Marshal.ReleaseComObject(folder);
            }
            var contextMenu = typeof(IContextMenu).GUID;
            if (parent!.GetUIObjectOf(window, (uint)children.Length, children, ref contextMenu, IntPtr.Zero, out var ui) != 0) return MenuResult.Unavailable;
            menu = (IContextMenu)ui;
            handle = CreatePopupMenu();
            const uint normal = 0, extendedVerbs = 0x100;
            if (menu.QueryContextMenu(handle, 0, First, Last, normal | (extended ? extendedVerbs : 0)) < 0) return MenuResult.Unavailable;
            GetCursorPos(out var at);
            int chosen;
            if (pinTaskbar is bool taskbar)
            {
                chosen = FindPin(handle, menu, taskbar);
                if (chosen < 0) return MenuResult.AlreadyPinned;
                if (chosen == 0) return MenuResult.Unavailable;
            }
            else chosen = WithMenuMessages(window, menu, () =>
                TrackPopupMenuEx(handle, 0x0100 /* return the choice */ | 0x0002 /* right button too */, at.X, at.Y, window, IntPtr.Zero));
            if (chosen >= First)
            {
                var invoke = new InvokeInfo
                {
                    Size = Marshal.SizeOf<InvokeInfo>(), Mask = 0x4000 /* unicode */ | 0x20000000 /* at a point */,
                    Window = window, Verb = chosen - (int)First, VerbW = chosen - (int)First, Show = 1,
                    Directory = Path.GetDirectoryName(paths[0]), DirectoryW = Path.GetDirectoryName(paths[0]), At = at
                };
                if (menu.InvokeCommand(ref invoke) != 0 && pinTaskbar != null) return MenuResult.Unavailable;
            }
            return MenuResult.Handled;
        }
        catch (COMException) { return MenuResult.Unavailable; }
        finally
        {
            if (handle != IntPtr.Zero) DestroyMenu(handle);
            if (menu != null) Marshal.ReleaseComObject(menu);
            if (parent != null) Marshal.ReleaseComObject(parent);
            foreach (var pidl in absolute) Marshal.FreeCoTaskMem(pidl);
        }
    }

    private const uint First = 1, Last = 0x7FFF;

    // Use canonical verbs, not translated menu labels. Never invoke the reverse action.
    private static int FindPin(IntPtr handle, IContextMenu menu, bool taskbar)
    {
        var pin = taskbar ? "taskbarpin" : "PinToStartScreen";
        var unpin = taskbar ? "taskbarunpin" : "UnpinFromStartScreen";
        var buffer = Marshal.AllocHGlobal(256 * sizeof(char));
        try
        {
            var count = GetMenuItemCount(handle);
            for (var i = 0; i < count; i++)
            {
                var id = GetMenuItemID(handle, i);
                if (id < First || id > Last || (GetMenuState(handle, id, 0) & 3) != 0) continue;
                if (menu.GetCommandString(id - (int)First, 4 /* GCS_VERBW */, IntPtr.Zero, buffer, 256) != 0) continue;
                var verb = Marshal.PtrToStringUni(buffer);
                if (pin.Equals(verb, StringComparison.OrdinalIgnoreCase)) return id;
                if (unpin.Equals(verb, StringComparison.OrdinalIgnoreCase)) return -1;
            }
            return 0;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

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

    internal static void DragTaskbarShortcut(IntPtr window, string source)
    {
        var folder = Directory.CreateTempSubdirectory("sp-pin-");
        string? path = null;
        var accepted = false;
        try
        {
            path = Shortcuts.Create(source, folder.FullName, taskbar: true);
            var result = Drag(window, [path]) ?? throw new IOException("Windows couldn't start the drag.");
            // The taskbar may still be reading the shortcut when the drop returns.
            accepted = result != DragEffect.None;
        }
        finally
        {
            if (!accepted)
            {
                if (path != null) File.Delete(path);
                folder.Delete();
            }
        }
    }

    // Drags these items (all in one folder) out the way Explorer does, so any program that takes files from
    // Explorer takes them. A plain drop copies unless Shift or the target says otherwise; a right-button
    // drag gets Windows' own Copy here / Move here menu. Returns null when Windows couldn't make the drag.
    public static DragEffect? Drag(IntPtr window, IReadOnlyList<string> paths)
    {
        if (!OperatingSystem.IsWindows() || paths.Count == 0) return null;
        var absolute = new List<IntPtr>();
        IShellFolder? parent = null;
        object? data = null;
        try
        {
            var children = new IntPtr[paths.Count];
            for (var i = 0; i < paths.Count; i++)
            {
                if (SHParseDisplayName(paths[i], IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero) return null;
                absolute.Add(pidl);
                var shellFolder = typeof(IShellFolder).GUID;
                if (SHBindToParent(pidl, ref shellFolder, out var folder, out children[i]) != 0) return null;
                if (parent == null) parent = (IShellFolder)folder;
                else Marshal.ReleaseComObject(folder);
            }
            var dataObject = typeof(System.Runtime.InteropServices.ComTypes.IDataObject).GUID;
            if (parent!.GetUIObjectOf(window, (uint)children.Length, children, ref dataObject, IntPtr.Zero, out data) != 0) return null;
            var files = (System.Runtime.InteropServices.ComTypes.IDataObject)data;
            PreferCopy(files);
            const int copy = 1, move = 2, link = 4;
            if (SHDoDragDrop(window, files, IntPtr.Zero, copy | move | link, out var done) < 0) return null;
            return done switch { move => DragEffect.Moved, copy => DragEffect.Copied, link => DragEffect.Linked, _ => DragEffect.None };
        }
        catch (COMException) { return null; }
        finally
        {
            if (data != null) Marshal.ReleaseComObject(data);
            if (parent != null) Marshal.ReleaseComObject(parent);
            foreach (var pidl in absolute) Marshal.FreeCoTaskMem(pidl);
        }
    }

    // Explorer and most programs read this to pick the effect when no key is held.
    private static void PreferCopy(System.Runtime.InteropServices.ComTypes.IDataObject data)
    {
        // Data objects want movable memory.
        var memory = GlobalAlloc(0x0002, 4);
        if (memory == IntPtr.Zero) return;
        Marshal.WriteInt32(GlobalLock(memory), 1);
        GlobalUnlock(memory);
        var format = new System.Runtime.InteropServices.ComTypes.FORMATETC
        {
            cfFormat = (short)RegisterClipboardFormat("Preferred DropEffect"), dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT,
            lindex = -1, tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL
        };
        var medium = new System.Runtime.InteropServices.ComTypes.STGMEDIUM { tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL, unionmember = memory };
        try { data.SetData(ref format, ref medium, true); }
        catch (COMException) { GlobalFree(memory); }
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

    [DllImport("shell32.dll")]
    private static extern int SHDoDragDrop(IntPtr window, System.Runtime.InteropServices.ComTypes.IDataObject data, IntPtr source, int allowed, out int done);

    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll")] private static extern int GetMenuItemID(IntPtr menu, int index);
    [DllImport("user32.dll")] private static extern uint GetMenuState(IntPtr menu, int id, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point at);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")] private static extern IntPtr CallWindowProc(IntPtr previous, IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}

internal enum DragEffect { None, Copied, Moved, Linked }
