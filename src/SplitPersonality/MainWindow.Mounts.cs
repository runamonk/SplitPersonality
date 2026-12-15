using SplitPersonality.Core;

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
}
