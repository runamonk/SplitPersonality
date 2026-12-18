using SplitPersonality.Core;
using Location = SplitPersonality.Core.Location;

namespace SplitPersonality;

// One thing the app can do. The toolbar, the right-click menu and Ctrl+P all offer every one of these,
// found by Key, which is also what the settings file stores. Icon is an outline on a 20 by 20 grid.
internal sealed record AppCommand(string Key, string Name, string Icon, Func<MainWindow, FilePanel, Task> Run)
{
    public string? Shortcut { get; init; }
    // Shorter text for a button in a line of buttons.
    public string? Button { get; init; }
    // The toolbar's tooltip, when the name and shortcut don't say enough.
    public string? Tip { get; init; }
    // How it reads in the right-click menu for what's under the mouse; null leaves it out there.
    // Without this it always shows, as its name.
    public Func<MenuSpot, MenuShow?>? InMenu { get; init; }
    // About the folder or the panel, not about a file: left out of a file's right-click menu.
    public bool FolderOnly { get; init; }
}

// Run, when set, does something that depends on what was clicked instead of the command's own Run.
internal sealed record MenuShow(string Label, bool Enabled = true, Func<Task>? Run = null, string? Button = null, bool ShowShortcut = true);

// What a right-click menu is about. Blank is a click on no row: it's about the folder itself.
internal sealed class MenuSpot(MainWindow host, FilePanel panel, bool blank)
{
    public MainWindow Host => host;
    public FilePanel Panel => panel;
    public bool Blank => blank;
    public List<FileEntry> Selected { get; } = panel.SelectedEntries;
    public FileEntry? Current { get; } = panel.Current;
    public LocationKind Kind => panel.Location.Kind;
    public bool Picked => Selected.Count > 0;
    // The menu is about the folder: a click on no row, or nothing picked.
    public bool OnFolder => blank || !Picked;
    // In single pane there's no other panel to aim at.
    public bool OtherFolder => !host.SinglePane && host.Other(panel).Location.Kind == LocationKind.Folder;
    public bool OtherTarget => OtherFolder || !host.SinglePane && host.Other(panel).Location.Kind is LocationKind.Archive or LocationKind.Device;
    public bool OnDevice => Kind == LocationKind.Device || Current != null && Devices.IsDevicePath(Current.Path);
    public bool ArchivesPicked => Kind is LocationKind.Folder or LocationKind.Search && Selected.Any(e => !e.IsFolder && ArchiveFormats.IsArchive(e.Path));
    public string? Folder => OnDevice ? null : Kind == LocationKind.Computer ? Current?.Path
        // A search result's own folder.
        : Kind == LocationKind.Search ? Current is { } c ? c.IsFolder ? c.Path : Path.GetDirectoryName(c.Path) : null
        : panel.Location.DiskFolder;
}

public partial class MainWindow
{
    internal static AppCommand? FindCommand(string key) => Commands.FirstOrDefault(c => c.Key == key);

    // Commands that were folded into others, for menus and toolbars saved before.
    internal static string Renamed(string key) => key switch
    {
        "ExtractToFolder" => "ExtractHere",
        "ExtractToOtherFolders" or "ExtractAll" => "ExtractToOther",
        _ => key
    };

    private static Func<MainWindow, FilePanel, Task> Do(Action<MainWindow, FilePanel> action) => (h, p) => { action(h, p); return Task.CompletedTask; };

    private static MenuShow? When(bool show, string label, bool enabled = true) => show ? new MenuShow(label, enabled) : null;

    internal static readonly IReadOnlyList<AppCommand> Commands =
    [
        // Getting around
        new("Back", "Back", "M 16,10 L 4,10 M 9,5 L 4,10 L 9,15", (h, p) => p.GoBack())
            { FolderOnly = true, Shortcut = "Alt+Left", InMenu = s => new MenuShow("Back", s.Panel.CanGoBack) },
        new("Forward", "Forward", "M 4,10 L 16,10 M 11,5 L 16,10 L 11,15", (h, p) => p.GoForward())
            { FolderOnly = true, Shortcut = "Alt+Right", InMenu = s => new MenuShow("Forward", s.Panel.CanGoForward) },
        new("Up", "Up a folder", "M 10,16 L 10,4 M 5,9 L 10,4 L 15,9", (h, p) => p.GoUp())
            { FolderOnly = true, Shortcut = "Backspace", InMenu = s => new MenuShow("Up a folder", s.Panel.Location.Up() != null) },
        new("Root", "Root of the drive", "M 6,3 L 14,17", (h, p) => p.GoRoot())
            { FolderOnly = true, Shortcut = "\\", InMenu = s => new MenuShow("Root of the drive", s.Panel.Root() != null) },
        new("Home", "Home folder", "M 3,10 L 10,3 L 17,10 M 5,8.5 L 5,17 L 15,17 L 15,8.5 M 8.5,17 L 8.5,12 L 11.5,12 L 11.5,17",
            (h, p) => p.Navigate(Location.Folder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))) { FolderOnly = true },
        new("Drives", "Locations", "M 2,11 L 18,11 L 18,16 L 2,16 Z M 2,11 L 5,4 L 15,4 L 18,11 M 14,13.5 L 15.5,13.5", (h, p) => p.Navigate(Location.Computer))
            { FolderOnly = true, Tip = "Drives and favorites" },
        new("Favorites", "Go to a favorite…", "M 10,2 L 12.4,7.2 L 18,7.8 L 13.8,11.6 L 15,17.2 L 10,14.4 L 5,17.2 L 6.2,11.6 L 2,7.8 L 7.6,7.2 Z",
            (h, p) => h.QuickOpen()) { FolderOnly = true, Tip = "Favorites (Ctrl+D adds this folder)" },
        new("QuickOpen", "Quick open a folder…", "M 8.5,3 A 5.5,5.5 0 1 1 8.5,14 A 5.5,5.5 0 1 1 8.5,3 Z M 12.5,12.5 L 17,17", (h, p) => h.QuickOpen())
            { Shortcut = "Ctrl+Shift+O" },
        new("Refresh", "Refresh", "M 17,10 A 7,7 0 1 1 14.95,5.05 M 11,5.05 L 14.95,5.05 L 14.95,1.1", (h, p) => { p.ForgetSizes(p.Location.Path); return p.Refresh(); }) { FolderOnly = true, Shortcut = "Ctrl+R" },
        new("Filter", "Filter", "M 2,3 L 18,3 L 12,10 L 12,16 L 8,18 L 8,10 Z", Do((h, p) => p.StartFilter())) { FolderOnly = true, Shortcut = "*" },
        new("Search", "Search for files…", "M 3,2 L 10,2 L 13,5 L 13,8 M 3,2 L 3,18 L 9,18 M 12,10.5 A 3.5,3.5 0 1 1 12,17.5 A 3.5,3.5 0 1 1 12,10.5 Z M 14.5,16 L 18,19.5",
            (h, p) => h.Search(p)) { FolderOnly = true, Shortcut = "Ctrl+F", Button = "Search", Tip = "Search for files here and in subfolders (Ctrl+F)" },
        new("EditPath", "Edit the path", "M 2,6 L 18,6 L 18,14 L 2,14 Z M 5,10 L 11,10 M 13,8 L 13,12", Do((h, p) => p.FocusPath())) { FolderOnly = true, Shortcut = "Ctrl+L" },
        new("SelectAll", "Select all", "M 3,3 L 17,3 L 17,17 L 3,17 Z M 6,10 L 9,13 L 14,7", Do((h, p) => p.SelectAll())) { FolderOnly = true, Shortcut = "Ctrl+A" },
        new("Swap", "Swap panels", "M 3,6 L 17,6 M 13,2 L 17,6 L 13,10 M 17,14 L 3,14 M 7,10 L 3,14 L 7,18", (h, p) => h.SwapPanels()) { FolderOnly = true, Shortcut = "Ctrl+U" },
        new("Mirror", "Same folder in the other panel", "M 2,4 L 8,4 L 8,16 L 2,16 Z M 12,4 L 18,4 L 18,16 L 12,16 Z M 5,10 L 15,10 M 12.5,7.5 L 15,10 L 12.5,12.5",
            (h, p) => h.MirrorPanel()) { FolderOnly = true, Shortcut = "Ctrl+=", Tip = "Show this folder in the other panel too (Ctrl+=)", InMenu = s => When(!s.Host.SinglePane, "Same folder in the other panel") },
        new("SinglePane", "Single pane", "M 2,3 L 18,3 L 18,17 L 2,17 Z M 10,3 L 10,17", Do((h, p) => h.ToggleSinglePane()))
            { FolderOnly = true, Shortcut = "F9", Tip = "Show one panel or both (F9)", InMenu = s => new MenuShow(s.Host.SinglePane ? "Show both panels" : "Single pane") },
        new("NewWindow", "New window", "M 2,5 L 14,5 L 14,17 L 2,17 Z M 2,8 L 14,8 M 6,2 L 18,2 L 18,14 M 8,11 L 8,15 M 6,13 L 10,13", Do((h, p) => h.NewWindow(p)))
            { FolderOnly = true, Shortcut = "Ctrl+N", Tip = "Another window, in single pane (Ctrl+N)" },

        // Tabs
        new("NewTab", "New tab", "M 2,4 L 18,4 L 18,17 L 2,17 Z M 2,8 L 18,8 M 8,4 L 8,8 M 10,10.5 L 10,15 M 7.75,12.75 L 12.25,12.75",
            async (h, p) => { await p.NewTab(); p.FocusList(); })
        {
            Shortcut = "Ctrl+T",
            // On folders: each in a tab of its own, like Open in new tab (Ctrl+Enter).
            InMenu = s => !s.Blank && s.Selected.Count(e => e.IsFolder) is var many and > 1 && s.Kind is LocationKind.Folder or LocationKind.Computer or LocationKind.Search && !s.OnDevice
                ? new MenuShow($"Open {many} folders in new tabs", Run: () => s.Host.OpenInNewTabs(s.Panel), ShowShortcut: false)
                : !s.Blank && s.Current != null && s.Panel.Into(s.Current) is { } into
                ? new MenuShow("Open in a new tab", Run: async () => { await s.Panel.NewTab(into); s.Panel.FocusList(); }, ShowShortcut: false)
                : new MenuShow("New tab")
        },
        new("CloseTab", "Close tab", "M 2,4 L 18,4 L 18,17 L 2,17 Z M 2,8 L 18,8 M 8,4 L 8,8 M 8,10.5 L 12,14.5 M 12,10.5 L 8,14.5", (h, p) => p.CloseTab())
            { FolderOnly = true, Shortcut = "Ctrl+W", InMenu = s => new MenuShow("Close tab", s.Panel.TabCount > 1) },
        new("PinTab", "Pin tab", "M 8,2 L 12,2 L 12,8 L 15,11 L 5,11 L 8,8 Z M 10,11 L 10,18", Do((h, p) => p.TogglePin()))
            // On blank space only, where the menu is about the folder.
            { Shortcut = "Ctrl+Shift+P", InMenu = s => new MenuShow(s.Panel.Pinned ? "Unpin tab" : "Pin tab", !s.Picked) },
        new("NextTab", "Next tab", "M 2,4 L 18,4 L 18,17 L 2,17 Z M 2,8 L 18,8 M 8,4 L 8,8 M 7,12.5 L 13,12.5 M 11,10.5 L 13,12.5 L 11,14.5", (h, p) => p.NextTab(1))
            { FolderOnly = true, Shortcut = "Ctrl+Tab", InMenu = s => new MenuShow("Next tab", s.Panel.TabCount > 1) },
        new("PreviousTab", "Previous tab", "M 2,4 L 18,4 L 18,17 L 2,17 Z M 2,8 L 18,8 M 8,4 L 8,8 M 13,12.5 L 7,12.5 M 9,10.5 L 7,12.5 L 9,14.5", (h, p) => p.NextTab(-1))
            { FolderOnly = true, Shortcut = "Ctrl+Shift+Tab", InMenu = s => new MenuShow("Previous tab", s.Panel.TabCount > 1) },

        // Favorites
        new("Favorite", "Add or remove this folder from favorites",
            "M 8,2 L 9.9,6.2 L 14.4,6.7 L 11,9.7 L 12,14.2 L 8,11.9 L 4,14.2 L 5,9.7 L 1.6,6.7 L 6.1,6.2 Z M 15.5,12 L 15.5,18 M 12.5,15 L 18.5,15",
            Do((h, p) => h.ToggleFavorite(p)))
        {
            Shortcut = "Ctrl+D", Button = "Favorite", FolderOnly = true,
            InMenu = s => When(s.Kind is not (LocationKind.Computer or LocationKind.Device),
                s.Host.Settings.IsFavorite(s.Panel.Location.Path) ? "Remove this folder from favorites" : "Add this folder to favorites")
        },
        new("EditFavorites", "Edit favorites…",
            "M 8,2 L 9.9,6.2 L 14.4,6.7 L 11,9.7 L 12,14.2 L 8,11.9 L 4,14.2 L 5,9.7 L 1.6,6.7 L 6.1,6.2 Z M 12,18 L 12.5,15.5 L 17,11 L 19,13 L 14.5,17.5 Z",
            (h, p) => h.EditFavorites()) { FolderOnly = true },

        // Files
        new("Open", "Open", "M 3,3 L 11,3 L 15,7 L 15,17 L 3,17 Z M 11,3 L 11,7 L 15,7 M 6,12 L 12,12 M 10,10 L 12,12 L 10,14", (h, p) => p.OpenCurrent())
            { Shortcut = "Enter", InMenu = s => s.Current == null ? null : s.Kind == LocationKind.Search
                ? new MenuShow("Show in its folder", Run: () => s.Panel.ShowInItsFolder(), ShowShortcut: false) : new MenuShow("Open") },
        new("OpenWithWindows", "Open with Windows", "M 3,3 L 9,3 L 9,9 L 3,9 Z M 11,3 L 17,3 L 17,9 L 11,9 Z M 3,11 L 9,11 L 9,17 L 3,17 Z M 11,11 L 17,11 L 17,17 L 11,17 Z",
            Do((h, p) => h.OpenWithWindows()))
        {
            Shortcut = "F3", Button = "Open with",
            // Elsewhere Open already uses Windows; an archive would open as a folder.
            // A search result's Open shows it in its folder, so this opens it.
            InMenu = s => s.Current is { IsFolder: false } c && (s.Kind == LocationKind.Search || s.Kind == LocationKind.Folder && ArchiveFormats.IsArchive(c.Path))
                ? new MenuShow("Open with Windows", Run: () => s.Panel.OpenCurrent(withWindows: true)) : null
        },
        new("OpenInOtherPanel", "Open in the other panel", "M 2,4 L 8,4 L 8,16 L 2,16 Z M 12,4 L 18,4 L 18,16 L 12,16 Z M 4,8 L 6,8 M 9.5,10 L 15,10 M 13,8 L 15,10 L 13,12",
            async (h, p) => { if (p.Current is { IsFolder: true } c && p.Location.Kind != LocationKind.Archive && !Devices.IsDevicePath(c.Path)) await h.Other(p).Navigate(Location.Place(c.Path) ?? Location.Folder(c.Path)); })
            { Button = "Open there", InMenu = s => When(s.Current is { IsFolder: true } && s.Kind != LocationKind.Archive && !s.OnDevice && !s.Host.SinglePane, "Open in the other panel") },
        new("OpenInNewWindow", "Open in new window", "M 2,3 L 18,3 L 18,17 L 2,17 Z M 2,6 L 18,6 M 10,9 L 10,15 M 7,12 L 13,12",
            (h, p) => h.OpenInNewWindows(p))
        {
            InMenu = s => When(s.Kind is LocationKind.Folder or LocationKind.Computer or LocationKind.Search && s.Selected.Any(e => e.IsFolder) && !s.OnDevice,
                s.Selected.Count(e => e.IsFolder) > 1 ? "Open in new windows" : "Open in new window")
        },
        new("OpenInNewTab", "Open in new tab", "M 2,6 L 8,6 L 8,3 L 18,3 L 18,17 L 2,17 Z M 2,6 L 18,6 M 10,9 L 10,15 M 7,12 L 13,12",
            (h, p) => h.OpenInNewTabs(p))
        {
            // Not in the standard menu, whose New tab already offers it on folders; there only if added.
            Shortcut = "Ctrl+Enter", Button = "New tab",
            InMenu = s => When(s.Kind is LocationKind.Folder or LocationKind.Computer or LocationKind.Search && s.Selected.Any(e => e.IsFolder) && !s.OnDevice,
                s.Selected.Count(e => e.IsFolder) > 1 ? "Open in new tabs" : "Open in new tab")
        },
        new("Edit", "Edit", "M 3,17 L 4,13 L 14,3 L 17,6 L 7,16 Z M 12,5 L 15,8", Do((h, p) => h.EditCurrent()))
            { Shortcut = "F4", InMenu = s => When(s.Current is { IsFolder: false }, "Edit") },
        new("CopyToOther", "Copy to the other panel", "M 2,3 L 10,3 L 10,13 L 2,13 Z M 6,13 L 6,17 L 14,17 L 14,7 L 10,7 M 13,11 L 18,11 M 16,9 L 18,11 L 16,13",
            (h, p) => h.CopyOrMove(move: false))
        {
            Shortcut = "F5", Button = "Copy",
            InMenu = s => !s.Picked ? null : s.Kind switch
            {
                LocationKind.Folder or LocationKind.Search => new MenuShow("Copy to the other panel", s.OtherTarget),
                LocationKind.Archive => new MenuShow("Copy to the other panel", s.OtherFolder),
                LocationKind.Device => new MenuShow("Copy to the other panel", s.OtherFolder || !s.Host.SinglePane && s.Host.Other(s.Panel).Location.Kind == LocationKind.Device),
                _ => null
            }
        },
        new("MoveToOther", "Move to the other panel", "M 2,3 L 10,3 L 10,17 L 2,17 Z M 6,10 L 18,10 M 15,7 L 18,10 L 15,13", (h, p) => h.CopyOrMove(move: true))
        {
            Shortcut = "F6", Button = "Move",
            InMenu = s => !s.Picked ? null : s.Kind switch
            {
                LocationKind.Folder or LocationKind.Search => new MenuShow("Move to the other panel", s.OtherTarget),
                LocationKind.Archive => new MenuShow("Move to the other panel", s.OtherFolder),
                LocationKind.Device => new MenuShow("Move to the other panel", s.OtherFolder || !s.Host.SinglePane && s.Host.Other(s.Panel).Location.Kind == LocationKind.Device),
                _ => null
            }
        },
        new("CopyAs", "Copy as…", "M 2,3 L 10,3 L 10,13 L 2,13 Z M 6,13 L 6,17 L 9,17 M 10,18 L 11,15 L 17,9 L 19,11 L 13,17 Z",
            (h, p) => h.CopyOrMoveAs(move: false))
            { Shortcut = "Shift+F5", Button = "Copy as", InMenu = s => When(s.Picked && s.Kind is LocationKind.Folder or LocationKind.Search, "Copy as…") },
        new("MoveAs", "Move as…", "M 2,3 L 10,3 L 10,17 L 2,17 Z M 6,10 L 11,10 M 11,18 L 12,15 L 17,10 L 19,12 L 14,17 Z",
            (h, p) => h.CopyOrMoveAs(move: true))
            { Shortcut = "Shift+F6", Button = "Move as", InMenu = s => When(s.Picked && s.Kind is LocationKind.Folder or LocationKind.Search, "Move as…") },
        new("Copy", "Copy", "M 7,7 L 17,7 L 17,17 L 7,17 Z M 4,13 L 3,13 L 3,3 L 13,3 L 13,4", (h, p) => h.ClipboardCopy(cut: false))
            { Shortcut = "Ctrl+C", InMenu = s => When(s.Picked && s.Kind is LocationKind.Folder or LocationKind.Search or LocationKind.Archive, "Copy") },
        new("Cut", "Cut", "M 3.5,14.5 A 2.5,2.5 0 1 0 8.5,14.5 A 2.5,2.5 0 1 0 3.5,14.5 M 11.5,14.5 A 2.5,2.5 0 1 0 16.5,14.5 A 2.5,2.5 0 1 0 11.5,14.5 M 7.5,12.5 L 15,2 M 12.5,12.5 L 5,2",
            (h, p) => h.ClipboardCopy(cut: true)) { Shortcut = "Ctrl+X", InMenu = s => When(s.Picked && s.Kind is LocationKind.Folder or LocationKind.Search, "Cut") },
        new("Paste", "Paste", "M 5,4 L 3,4 L 3,18 L 17,18 L 17,4 L 15,4 M 7,2 L 13,2 L 13,6 L 7,6 Z", (h, p) => h.ClipboardPaste())
            { FolderOnly = true, Shortcut = "Ctrl+V", InMenu = s => When(s.Kind is not (LocationKind.Computer or LocationKind.Search), "Paste") },
        new("Undo", "Undo", "M 4,8 L 12,8 A 5,5 0 0 1 12,18 L 7,18 M 7,5 L 4,8 L 7,11", (h, p) => h.Undo())
            { Shortcut = "Ctrl+Z", InMenu = s => s.Host.NextUndo is { } what ? new MenuShow($"Undo {what}") : null },
        new("CopyName", "Copy name", "M 3,15 L 7,5 L 11,15 M 4.5,11 L 9.5,11 M 13,15 L 17,15", (h, p) => h.CopyNames())
            { InMenu = s => When(!s.OnDevice && (s.Picked || s.Kind is LocationKind.Folder or LocationKind.Archive), "Copy name") },
        new("CopyPath", "Copy path", "M 3,15 L 7,5 M 9,15 L 13,5 M 15,15 L 17,15", (h, p) => h.CopyPaths())
            { Shortcut = "Ctrl+Shift+C", InMenu = s => When(!s.OnDevice && (s.Kind != LocationKind.Computer || s.Picked), "Copy path") },
        new("Rename", "Rename", "M 2,6 L 18,6 L 18,14 L 2,14 Z M 10,3 L 10,17 M 8,3 L 12,3 M 8,17 L 12,17", (h, p) => h.Rename())
            { Shortcut = "F2", InMenu = s => When(s.Current != null && s.Kind is LocationKind.Folder or LocationKind.Device, "Rename") },
        new("Delete", "Delete", "M 3,5 L 17,5 M 8,5 L 8,3 L 12,3 L 12,5 M 5,5 L 6,17 L 14,17 L 15,5 M 8.5,8 L 8.5,14 M 11.5,8 L 11.5,14",
            (h, p) => h.Delete(permanently: false))
        {
            Shortcut = "Del",
            InMenu = s => !s.Picked ? null
                : s.Kind is LocationKind.Folder or LocationKind.Device or LocationKind.Search ? new MenuShow("Delete")
                : s.Kind == LocationKind.Archive ? new MenuShow("Delete from the archive") : null
        },
        new("DeletePermanently", "Delete permanently", "M 3,5 L 17,5 M 8,5 L 8,3 L 12,3 L 12,5 M 5,5 L 6,17 L 14,17 L 15,5 M 8,8.5 L 12,13.5 M 12,8.5 L 8,13.5",
            (h, p) => h.Delete(permanently: true)) { Shortcut = "Shift+Del", InMenu = s => When(s.Picked && s.Kind is LocationKind.Folder or LocationKind.Search, "Delete permanently") },
        new("NewFolder", "New folder", "M 2,5 L 8,5 L 10,7 L 18,7 L 18,16 L 2,16 Z M 10,9.5 L 10,14.5 M 7.5,12 L 12.5,12", (h, p) => h.NewFolder())
            { Shortcut = "F7", InMenu = s => When(s.OnFolder && s.Kind is LocationKind.Folder or LocationKind.Archive or LocationKind.Device, "New folder") },
        new("NewArchive", "New archive…", "M 3,2 L 17,2 L 17,18 L 3,18 Z M 9,2 L 9,4 M 11,4 L 11,6 M 9,6 L 9,8 M 11,8 L 11,10 M 9,11 L 11,11 L 11,14 L 9,14 Z",
            (h, p) => h.NewArchive()) { Tip = "New empty archive", InMenu = s => When(s.OnFolder && s.Kind == LocationKind.Folder, "New archive…") },
        new("NewFile", "New file", "M 4,2 L 12,2 L 16,6 L 16,18 L 4,18 Z M 12,2 L 12,6 L 16,6 M 10,9 L 10,15 M 7,12 L 13,12", (h, p) => h.NewFile())
            { Shortcut = "Shift+F4", InMenu = s => When(s.OnFolder && s.Kind == LocationKind.Folder, "New file") },
        new("MoveToNewFolder", "Move into a new folder…", "M 2,5 L 8,5 L 10,7 L 18,7 L 18,16 L 2,16 Z M 6,11.5 L 13,11.5 M 11,9.5 L 13,11.5 L 11,13.5",
            (h, p) => h.MoveIntoNewFolder())
            { Tip = "Put the picked items into a new folder", InMenu = s => When(!s.Blank && s.Picked && s.Kind == LocationKind.Folder, "Move into a new folder…") },
        new("Touch", "Touch", "M 10,2 A 8,8 0 1 0 10,18 A 8,8 0 1 0 10,2 Z M 10,5 L 10,10 L 13.5,12",
            (h, p) => h.Touch())
            { Tip = "Set the modified time of the picked items to now", InMenu = s => When(!s.Blank && s.Picked && s.Kind is LocationKind.Folder or LocationKind.Search, "Touch (modified now)") },
        new("OpenWith", "Open with…", "M 3,3 L 9,3 L 9,9 L 3,9 Z M 11,3 L 17,3 L 17,9 L 11,9 Z M 3,11 L 9,11 L 9,17 L 3,17 Z M 12,14 L 16,14 M 14,12 L 14,16",
            Do((h, p) => h.OpenWith()))
            { Tip = "Pick the program to open it with", InMenu = s => When(!s.Blank && s.Current is { IsFolder: false, IsDrive: false } && s.Kind is LocationKind.Folder or LocationKind.Search && !s.OnDevice, "Open with…") },
        new("RunPowerShell", "Run with PowerShell", "M 2,4 L 18,4 L 18,16 L 2,16 Z M 5,8 L 8,10 L 5,12 M 10,12 L 14,12",
            Do((h, p) => h.RunWithPowerShell()))
            { Tip = "Run the script in PowerShell; Shift runs it as administrator", InMenu = s => When(!s.Blank && s.Current is { IsFolder: false, IsDrive: false } c && MainWindow.IsPowerShellScript(c.Path)
                && s.Kind is LocationKind.Folder or LocationKind.Search && !s.OnDevice, "Run with PowerShell") },
        new("RunAsAdmin", "Run as administrator", "M 10,2 L 17,5 L 17,10 Q 17,15 10,18 Q 3,15 3,10 L 3,5 Z M 10,6 L 10,11 M 10,13.5 L 10,14",
            Do((h, p) => h.RunElevated()))
            { Tip = "Run the program with administrator rights", InMenu = s => When(!s.Blank && s.Current is { IsFolder: false, IsDrive: false } c && MainWindow.CanRunAsAdmin(c.Path)
                && s.Kind is LocationKind.Folder or LocationKind.Search && !s.OnDevice, "Run as administrator") },
        new("CreateShortcut", "Create shortcut", "M 3,3 L 17,3 L 17,17 L 3,17 Z M 7,14 L 7,10 Q 7,7 10,7 L 13,7 M 11,5 L 13,7 L 11,9",
            (h, p) => h.CreateShortcutsBeside(p))
            { Tip = "A shortcut to each picked item, beside it", InMenu = s => When(!s.Blank && s.Picked && s.Kind is LocationKind.Folder or LocationKind.Search, "Create shortcut") },
        new("CreateTaskbarShortcut", "Create taskbar shortcut", "M 2,3 H 18 V 17 H 2 Z M 2,13 H 18 M 6,15 H 8 M 10,15 H 12 M 7,10 V 7 H 13 M 10,4 L 13,7 L 10,10",
            (h, p) => h.CreateShortcutsBeside(p, taskbar: true))
            { Tip = "Make a shortcut beside each picked item to drag onto the Windows taskbar", InMenu = s => When(!s.Blank && s.Picked && s.Kind is LocationKind.Folder or LocationKind.Search, "Create taskbar shortcut") },
        new("PinToStart", "Pin to Start", "M 2,2 H 9 V 9 H 2 Z M 11,2 H 18 V 9 H 11 Z M 2,11 H 9 V 18 H 2 Z M 11,11 H 18 V 18 H 11 Z",
            (h, p) => h.PinItem(p, taskbar: false))
            { InMenu = s => When(!s.Blank && s.Selected.Count == 1 && s.Kind is LocationKind.Folder or LocationKind.Search && !s.OnDevice, "Pin to Start") },
        new("PinToTaskbar", "Pin to taskbar", "M 2,14 H 18 V 18 H 2 Z M 7,2 H 13 V 6 L 15,9 H 5 L 7,6 Z M 10,9 V 12",
            (h, p) => h.PinItem(p, taskbar: true))
            { InMenu = s => When(!s.Blank && s.Selected.Count == 1 && s.Kind is LocationKind.Folder or LocationKind.Search && !s.OnDevice, "Pin to taskbar") },
        new("WindowsMenu", "More Windows options", "M 3,3 L 17,3 L 17,17 L 3,17 Z M 6,7 L 14,7 M 6,10 L 14,10 M 6,13 L 14,13",
            Do((h, p) => h.ShowWindowsMenu(p, blank: false, extended: false)))
            { Tip = "Windows' own right-click menu, with what other programs add (Shift+right-click)", InMenu = s => When(!s.OnDevice && s.Kind is LocationKind.Folder or LocationKind.Search or LocationKind.Computer, "More Windows options") },
        new("Properties", "Properties", "M 10,2 A 8,8 0 1 0 10,18 A 8,8 0 1 0 10,2 Z M 10,9 L 10,14 M 10,6 L 10,6.5", (h, p) => h.ShowProperties())
            { Shortcut = "Alt+Enter", InMenu = s => When(!s.OnDevice && (s.Kind != LocationKind.Archive || s.Current == null), "Properties") },
        new("WindowsProperties", "Windows properties", "M 3,3 L 17,3 L 17,17 L 3,17 Z M 3,7 L 17,7 M 10,10 L 10,14", Do((h, p) => h.ShowWindowsProperties()))
            { InMenu = s => When(!s.OnDevice && (s.Kind != LocationKind.Archive || s.Current == null), "Windows properties") },
        new("CalculateSizes", "Calculate sizes of the picked folders",
            "M 3,17 L 3,11 L 6,11 L 6,17 M 8.5,17 L 8.5,7 L 11.5,7 L 11.5,17 M 14,17 L 14,3 L 17,3 L 17,17 M 1.5,17 L 18.5,17", (h, p) => p.CalculateSizes())
        {
            Shortcut = "Ctrl+Shift+S", Button = "Sizes",
            // A right-click on blank space does every folder; the label says what it will do.
            InMenu = s =>
            {
                if (s.Kind != LocationKind.Folder || s.Panel.FoldersToMeasure(s.Blank) is not { Folders.Count: > 0 } sizing) return null;
                var label = sizing.All ? $"Calculate sizes (all {sizing.Folders.Count} folder{(sizing.Folders.Count == 1 ? "" : "s")})"
                    : sizing.Folders.Count == 1 ? $"Calculate size of {sizing.Folders[0].Name}"
                    : $"Calculate sizes ({sizing.Folders.Count} folders)";
                return new MenuShow(label, Run: () => s.Panel.CalculateSizes(all: s.Blank));
            }
        },
        new("CalculateAllSizes", "Calculate sizes of every folder",
            "M 1,1 L 19,1 L 19,19 L 1,19 Z M 5,16 L 5,11 M 10,16 L 10,7 M 15,16 L 15,4", (h, p) => p.CalculateSizes(all: true))
            { FolderOnly = true, Button = "All sizes", Tip = "Work out every folder's size here (Ctrl+Shift+S does just the picked folders)", InMenu = s => When(s.Kind == LocationKind.Folder, "Calculate sizes of every folder") },

        // Archives
        new("AddToArchive", "Add to archive…", "M 2,2 L 11,2 L 11,18 L 2,18 Z M 6,2 L 6,4 M 7.5,4 L 7.5,6 M 6,6 L 6,8 M 15.5,9 L 15.5,15 M 12.5,12 L 18.5,12",
            (h, p) => h.CreateArchive()) { Shortcut = "Alt+F5", Button = "Archive", InMenu = s => When(s.Picked && s.Kind == LocationKind.Folder, "Add to archive…") },
        // Each archive goes into a folder named after it, beside it or in the other panel.
        new("ExtractHere", "Extract here", "M 2,2 L 11,2 L 11,12 L 2,12 Z M 6,2 L 6,4 M 7.5,4 L 7.5,6 M 6.5,12 L 6.5,18 M 4.5,16 L 6.5,18 L 8.5,16 M 13,18 L 18,18",
            (h, p) => h.ExtractArchives(ExtractTo.Here)) { InMenu = s => When(s.ArchivesPicked, "Extract here") },
        new("ExtractToOther", "Extract to the other panel", "M 2,4 L 9,4 L 9,16 L 2,16 Z M 5,4 L 5,6 M 6.5,6 L 6.5,8 M 11,10 L 18,10 M 15.5,7.5 L 18,10 L 15.5,12.5",
            (h, p) => h.ExtractArchives(ExtractTo.OtherPanel))
            { Shortcut = "Alt+F9", Button = "Extract there", InMenu = s => When(s.ArchivesPicked, "Extract to the other panel", s.OtherFolder) },
        new("MountImage", "Mount", "M 10,3 A 7,7 0 1 0 10,17 A 7,7 0 1 0 10,3 Z M 10,8 A 2,2 0 1 0 10,12 A 2,2 0 1 0 10,8 Z",
            (h, p) => h.MountImage(p))
            { Tip = "Mount the disc image as a drive", InMenu = s => When(!s.Blank && s.Current is { IsFolder: false } c && ArchiveFormats.IsDiscImage(c.Path)
                && s.Kind is LocationKind.Folder or LocationKind.Search && !s.OnDevice && DiscMounts.DriveOf(c.Path) == null, "Mount") },
        new("UnmountImage", "Unmount", "M 10,3 A 7,7 0 1 0 10,17 A 7,7 0 1 0 10,3 Z M 7,7 L 13,13 M 13,7 L 7,13",
            (h, p) => h.UnmountImage(p))
            { Tip = "Unmount the disc image's drive", InMenu = s => When(!s.Blank && s.Current is { } c && (c.IsDrive ? DiscMounts.IsMountedImage(c.Path)
                : !c.IsFolder && ArchiveFormats.IsDiscImage(c.Path) && s.Kind is LocationKind.Folder or LocationKind.Search && !s.OnDevice && DiscMounts.DriveOf(c.Path) != null), "Unmount") },

        // Windows
        new("Terminal", "Open terminal here", "M 2,3 L 18,3 L 18,17 L 2,17 Z M 5,7 L 8,10 L 5,13 M 10,13 L 14,13",
            Do((h, p) => { if (p.Location.DiskFolder is { } folder) h.OpenTerminal(folder); }))
        {
            Button = "Terminal",
            // On a folder row, that folder.
            InMenu = s => s.Folder is not { } folder ? null
                : new MenuShow("Open terminal here", Run: () =>
                {
                    s.Host.OpenTerminal(s.Current is { IsFolder: true } && s.Kind != LocationKind.Archive ? s.Current.Path : folder);
                    return Task.CompletedTask;
                })
        },
        new("Explorer", "Show in Explorer", "M 2,5 L 8,5 L 10,7 L 18,7 L 18,16 L 2,16 Z M 9,11.5 L 14,11.5 M 12,9.5 L 14,11.5 L 12,13.5",
            Do((h, p) => { if (p.Location.DiskFolder is { } folder) h.ShellOpen(folder); }))
        {
            Button = "Explorer",
            // On a row, Explorer opens with it picked.
            InMenu = s => s.Kind is LocationKind.Folder or LocationKind.Search && s.Current is { } c
                ? new MenuShow("Show in Explorer", Run: () => { s.Host.ShowInExplorer(c.Path); return Task.CompletedTask; }) : null
        },

        // The app
        new("Settings", "Settings…",
            "M 13,10 A 3,3 0 1 0 7,10 A 3,3 0 1 0 13,10 M 16,10 A 6,6 0 1 0 4,10 A 6,6 0 1 0 16,10 M 10,1 L 10,4 M 10,16 L 10,19 M 1,10 L 4,10 M 16,10 L 19,10 M 3.6,3.6 L 5.8,5.8 M 14.2,14.2 L 16.4,16.4 M 3.6,16.4 L 5.8,14.2 M 14.2,5.8 L 16.4,3.6",
            (h, p) => h.OpenSettings()) { Shortcut = "Ctrl+," },
        new("ExportSettings", "Export settings…", "M 3,12 L 3,17 L 17,17 L 17,12 M 10,13 L 10,3 M 6,7 L 10,3 L 14,7",
            async (h, p) => { try { await h.ExportSettings(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { h.ShowNotice("Couldn't export the settings: " + e.Message); } })
            { Button = "Export" },
        new("ImportSettings", "Import settings…", "M 3,12 L 3,17 L 17,17 L 17,12 M 10,3 L 10,13 M 6,9 L 10,13 L 14,9",
            async (h, p) => { try { await h.ImportSettings(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { h.ShowNotice("Couldn't import the settings: " + e.Message); } })
            { Button = "Import" },
        new("CustomizeToolbar", "Customize the toolbar…", "M 2,3 L 18,3 L 18,8 L 2,8 Z M 5,5.5 L 7,5.5 M 9,5.5 L 11,5.5 M 13,5.5 L 15,5.5 M 6,18 L 6.5,15.5 L 13,9 L 15,11 L 8.5,17.5 Z",
            (h, p) => h.Customize(menu: false)) { Button = "Toolbar" },
        new("Customize", "Customize the right-click menu…", "M 3,4 L 17,4 M 3,8 L 17,8 M 3,12 L 11,12 M 3,16 L 9,16 M 12,18 L 12.5,15.5 L 17,11 L 19,13 L 14.5,17.5 Z",
            (h, p) => h.Customize(menu: true)) { Button = "Customize", InMenu = s => new MenuShow("Customize this menu…") },
        new("NewCommand", "Make a new command…", "M 2,3 L 18,3 L 18,17 L 2,17 Z M 5,7 L 8,10 L 5,13 M 13,9 L 13,15 M 10,12 L 16,12",
            (h, p) => h.OpenSettings(SettingsDialog.CommandsTab)) { Button = "New command" },
        new("Theme", "Color theme…",
            "M 10,1 C 5,1 1,5 1,10 C 1,15 5,19 10,19 C 12,19 13,18 12,16 C 11,14 12,13 14,13 L 16,13 C 18,13 19,12 19,10 C 19,5 15,1 10,1 Z M 6,6 A 1,1 0 1 0 6,8 A 1,1 0 1 0 6,6 M 10,4 A 1,1 0 1 0 10,6 A 1,1 0 1 0 10,4 M 14,6 A 1,1 0 1 0 14,8 A 1,1 0 1 0 14,6 M 5,11 A 1,1 0 1 0 5,13 A 1,1 0 1 0 5,11",
            Do((h, p) => h.Theme_Click(null, new Avalonia.Interactivity.RoutedEventArgs()))) { Button = "Theme" },
        new("CheckForUpdates", "Check for updates", "M 10,3 L 10,13 M 6,9 L 10,13 L 14,9 M 3,17 L 17,17", (h, p) => h.CheckForUpdates()) { Button = "Updates" },
    ];
}
