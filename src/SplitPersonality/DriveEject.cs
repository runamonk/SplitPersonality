using System.Runtime.InteropServices;
using System.Text;

namespace SplitPersonality;

// Safely removing USB drives, sticks and disks alike. External disks say they're fixed, so whether a drive can be
// ejected comes from its hotplug setting, the same one Windows' quick removal uses.
internal static class DriveEject
{
    // A drive that unplugs: a USB stick, a USB or Thunderbolt disk.
    public static bool IsHotplug(string drive)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var volume = OpenVolume(drive);
        if (volume == Invalid) return false;
        try
        {
            // STORAGE_HOTPLUG_INFO: Size, MediaRemovable, MediaHotplug, DeviceHotplug, WriteCacheEnableOverride.
            var info = new byte[8];
            return DeviceIoControl(volume, GetHotplugInfo, null, 0, info, info.Length, out var got, IntPtr.Zero) && got >= 7 && info[6] != 0;
        }
        finally { CloseHandle(volume); }
    }

    // The device a drive is on and how it's connected: ("Kingston DataTraveler 3.0", "USB"). Either may be null.
    public static (string? Model, string? Bus) Device(string drive)
    {
        if (!OperatingSystem.IsWindows()) return (null, null);
        var volume = OpenVolume(drive);
        if (volume == Invalid) return (null, null);
        try
        {
            // STORAGE_PROPERTY_QUERY for STORAGE_DEVICE_DESCRIPTOR: vendor and product at the offsets it gives, bus type at 28.
            var query = new byte[12];
            var answer = new byte[1024];
            if (!DeviceIoControl(volume, QueryProperty, query, query.Length, answer, answer.Length, out var got, IntPtr.Zero) || got < 32) return (null, null);
            string? Text(int at)
            {
                var offset = BitConverter.ToInt32(answer, at);
                if (offset <= 0 || offset >= got) return null;
                var end = Array.IndexOf(answer, (byte)0, offset);
                var text = Encoding.ASCII.GetString(answer, offset, (end < 0 ? got : end) - offset).Trim();
                return text.Length > 0 ? text : null;
            }
            var bus = BitConverter.ToInt32(answer, 28) switch
            {
                1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "FireWire", 7 => "USB", 8 => "RAID", 9 => "iSCSI", 10 => "SAS", 11 => "SATA",
                12 => "SD card", 13 => "MMC", 14 or 15 => "Virtual", 17 => "NVMe", 19 => "UFS", _ => null
            };
            // NVMe disks give "NVMe" as their vendor, which says nothing the bus doesn't.
            var vendor = Text(12);
            if (string.Equals(vendor, bus, StringComparison.OrdinalIgnoreCase)) vendor = null;
            var model = string.Join(" ", new[] { vendor, Text(16) }.OfType<string>());
            return (model.Length > 0 ? model : null, bus);
        }
        finally { CloseHandle(volume); }
    }

    // Asks Windows to let the device go, like Safely Remove Hardware. Null when it's gone; otherwise why not.
    public static string? Eject(string drive)
    {
        var letter = drive[..2];
        if (DeviceNumber(@"\\.\" + letter) is not { } number) return $"Windows can't find the device {letter} is on.";
        if (DiskInstance(number) is not { } disk || CM_Get_Parent(out var parent, disk, 0) != 0) return $"Windows can't find the device {letter} is on.";
        int veto = 0;
        var name = new StringBuilder(260);
        // Windows sometimes says no while it's still closing things; a couple of tries covers that.
        for (var i = 0; i < 3; i++)
        {
            name.Clear();
            if (CM_Request_Device_EjectW(parent, out veto, name, name.Capacity, 0) == 0 && veto == 0) return null;
            Thread.Sleep(500);
        }
        return veto switch
        {
            // Explorer just says it's in use; Windows often knows who's holding it.
            3 or 4 when name.Length > 0 => $"{letter} is in use by {name}. Close it and try again.",
            2 or 3 or 4 or 5 => $"{letter} is in use. Close any files or programs using it and try again.",
            _ => $"Windows couldn't eject {letter}."
        };
    }

    private const uint GetHotplugInfo = 0x2D0C14, GetDeviceNumber = 0x2D1080, QueryProperty = 0x2D1400;
    private static readonly IntPtr Invalid = new(-1);
    private static readonly Guid DiskInterface = new("53f56307-b6bf-11d0-94f2-00a0c91efb8b");

    // No access asked for: enough to ask about the device without holding the drive open.
    private static IntPtr OpenVolume(string drive) => CreateFile(@"\\.\" + drive[..2], 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);

    // Which disk this is (STORAGE_DEVICE_NUMBER: DeviceType, DeviceNumber, PartitionNumber).
    private static (int Type, int Number)? DeviceNumber(string path)
    {
        var handle = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle == Invalid) return null;
        try
        {
            var answer = new byte[12];
            return DeviceIoControl(handle, GetDeviceNumber, null, 0, answer, answer.Length, out var got, IntPtr.Zero) && got >= 8
                ? (BitConverter.ToInt32(answer, 0), BitConverter.ToInt32(answer, 4)) : null;
        }
        finally { CloseHandle(handle); }
    }

    // The disk with that number among the disks plugged in now.
    private static uint? DiskInstance((int Type, int Number) wanted)
    {
        var guid = DiskInterface;
        var set = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, 0x12 /* DIGCF_PRESENT | DIGCF_DEVICEINTERFACE */);
        if (set == Invalid) return null;
        try
        {
            for (uint i = 0; ; i++)
            {
                var item = new InterfaceData { Size = Marshal.SizeOf<InterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref item)) return null;
                SetupDiGetDeviceInterfaceDetailW(set, ref item, IntPtr.Zero, 0, out var size, IntPtr.Zero);
                if (size <= 0) continue;
                var detail = Marshal.AllocHGlobal(size);
                try
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W's own size: 8 in 64-bit, 6 in 32-bit; the path follows the first four bytes.
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    var device = new DeviceData { Size = Marshal.SizeOf<DeviceData>() };
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref item, detail, size, out _, ref device)) continue;
                    if (Marshal.PtrToStringUni(detail + 4) is { } path && DeviceNumber(path) == wanted) return device.Instance;
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct DeviceData { public int Size; public Guid Class; public uint Instance; public IntPtr Reserved; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr device, uint code, byte[]? input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid guid, IntPtr enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid guid, uint index, ref InterfaceData data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref InterfaceData data, IntPtr detail, int size, out int needed, IntPtr device);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref InterfaceData data, IntPtr detail, int size, out int needed, ref DeviceData device);
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint parent, uint device, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Request_Device_EjectW(uint device, out int veto, StringBuilder name, int nameLength, uint flags);
}
