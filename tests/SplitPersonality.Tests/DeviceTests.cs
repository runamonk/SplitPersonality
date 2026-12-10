using SplitPersonality.Core;

namespace SplitPersonality.Tests;

// Devices are reached through the Windows shell. A folder on disk goes through the same shell calls,
// so these check them without a phone plugged in.
public sealed class DeviceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SplitPersonality-device-" + Guid.NewGuid().ToString("N"));

    public DeviceTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "from", "inner"));
        Directory.CreateDirectory(Path.Combine(_root, "to"));
        File.WriteAllText(Path.Combine(_root, "from", "song.mp3"), "twelve bytes");
    }

    [Fact]
    public void AFolderListsWithSizesAndDates()
    {
        var entries = Devices.Folder(Path.Combine(_root, "from"));
        var song = entries.Single(e => e.Name == "song.mp3");
        Assert.False(song.IsFolder);
        Assert.Equal(12, song.Size);
        Assert.NotNull(song.Modified);
        Assert.True(entries.Single(e => e.Name == "inner").IsFolder);
    }

    [Fact]
    public void CopyMoveRenameNewFolderAndDelete()
    {
        var from = Path.Combine(_root, "from");
        var to = Path.Combine(_root, "to");
        Assert.True(Devices.Transfer([Path.Combine(from, "song.mp3")], to, move: false, IntPtr.Zero));
        Assert.Equal("twelve bytes", File.ReadAllText(Path.Combine(to, "song.mp3")));
        Assert.True(File.Exists(Path.Combine(from, "song.mp3")));

        Assert.True(Devices.Transfer([Path.Combine(from, "inner")], to, move: true, IntPtr.Zero));
        Assert.True(Directory.Exists(Path.Combine(to, "inner")));
        Assert.False(Directory.Exists(Path.Combine(from, "inner")));

        Devices.Rename(Path.Combine(to, "song.mp3"), "tune.mp3", IntPtr.Zero);
        Assert.True(File.Exists(Path.Combine(to, "tune.mp3")));
        Devices.NewFolder(to, "made", IntPtr.Zero);
        Assert.True(Directory.Exists(Path.Combine(to, "made")));

        Assert.True(Devices.Delete([Path.Combine(to, "tune.mp3"), Path.Combine(to, "made")], IntPtr.Zero));
        Assert.Equal(["inner"], Directory.GetFileSystemEntries(to).Select(Path.GetFileName));
    }

    [Fact]
    public void AMissingPathSaysSo()
    {
        Assert.Throws<IOException>(() => Devices.Folder(Path.Combine(_root, "nowhere")));
    }

    // Whatever is plugged in: only devices, never drives with letters.
    [Fact]
    public void TheDeviceListHasOnlyDevices()
    {
        Assert.All(Devices.List(), d => Assert.True(d.IsDrive && Devices.IsDevicePath(d.Path)));
    }

    [Fact]
    public void ADeviceFolderKnowsItsWayBack()
    {
        var device = Location.OnDevice("::{pc}\\\\?\\usb#watch", "fenix", Location.Computer);
        var storage = Location.OnDevice("::{pc}\\\\?\\usb#watch\\SID-{1}", "Internal Storage", device);
        var garmin = Location.OnDevice("::{pc}\\\\?\\usb#watch\\SID-{1}\\{2}", "GARMIN", storage);
        Assert.Equal("fenix\\Internal Storage\\GARMIN", garmin.Display);
        Assert.Equal((storage, "GARMIN"), garmin.Up());
        Assert.Equal((Location.Computer, "fenix"), device.Up());
        Assert.Equal(device, garmin.DeviceRoot);
        Assert.Null(garmin.DiskFolder);
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
