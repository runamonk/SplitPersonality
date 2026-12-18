using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace SplitPersonality.Core;

// Windows shortcuts (.lnk), made the way Explorer makes them.
public static class Shortcuts
{
    // Makes "<name> - Shortcut.lnk" in the folder, or "(2)" and up when that's taken. Returns its path.
    // Throws IOException, UnauthorizedAccessException or COMException.
    public static string Create(string target, string folder, bool taskbar = false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var trimmed = Path.TrimEndingDirectorySeparator(target);
        // A drive's name is its letter.
        var name = Path.GetFileName(trimmed) is { Length: > 0 } n ? n : trimmed.TrimEnd('\\', '/', ':');
        if (taskbar && IsShortcut(target)) name = Path.GetFileNameWithoutExtension(name);
        name += taskbar ? " - Taskbar" : " - Shortcut";
        var path = Path.Combine(folder, name + ".lnk");
        for (var i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(folder, $"{name} ({i}).lnk");
        var link = (IShellLinkW)new ShellLink();
        try
        {
            if (taskbar) SetTaskbarTarget(link, target);
            else
            {
                link.SetPath(target);
                link.SetWorkingDirectory(Directory.Exists(target) ? target : Path.GetDirectoryName(target) ?? "");
            }
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.ReleaseComObject(link); }
        if (!File.Exists(path)) throw new IOException($"Windows didn't make {Path.GetFileName(path)}.");
        return path;
    }

    public static bool IsShortcut(string path) => path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".url", StringComparison.OrdinalIgnoreCase);

    public static string TaskbarId(string target)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant()));
        return "SplitPersonality.Pin." + Convert.ToHexString(hash);
    }

    // Explorer opens the original link, keeping its arguments, working folder and elevation settings.
    private static void SetTaskbarTarget(IShellLinkW link, string target)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        link.SetPath(Path.Combine(windows, "explorer.exe"));
        link.SetWorkingDirectory(windows);
        link.SetArguments($"\"{target}\"");
        if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && Read(target) is { IconFile.Length: > 0 } info)
            link.SetIconLocation(info.IconFile, info.IconIndex);
        else if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            link.SetIconLocation(target, 0);

        // Give each pin its own identity instead of grouping them all with File Explorer.
        var key = AppIdKey;
        var id = new PropVariant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(TaskbarId(target)) };
        try { Marshal.ThrowExceptionForHR(((IPropertyStore)link).SetValue(ref key, ref id)); }
        finally { PropVariantClear(ref id); }
    }

    // What a shortcut holds. Show is 1 normal, 3 maximized, 7 minimized.
    public sealed record Info(string Target, string Arguments, string StartIn, int Show, string IconFile, int IconIndex, string Comment, bool RunAsAdmin);

    private static readonly PropertyKey AppIdKey = new() { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };

    // Only unwrap links made by SP. Never adopt another program's app ID.
    public static string TaskbarSource(string path)
    {
        if (!OperatingSystem.IsWindows() || !path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return path;
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var id = StringProperty(link, AppIdKey);
            if (id?.StartsWith("SplitPersonality.Pin.", StringComparison.Ordinal) != true) return path;
            var source = FullArguments(link)?.Trim('"');
            return source != null && Path.IsPathFullyQualified(source) && TaskbarId(source) == id ? source : path;
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    // Throws IOException, UnauthorizedAccessException or COMException when it can't be read.
    public static Info Read(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            string Text(Action<StringBuilder, int> get)
            {
                var text = new StringBuilder(2048);
                get(text, text.Capacity);
                return text.ToString();
            }
            // Raw, so %VARIABLES% stay as written.
            var target = Text((t, n) => link.GetPath(t, n, IntPtr.Zero, 0x4));
            link.GetShowCmd(out var show);
            var icon = new StringBuilder(2048);
            link.GetIconLocation(icon, icon.Capacity, out var index);
            ((IShellLinkDataList)link).GetFlags(out var flags);
            return new Info(target, FullArguments(link) ?? Text(link.GetArguments), Text(link.GetWorkingDirectory), show, icon.ToString(), index,
                Text(link.GetDescription), (flags & RunAsUser) != 0);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    // Only what differs from the file is set, so anything it couldn't read whole is left as it was.
    public static void Write(string path, Info info)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var was = Read(path);
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 2 /* read and write */);
            if (info.Target != was.Target) link.SetPath(info.Target);
            if (info.Arguments != was.Arguments) link.SetArguments(info.Arguments);
            if (info.StartIn != was.StartIn) link.SetWorkingDirectory(info.StartIn);
            if (info.Show != was.Show) link.SetShowCmd(info.Show);
            if (info.IconFile != was.IconFile || info.IconIndex != was.IconIndex) link.SetIconLocation(info.IconFile, info.IconIndex);
            if (info.Comment != was.Comment) link.SetDescription(info.Comment);
            var data = (IShellLinkDataList)link;
            data.GetFlags(out var flags);
            data.SetFlags(info.RunAsAdmin ? flags | RunAsUser : flags & ~RunAsUser);
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    private const uint RunAsUser = 0x2000;

    // GetArguments cuts long ones short; the property store has them whole. Null when it can't say.
    private static string? FullArguments(IShellLinkW link) =>
        StringProperty(link, new PropertyKey { Format = new Guid("436F2667-14E2-4FEB-B30A-146C53B5B674"), Id = 100 });

    private static string? StringProperty(IShellLinkW link, PropertyKey key)
    {
        if (link is not IPropertyStore store) return null;
        var value = new PropVariant();
        try
        {
            if (store.GetValue(ref key, out value) != 0) return null;
            return value.Type switch { 0 => "", 31 /* VT_LPWSTR */ => Marshal.PtrToStringUni(value.Pointer) ?? "", _ => null };
        }
        catch (COMException) { return null; }
        finally { PropVariantClear(ref value); }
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

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("45e2b4ae-b1c3-11d0-b92f-00a0c90312e1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkDataList
    {
        void AddDataBlock(IntPtr block);
        void CopyDataBlock(uint signature, out IntPtr block);
        void RemoveDataBlock(uint signature);
        void GetFlags(out uint flags);
        void SetFlags(uint flags);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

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
