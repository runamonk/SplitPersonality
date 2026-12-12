using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SplitPersonality.Core;

// Mount is a folder where another drive is mounted: it is left alone rather than copied.
// Other is any other reparse point that stands for another name (Windows' name-surrogate kind): where it leads
// isn't known here, so it is never gone into, copied or moved. Cloud placeholders and the like aren't links at all.
internal enum LinkKind { Symlink, Junction, Mount, Other }

// Substitute is the target exactly as stored; Print is the one Windows shows. Only symbolic links can be relative.
internal sealed record LinkInfo(LinkKind Kind, bool IsFolder, string Substitute, string Print, bool Relative);

// Symbolic links and junctions as themselves. Nothing here follows a link unless it says so.
internal static class Links
{
    private const uint SymlinkTag = 0xA000000C, MountPointTag = 0xA0000003;
    private const uint GetReparsePoint = 0x000900A8, SetReparsePoint = 0x000900A4;
    private const int MaxReparseSize = 16 * 1024;
    private const uint ReadAttributes = 0x80, WriteAttributes = 0x100, GenericWrite = 0x40000000;
    private const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    private const uint NameSurrogate = 0x20000000;
    private const int AccessDenied = 5, NotSameDevice = 17, PrivilegeNotHeld = 1314;

    // What is at the path itself; null when nothing is. A broken link is something.
    public static FileAttributes? AttributesOf(string path)
    {
        // Asked of Windows straight, because "nothing there" comes back from .NET as an exception, and extracting
        // a big archive asks this of thousands of folders that don't exist yet. Only plain drive paths, though:
        // .NET trims a trailing separator first, and long and device paths have rules of their own.
        if (OperatingSystem.IsWindows() && path.Length is > 3 and < 260 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\'
            && !path.Contains('/') && !Path.EndsInDirectorySeparator(path))
        {
            var found = GetFileAttributesW(path);
            if (found != uint.MaxValue) return (FileAttributes)found;
            if (Marshal.GetLastWin32Error() is 2 or 3) return null; // ERROR_FILE_NOT_FOUND, ERROR_PATH_NOT_FOUND
        }
        try { return File.GetAttributes(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    // The link at path, or null for anything else. Reparse points that aren't another name for something, such as
    // cloud placeholders, are null too; ones that are but of a kind not known here come back as Other.
    public static LinkInfo? Read(string path)
    {
        if (!OperatingSystem.IsWindows() || AttributesOf(path) is not { } attributes || !attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        var isFolder = attributes.HasFlag(FileAttributes.Directory);
        var buffer = new byte[MaxReparseSize];
        int returned;
        using (var handle = Open(path, ReadAttributes, own: true))
        {
            if (!GetFileInformationByHandleEx(handle, 9, out var tag, Marshal.SizeOf<TagInfo>()))
                throw Failed($"Couldn't tell whether {path} is a link", Marshal.GetLastPInvokeError());
            if (tag.ReparseTag is not (SymlinkTag or MountPointTag))
                return (tag.ReparseTag & NameSurrogate) != 0 ? new LinkInfo(LinkKind.Other, isFolder, "", $"reparse tag 0x{tag.ReparseTag:X8}", false) : null;
            if (!DeviceIoControl(handle, GetReparsePoint, null, 0, buffer, buffer.Length, out returned, 0))
                throw Failed($"Couldn't read the link {path}", Marshal.GetLastPInvokeError());
        }
        string Name(int pathStart, int at)
        {
            int offset = BitConverter.ToUInt16(buffer, at), length = BitConverter.ToUInt16(buffer, at + 2);
            if (pathStart + offset + length > returned) throw new IOException($"The link {path} is damaged.");
            return Encoding.Unicode.GetString(buffer, pathStart + offset, length);
        }
        if (BitConverter.ToUInt32(buffer, 0) == SymlinkTag)
            return new LinkInfo(LinkKind.Symlink, isFolder, Name(20, 8), Name(20, 12), (BitConverter.ToUInt32(buffer, 16) & 1) != 0);
        var substitute = Name(16, 8);
        var mount = !isFolder || substitute.StartsWith(@"\??\Volume{", StringComparison.OrdinalIgnoreCase);
        return new LinkInfo(mount ? LinkKind.Mount : LinkKind.Junction, isFolder, substitute, Name(16, 12), false);
    }

    // Makes the same link at path (a new name), then reads it back. One that came out different is removed again.
    public static void Make(LinkInfo link, string path, string name)
    {
        try
        {
            if (link.Kind == LinkKind.Junction) MakeJunction(path, link.Substitute, link.Print);
            else if (link.Kind == LinkKind.Mount) throw new IOException($"{name} is where another drive is mounted, and can't be copied.");
            else if (link.Kind != LinkKind.Symlink) throw new IOException($"{name} is a kind of link that can't be copied ({link.Print}).");
            else if (link.IsFolder) Directory.CreateSymbolicLink(path, SymlinkText(link));
            else File.CreateSymbolicLink(path, SymlinkText(link));
        }
        catch (IOException e) when (e.HResult == (unchecked((int)0x80070000) | PrivilegeNotHeld))
        {
            throw new IOException($"Windows wouldn't make the symbolic link {name}: that needs Developer Mode or admin rights. Nothing was replaced.", e);
        }
        LinkInfo? made = null;
        try { made = Read(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (made != null && made.Kind == link.Kind && made.IsFolder == link.IsFolder && made.Relative == link.Relative
            && made.Substitute == link.Substitute && (link.Kind != LinkKind.Junction || made.Print == link.Print)) return;
        try { if (AttributesOf(path) != null) Remove(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        throw new IOException($"Windows didn't make {name} the same as the link it copies ({link.Print}), so it was left out.");
    }

    // What to hand Windows to store the same target again. An absolute one goes by the name it shows
    // when that stores as the same target, otherwise by the stored target itself.
    private static string SymlinkText(LinkInfo link)
    {
        if (link.Relative) return link.Substitute;
        var shown = link.Print.StartsWith(@"\\?\", StringComparison.Ordinal) ? @"\??\" + link.Print[4..]
            : link.Print.StartsWith(@"\\", StringComparison.Ordinal) ? @"\??\UNC\" + link.Print[2..] : @"\??\" + link.Print;
        if (link.Print.Length > 0 && shown == link.Substitute) return link.Print;
        if (link.Substitute.StartsWith(@"\??\UNC\", StringComparison.Ordinal)) return @"\\" + link.Substitute[8..];
        return link.Substitute.StartsWith(@"\??\", StringComparison.Ordinal) ? @"\\?\" + link.Substitute[4..] : link.Substitute;
    }

    // A junction needs no special rights: an empty folder given the same stored target and shown name.
    private static void MakeJunction(string path, string substitute, string print)
    {
        var sub = Encoding.Unicode.GetBytes(substitute);
        var shown = Encoding.Unicode.GetBytes(print);
        var length = 8 + sub.Length + 2 + shown.Length + 2;
        if (8 + length > MaxReparseSize) throw new IOException($"The junction's target is too long: {print}");
        var buffer = new byte[8 + length];
        BitConverter.TryWriteBytes(buffer.AsSpan(0), MountPointTag);
        BitConverter.TryWriteBytes(buffer.AsSpan(4), (ushort)length);
        BitConverter.TryWriteBytes(buffer.AsSpan(10), (ushort)sub.Length);
        BitConverter.TryWriteBytes(buffer.AsSpan(12), (ushort)(sub.Length + 2));
        BitConverter.TryWriteBytes(buffer.AsSpan(14), (ushort)shown.Length);
        sub.CopyTo(buffer, 16);
        shown.CopyTo(buffer, 16 + sub.Length + 2);
        Directory.CreateDirectory(path);
        try
        {
            using var handle = Open(path, GenericWrite, own: true);
            if (!DeviceIoControl(handle, SetReparsePoint, buffer, buffer.Length, null, 0, out _, 0))
                throw Failed($"Couldn't make the junction {Path.GetFileName(path)}", Marshal.GetLastPInvokeError());
        }
        catch
        {
            try { Directory.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    // Renames the entry itself, never copying it. False when the new name is on another volume.
    // Replace swaps out a file (or a file's link) already at the new name, as that entry itself.
    public static bool TryRename(string from, string to, bool replace = false)
    {
        if (MoveFileEx(Native(from), Native(to), replace ? 1u : 0)) return true;
        var error = Marshal.GetLastPInvokeError();
        if (error == NotSameDevice) return false;
        throw Failed($"Couldn't move {Path.GetFileName(from)} to {to}", error);
    }

    public static void Rename(string from, string to)
    {
        if (!TryRename(from, to)) throw new IOException($"Couldn't move {Path.GetFileName(from)} to {to}: it's on another drive.");
    }

    // Removes the entry itself, read-only or not. What a link leads to isn't touched.
    public static void Remove(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReadOnly)) SetOwnAttributes(path, attributes & ~FileAttributes.ReadOnly);
        if (attributes.HasFlag(FileAttributes.Directory)) Directory.Delete(path);
        else File.Delete(path);
    }

    // On a link these are the link's own attributes, set through a handle to the link itself.
    public static void SetOwnAttributes(string path, FileAttributes attributes)
    {
        if (!OperatingSystem.IsWindows() || !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            File.SetAttributes(path, attributes);
            return;
        }
        const FileAttributes settable = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive
            | FileAttributes.Temporary | FileAttributes.Offline | FileAttributes.NotContentIndexed;
        var kept = attributes & settable;
        // Zero times leave the dates as they are.
        var info = new BasicInfo { Attributes = (uint)(kept == 0 ? FileAttributes.Normal : kept) };
        using var handle = Open(path, WriteAttributes, own: true);
        if (!SetFileInformationByHandle(handle, 0, ref info, Marshal.SizeOf<BasicInfo>()))
            throw Failed($"Couldn't change the attributes of {path}", Marshal.GetLastPInvokeError());
    }

    // Which file or folder a path is. Own means the link itself rather than where it leads. Null when it can't be told.
    public static (uint Volume, ulong Index)? Id(string path, bool own)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var handle = Open(path, ReadAttributes, own);
            return FileOperations.GetFileInformationByHandle(handle, out var info)
                ? (info.VolumeSerialNumber, (ulong)info.FileIndexHigh << 32 | info.FileIndexLow) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // Where a folder really is once links and other names for its drive are followed; null if Windows can't say.
    public static string? FinalPath(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var handle = Open(path, ReadAttributes, own: false);
            var buffer = new char[32768];
            var length = (int)GetFinalPathNameByHandle(handle, buffer, buffer.Length, 0);
            if (length == 0 || length >= buffer.Length) return null;
            var final = new string(buffer, 0, length);
            if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + final[8..];
            return final.StartsWith(@"\\?\", StringComparison.Ordinal) ? final[4..] : final;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static SafeFileHandle Open(string path, uint access, bool own)
    {
        var handle = CreateFile(Native(path), access, 7, 0, 3, BackupSemantics | (own ? OpenReparsePoint : 0), 0);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw Failed($"Couldn't open {path}", error);
    }

    // Full and with the long-path prefix, since these calls don't get .NET's own path handling.
    private static string Native(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        var full = Path.GetFullPath(path);
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    // Access denied comes out as UnauthorizedAccessException, as .NET's own calls do, so the window can still
    // offer Windows' copy engine with admin rights where that is safe.
    private static Exception Failed(string what, int error)
    {
        var message = $"{what}: {new System.ComponentModel.Win32Exception(error).Message}";
        return error == AccessDenied ? new UnauthorizedAccessException(message) : new IOException(message, unchecked((int)0x80070000) | error);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TagInfo { public uint FileAttributes, ReparseTag; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo { public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime; public uint Attributes; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string path);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[]? input, int inputSize, [Out] byte[]? output, int outputSize, out int returned, nint overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out TagInfo info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref BasicInfo info, int size);

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string from, string to, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, int size, uint flags);
}
