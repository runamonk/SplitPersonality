using SplitPersonality.Core;
using Location = SplitPersonality.Core.Location;

namespace SplitPersonality;

// Phones, watches and cameras. Their work runs in Windows' own copy window, which also asks about names already there.
public partial class MainWindow
{
    // Null until the first look, so the first one doesn't count as a change.
    private string[]? _devices;
    private bool _checkingDrives;

    private IntPtr OwnerHandle => TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;

    // Windows' sign-in box for a network place; off the UI thread, since it waits for the person.
    internal Task<bool> SignIn(string path)
    {
        var owner = OwnerHandle;
        return Task.Run(() => Network.SignIn(path, owner));
    }

    private static string Describe(IReadOnlyList<FileEntry> entries) => entries.Count == 1 ? entries[0].Name : $"{entries.Count} items";

    // Between a device and a folder on disk, either way, or between two devices.
    private async Task DeviceTransfer(FilePanel source, FilePanel target, IReadOnlyList<FileEntry> selected, bool move)
    {
        var verb = move ? "Move" : "Copy";
        if (Operations.ConfirmCopyMove && !await Confirm($"{verb}?", $"{verb} {Describe(selected)} to {target.Location.Display}?", verb)) return;
        await RunDevice($"{(move ? "Moving" : "Copying")} {Describe(selected)}", selected.Select(e => e.Path).ToList(), target.Location.Path, move);
        await target.Refresh();
        if (move) await source.Refresh();
    }

    // Pasted or dropped onto a device panel.
    // Into the panel's device folder, or another one (a tab's).
    internal async Task SendToDevice(FilePanel panel, IReadOnlyList<string> paths, bool move, string? destination = null)
    {
        await RunDevice($"{(move ? "Moving" : "Copying")} {Describe(paths)}", paths, destination ?? panel.Location.Path, move);
        await panel.Refresh();
        if (move) foreach (var folder in paths.Select(Path.GetDirectoryName).OfType<string>().Distinct(PathRules.Comparer)) await RefreshShowing(folder);
    }

    private async Task<bool> RunDevice(string title, IReadOnlyList<string> sources, string destination, bool move)
    {
        var owner = OwnerHandle;
        StatusText.Text = title + "…";
        var done = await Task.Run(() => Devices.Transfer(sources, destination, move, owner));
        StatusText.Text = title + (done ? ": done" : ": cancelled");
        return done;
    }

    private async Task DeleteOnDevice(FilePanel panel, IReadOnlyList<FileEntry> selected)
    {
        var device = panel.Location.DeviceRoot?.Name ?? "the device";
        var what = selected.Count == 1 ? selected[0].Name : $"these {selected.Count} items";
        if (!await Confirm("Delete for good?", $"Delete {what} from {device}? Devices have no Recycle Bin.", "Delete")) return;
        var owner = OwnerHandle;
        var paths = selected.Select(e => e.Path).ToList();
        await Task.Run(() => Devices.Delete(paths, owner));
        await panel.Refresh();
    }

    private async Task NewFolderOnDevice(FilePanel panel)
    {
        var name = await Prompt("New folder", $"In {panel.Location.Display}", "New folder", "Create", CheckDeviceName(panel, null));
        if (name == null) return;
        var owner = OwnerHandle;
        var folder = panel.Location.Path;
        await Task.Run(() => Devices.NewFolder(folder, name.Trim(), owner));
        await panel.Navigate(panel.Location, name.Trim(), record: false);
        panel.FocusList();
    }

    private async Task RenameOnDevice(FilePanel panel, FileEntry entry)
    {
        var stem = entry.IsFolder ? entry.Name.Length : Path.GetFileNameWithoutExtension(entry.Name).Length;
        var name = await Prompt("Rename", $"In {panel.Location.Display}", entry.Name, "Rename", CheckDeviceName(panel, entry.Name), selectLength: stem);
        if (name == null || name.Trim() == entry.Name) return;
        var owner = OwnerHandle;
        await Task.Run(() => Devices.Rename(entry.Path, name.Trim(), owner));
        await panel.Navigate(panel.Location, name.Trim(), record: false);
        panel.FocusList();
    }

    private static Func<string, string?> CheckDeviceName(FilePanel panel, string? current) => text =>
    {
        try
        {
            var name = FolderListing.ValidateName(text);
            if (current != null && string.Equals(name, current, StringComparison.OrdinalIgnoreCase)) return null;
            return panel.AllNames.Contains(name, StringComparer.OrdinalIgnoreCase) ? $"There is already something called {name} here." : null;
        }
        catch (IOException e) { return e.Message; }
    };

    // A file on a device opens from a copy in a temporary folder, as files in archives do.
    internal async Task OpenDeviceFile(FileEntry entry, bool edit = false)
    {
        var folder = Path.Combine(OpenedFolder, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        if (!await RunDevice($"Opening {entry.Name}", [entry.Path], folder, move: false)) return;
        if (Directory.GetFiles(folder).FirstOrDefault() is not { } copy) return;
        StatusText.Text = $"Opened a copy of {entry.Name}; changes to it stay off the device.";
        if (edit) OpenInEditor(copy);
        else ShellOpen(copy);
    }

    // Devices come and go without drive letters, so they are looked for only while a panel shows the drive list or a device.
    private async Task<bool> DevicesChanged()
    {
        var panels = new[] { LeftPanel, RightPanel };
        if (!panels.Any(p => p.Location.Kind is LocationKind.Computer or LocationKind.Device)) return false;
        string[] now;
        try { now = (await Task.Run(Devices.List)).Select(d => d.Path).ToArray(); }
        catch (Exception e) when (e is IOException or PlatformNotSupportedException) { return false; }
        var first = _devices == null;
        if (first || now.SequenceEqual(_devices!))
        {
            _devices = now;
            return false;
        }
        _devices = now;
        foreach (var panel in panels)
        {
            if (panel.Location.DeviceRoot is not { } root || now.Contains(root.Path)) continue;
            await panel.Navigate(Location.Computer);
            StatusText.Text = $"{root.Name} was unplugged";
        }
        return true;
    }
}
