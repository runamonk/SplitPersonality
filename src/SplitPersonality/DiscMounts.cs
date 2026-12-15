using System.Runtime.InteropServices;
using System.Text;

namespace SplitPersonality;

// Mounting ISO images as drives the way Explorer's Mount does, through Windows' virtual disk API: no admin rights
// needed, and no Explorer window opens. Mounted images stay until unmounted or Windows restarts.
internal static class DiscMounts
{
    // The drive an image is mounted as ("E:\"), or null when it isn't mounted.
    public static string? DriveOf(string iso)
    {
        if (!OperatingSystem.IsWindows()) return null;
        // A permanently mounted image can only be opened again with the right to unmount it.
        if (Open(iso, GetInfo | Detach) is not { } handle) return null;
        try { return DeviceOf(handle) is { } device ? LetterOf(device) : null; }
        finally { CloseHandle(handle); }
    }

    // Mounts it read-only, waits for its drive letter and gives it back. Already mounted, it gives that drive.
    public static string Mount(string iso, CancellationToken token = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var handle = Open(iso, ReadAccess) ?? throw new IOException($"Windows can't open {Path.GetFileName(iso)} as a disc image.");
        try
        {
            var attach = new AttachParameters { Version = 1 };
            var error = AttachVirtualDisk(handle, IntPtr.Zero, AttachReadOnly | AttachPermanent, 0, ref attach, IntPtr.Zero);
            // Already mounted is fine: it has a drive already.
            if (error != 0 && DeviceOf(handle) == null) throw new IOException($"Windows couldn't mount {Path.GetFileName(iso)} (error {error}).");
            var device = DeviceOf(handle) ?? throw new IOException($"{Path.GetFileName(iso)} was mounted but has no device.");
            // The letter comes a moment after the device.
            for (var i = 0; i < 100; i++)
            {
                token.ThrowIfCancellationRequested();
                if (LetterOf(device) is { } drive) return drive;
                Thread.Sleep(100);
            }
            throw new IOException($"{Path.GetFileName(iso)} was mounted but got no drive letter.");
        }
        finally { CloseHandle(handle); }
    }

    public static void Unmount(string iso)
    {
        if (!OperatingSystem.IsWindows()) return;
        var handle = Open(iso, GetInfo | Detach) ?? throw new IOException($"Windows can't open {Path.GetFileName(iso)} as a disc image.");
        try
        {
            var error = DetachVirtualDisk(handle, 0, 0);
            if (error != 0) throw new IOException($"Windows couldn't unmount {Path.GetFileName(iso)} (error {error}).");
        }
        finally { CloseHandle(handle); }
    }

    // A drive that is a mounted image (not a real disc drive), so Unmount can be offered for it.
    public static bool IsMountedImage(string drive)
    {
        if (!OperatingSystem.IsWindows() || drive.Length < 2 || drive[1] != ':') return false;
        if (new DriveInfo(drive[..2]).DriveType != DriveType.CDRom) return false;
        var device = CreateFile(@"\\.\" + drive[..2], 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (device == new IntPtr(-1)) return false;
        try
        {
            // STORAGE_PROPERTY_QUERY for the device's descriptor; its bus type says how it's attached.
            var query = new byte[12];
            var answer = new byte[512];
            const uint QueryProperty = 0x2D1400;
            const int FileBackedVirtual = 15;
            return DeviceIoControl(device, QueryProperty, query, query.Length, answer, answer.Length, out var got, IntPtr.Zero) && got >= 32
                && BitConverter.ToInt32(answer, 28) == FileBackedVirtual;
        }
        finally { CloseHandle(device); }
    }

    // Unmounting a mounted image's drive: Windows' Eject on it does the same as Explorer's.
    public static void Eject(string drive, IntPtr owner)
    {
        if (!OperatingSystem.IsWindows()) return;
        var info = new ShellExecuteInfo
        {
            Size = Marshal.SizeOf<ShellExecuteInfo>(), Mask = 0x0000000C /* SEE_MASK_INVOKEIDLIST */, Window = owner,
            Verb = "eject", File = drive[..2] + @"\", Show = 1
        };
        if (!ShellExecuteExW(ref info)) throw new IOException($"Windows couldn't unmount {drive[..2]}.");
    }

    private const uint GetInfo = 0x80000, Detach = 0x40000, ReadAccess = 0xd0000;
    private const uint AttachReadOnly = 0x1, AttachPermanent = 0x4;

    private static IntPtr? Open(string iso, uint access)
    {
        var type = new StorageType { DeviceId = 1 /* ISO */, VendorId = new Guid("EC984AEC-A0F9-47e9-901F-71415A66345B") };
        var parameters = new OpenParameters { Version = 1 };
        return OpenVirtualDisk(ref type, iso, access, 0, ref parameters, out var handle) == 0 ? handle : null;
    }

    // "\\.\CDROM1" for a mounted image; null when it isn't mounted.
    private static string? DeviceOf(IntPtr handle)
    {
        var size = 1024;
        var path = new StringBuilder(512);
        return GetVirtualDiskPhysicalPath(handle, ref size, path) == 0 && path.Length > 0 ? path.ToString() : null;
    }

    // The letter whose device is \Device\CdRom1 for "\\.\CDROM1".
    private static string? LetterOf(string device)
    {
        var name = @"\Device\" + device[(device.LastIndexOf('\\') + 1)..];
        var target = new StringBuilder(512);
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (QueryDosDevice(drive.Name[..2], target, target.Capacity) > 0 && string.Equals(target.ToString(), name, StringComparison.OrdinalIgnoreCase))
                return drive.Name;
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct StorageType { public uint DeviceId; public Guid VendorId; }
    [StructLayout(LayoutKind.Sequential)] private struct OpenParameters { public int Version; public uint RWDepth; }
    [StructLayout(LayoutKind.Sequential)] private struct AttachParameters { public int Version; public uint Reserved; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int Size;
        public uint Mask;
        public IntPtr Window;
        public string? Verb;
        public string? File;
        public string? Parameters;
        public string? Directory;
        public int Show;
        public IntPtr InstApp, IdList;
        public string? Class;
        public IntPtr ClassKey;
        public uint HotKey;
        public IntPtr Icon, Process;
    }

    [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
    private static extern int OpenVirtualDisk(ref StorageType type, string path, uint access, uint flags, ref OpenParameters parameters, out IntPtr handle);
    [DllImport("virtdisk.dll")]
    private static extern int AttachVirtualDisk(IntPtr handle, IntPtr security, uint flags, uint providerFlags, ref AttachParameters parameters, IntPtr overlapped);
    [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
    private static extern int GetVirtualDiskPhysicalPath(IntPtr handle, ref int size, StringBuilder path);
    [DllImport("virtdisk.dll")]
    private static extern int DetachVirtualDisk(IntPtr handle, uint flags, uint providerFlags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int QueryDosDevice(string name, StringBuilder target, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ShellExecuteExW(ref ShellExecuteInfo info);
}
