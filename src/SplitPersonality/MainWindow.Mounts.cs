using Avalonia.Controls;
using SplitPersonality.Core;
using Location = SplitPersonality.Core.Location;

namespace SplitPersonality;

// Mount and Unmount for ISO images, like Explorer's.
public partial class MainWindow
{
    // Mounted, the panel goes to the new drive.
    private async Task MountImage(FilePanel panel)
    {
        if (panel.Current is not { IsFolder: false } entry || !ArchiveFormats.IsDiscImage(entry.Path)) return;
        StatusText.Text = $"Mounting {entry.Name}…";
        try
        {
            var drive = await Task.Run(() => DiscMounts.Mount(entry.Path));
            StatusText.Text = $"{entry.Name} is mounted as {drive[..2]}";
            await panel.Navigate(Location.Folder(drive));
        }
        catch (IOException e) { ShowNotice(e.Message); }
    }

    // From the image or from its drive. Panels showing the drive go to the drive list, since it's about to go.
    private async Task UnmountImage(FilePanel panel)
    {
        if (panel.Current is not { } entry) return;
        var iso = !entry.IsFolder && ArchiveFormats.IsDiscImage(entry.Path) ? entry.Path : null;
        var drive = iso != null ? await Task.Run(() => DiscMounts.DriveOf(iso)) : entry.IsDrive ? entry.Path : null;
        if (drive == null) return;
        foreach (var each in new[] { LeftPanel, RightPanel })
        {
            if (each.Location.DiskFolder is { } folder && PathRules.AreEqual(Path.GetPathRoot(folder) ?? "", drive)) await each.Navigate(Location.Computer);
        }
        try
        {
            if (iso != null) await Task.Run(() => DiscMounts.Unmount(iso));
            else DiscMounts.Eject(drive, OwnerHandle);
            StatusText.Text = $"{drive[..2]} is unmounted";
        }
        catch (IOException e) { ShowNotice(e.Message); }
    }

    // Eject and Properties for the drive a place is on, for the tab's and the drive button's right-click menus.
    // Nothing for places not on a lettered drive (network shares, devices, the drive list).
    internal List<MenuItem> DriveItems(Location place)
    {
        var root = Path.GetPathRoot(place.DiskFolder ?? "") ?? "";
        if (root.Length != 3 || root[1] != ':') return [];
        var drive = root.ToUpperInvariant();
        DriveType kind;
        try { kind = new DriveInfo(drive).DriveType; }
        catch (Exception e) when (e is IOException or ArgumentException) { return []; }
        var items = new List<MenuItem>();
        if (kind is DriveType.Removable or DriveType.CDRom || kind == DriveType.Fixed && DriveEject.IsHotplug(drive))
        {
            var eject = new MenuItem { Header = $"Eject {drive[..2]}" };
            eject.Click += async (_, _) => await Run(() => EjectDrive(drive));
            items.Add(eject);
        }
        var properties = new MenuItem { Header = $"{drive[..2]} properties" };
        properties.Click += (_, _) => ShowWindowsProperties(drive);
        items.Add(properties);
        return items;
    }

    // Panels on it go to the drive list first: one still watching it would keep Windows from letting it go.
    private async Task EjectDrive(string drive)
    {
        foreach (var each in new[] { LeftPanel, RightPanel })
        {
            if (each.Location.DiskFolder is { } folder && PathRules.AreEqual(Path.GetPathRoot(folder) ?? "", drive)) await each.Navigate(Location.Computer);
        }
        // Discs and card readers keep their drive and lose the disc, so those go through Windows' own Eject.
        if (!DriveEject.IsHotplug(drive))
        {
            try { DiscMounts.Eject(drive, OwnerHandle); }
            catch (IOException e) { ShowNotice(e.Message); }
            return;
        }
        StatusText.Text = $"Ejecting {drive[..2]}…";
        if (await Task.Run(() => DriveEject.Eject(drive)) is { } problem)
        {
            StatusText.Text = "";
            ShowNotice(problem);
        }
        else StatusText.Text = $"{drive[..2]} can be unplugged now";
    }
}
