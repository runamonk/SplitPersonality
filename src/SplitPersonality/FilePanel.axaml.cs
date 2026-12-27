using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SplitPersonality.Core;
using Location = SplitPersonality.Core.Location;
using Shape = Avalonia.Controls.Shapes.Path;

namespace SplitPersonality;

// One side of the window: a folder, the list of drives, or the inside of an archive.
public partial class FilePanel : UserControl
{
    private const int HistoryLimit = 50;

    internal MainWindow? Host { get; set; }
    internal Location Location { get; private set; } = Location.Computer;
    internal ArchiveIndex? Archive { get; private set; }
    internal SortColumn Sort { get; private set; } = SortColumn.Name;
    internal bool Descending { get; private set; }

    private List<FileEntry> _entries = [];
    // Folder sizes from Calculate sizes, until the panel goes somewhere else.
    private Dictionary<string, long> _measured => _tab.Sizes;
    private CancellationTokenSource? _measuring;
    // The showing tab's history; each tab keeps its own.
    private List<Location> _back, _forward;
    private CancellationTokenSource? _loading;
    // Counts navigations started, so a tab can tell its own failed one from one cut short by the next.
    private int _navigations;
    private bool _loaded;
    // Null while there's no filter; "" once * has started one and nothing is typed yet.
    private string? _filter;
    // The search this panel is showing, and its handler, so the panel can stop listening when it moves on.
    private SearchRun? _search;
    private Action? _searchChanged;
    // The toolbar buttons that change with the folder, when they're on the toolbar.
    private Button? _backButton, _forwardButton, _upButton, _rootButton;
    private Shape? _favoriteIcon;
    private TextBlock? _driveText;
    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _refreshSoon = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private string _typeAhead = "";
    private long _typeAheadAt;
    // Drag: where the press was, and a row whose multi-selection waits for release before collapsing to it.
    private PointerPressedEventArgs? _dragPress;
    private Point _dragFrom;
    private FileRow? _collapseTo;
    private bool _dragging;

    public FilePanel()
    {
        // Starts the first drive read now rather than at the first click on Locations.
        _ = WarmDrives;
        _tab = new PanelTab();
        _tabs = [_tab];
        _back = _tab.Back;
        _forward = _tab.Forward;
        InitializeComponent();
        BuildToolbar();
        ShowPathLabel(true);
        PathBox.GotFocus += (_, _) => ShowPathLabel(false);
        PathBox.AddHandler(KeyDownEvent, PathBox_KeyDown, RoutingStrategies.Tunnel);
        PathBox.TextChanging += (_, _) => SuggestPaths();
        PathMatches.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(PathMatches).Properties.IsLeftButtonPressed ||
                e.Source is not Visual source || source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.Content is not string path) return;
            e.Handled = true;
            CompletePath(path);
        }, RoutingStrategies.Tunnel);
        Toolbar.ContextRequested += Toolbar_ContextRequested;
        _refreshSoon.Tick += async (_, _) => { _refreshSoon.Stop(); await Refresh(); };
        AddHandler(GotFocusEvent, (_, _) => Host?.SetActive(this), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) => Host?.SetActive(this), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, MouseBackForward, RoutingStrategies.Tunnel);
        List.AddHandler(KeyDownEvent, List_KeyDown, RoutingStrategies.Tunnel);
        List.AddHandler(TextInputEvent, List_TextInput, RoutingStrategies.Tunnel);
        List.AddHandler(PointerPressedEvent, List_PointerPressed, RoutingStrategies.Tunnel);
        List.AddHandler(PointerMovedEvent, List_PointerMoved, RoutingStrategies.Tunnel);
        List.AddHandler(PointerReleasedEvent, List_PointerReleased, RoutingStrategies.Tunnel);
        // The preview goes as soon as anything else happens.
        List.AddHandler(PointerExitedEvent, (_, _) => PreviewHover(null, false), handledEventsToo: true);
        List.AddHandler(PointerPressedEvent, (_, _) => PreviewHover(null, true), RoutingStrategies.Tunnel, handledEventsToo: true);
        List.AddHandler(PointerWheelChangedEvent, (_, _) => PreviewHover(null, true), RoutingStrategies.Tunnel, handledEventsToo: true);
        List.AddHandler(KeyDownEvent, (_, _) => PreviewHover(null, true), RoutingStrategies.Tunnel, handledEventsToo: true);
        List.AddHandler(PointerPressedEvent, NameHeader_Pressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        List.AddHandler(PointerReleasedEvent, (_, _) => Dispatcher.UIThread.Post(NameFillsAgain, DispatcherPriority.Background), RoutingStrategies.Bubble, handledEventsToo: true);
        List.SizeChanged += (_, _) => NameFillsAgain();
        ResultsLayout.SizeChanged += (_, _) => PlacePreview();
        PreviewScroll.SizeChanged += (_, _) =>
        {
            if (!SearchPreview.IsVisible) return;
            if (PreviewLineCount != _requestedLines) UpdatePreview();
            else DrawPreview();
        };
        PreviewScroll.ScrollChanged += (_, _) => DrawPreview();
        List.SelectionChanged += (_, _) => { if (!_rebuilding) SelectionMoved(); };
        List.ContextRequested += List_ContextRequested;
        DragDrop.SetAllowDrop(List, true);
        List.AddHandler(DragDrop.DragOverEvent, List_DragOver);
        List.AddHandler(DragDrop.DropEvent, List_Drop);
        DetachedFromVisualTree += (_, _) => { _watcher?.Dispose(); _refreshSoon.Stop(); _indexing?.Cancel(); _readingPreview?.Cancel(); };
    }

    private bool _rebuilding;

    private void SelectionMoved()
    {
        if (List.SelectedItems.Count > 0) SetCaret(null);
        // Same match still picked (more results came in, or a re-sort): leave the preview be so it can be read.
        if (Current?.Hit is { } same && ReferenceEquals(same, _indexedHit) && SearchPreview.IsVisible)
        {
            PlacePreview();
            UpdateStatus();
            return;
        }
        if (Current is { Hit: not null } selected && selected.Path != _previewPath)
        {
            _previewPath = selected.Path;
            _wholeFile = false;
            _extraLines = 0;
        }
        if ((Current != null || Location.Search == null) && !ReferenceEquals(_indexedHit, Current?.Hit)) IndexMatches();
        UpdatePreview();
        UpdateStatus();
    }

    internal bool IsActive
    {
        set => Classes.Set("active", value);
    }

    internal void SetSort(SortColumn sort, bool descending)
    {
        Sort = sort;
        Descending = descending;
        UpdateHeaders();
    }

    // Every name here, filtered out or not.
    internal IEnumerable<string> AllNames => _entries.Select(e => e.Name);

    internal List<FileEntry> SelectedEntries => List.SelectedItems.OfType<FileRow>().Select(r => r.Entry).ToList();

    // The row with the cursor.
    internal FileEntry? Current => (List.SelectedItem as FileRow)?.Entry;

    internal void FocusList()
    {
        List.Focus();
        if (List.SelectedItem == null && List.ItemsSource is IList<FileRow> { Count: > 0 } rows) List.SelectedItem = rows[0];
        if (List.SelectedItem != null) List.ScrollIntoView(List.SelectedItem, null);
    }

    // * or Ctrl+F: what's typed next narrows the list, and the filter shows in the status bar.
    internal void StartFilter()
    {
        if (_filter == null) SetFilter("");
        FocusList();
    }

    internal void FocusPath()
    {
        PathBox.Focus();
        PathBox.SelectAll();
    }

    internal string FilterText
    {
        get => _filter ?? "";
        set => SetFilter(value.Length > 0 ? value : null);
    }

    private void SetFilter(string? filter)
    {
        _filter = filter;
        if (_loaded) Rebuild(Current?.Name, SelectedEntries.Select(s => s.Name).ToList());
    }

    // False when it couldn't go there; the panel then stays where it was and says why.
    internal async Task<bool> Navigate(Location target, string? select = null, bool record = true, IReadOnlyCollection<string>? keepSelected = null,
        bool signedIn = false)
    {
        // A pinned tab stays put: going anywhere else opens a new tab, or a window if Settings says so.
        if (record && _tab.Pinned && _loaded && target != Location && Host != null)
        {
            await Host.OpenFromPinned(this, target, select);
            return true;
        }
        _navigations++;
        _loading?.Cancel();
        var loading = new CancellationTokenSource();
        _loading = loading;
        var token = loading.Token;
        List<FileEntry> entries;
        ArchiveIndex? archive = null;
        try
        {
            switch (target.Kind)
            {
                case LocationKind.Computer:
                    entries = await Task.Run(FolderListing.Drives, token);
                    break;
                case LocationKind.Folder:
                    entries = await Task.Run(() => FolderListing.List(target.Path, token), token);
                    break;
                case LocationKind.Device:
                    entries = await Task.Run(() => Devices.Folder(target.Path), token);
                    break;
                case LocationKind.Search:
                    entries = target.Search!.Snapshot();
                    break;
                case LocationKind.Network:
                    var recent = Host?.Settings.RecentFolders ?? [];
                    entries = await Task.Run(() => target == Location.Linux ? Network.Distros() : Network.Computers(recent), token);
                    break;
                default:
                    archive = Host == null ? null : await Host.ReadArchive(target.ArchivePath!);
                    if (archive == null) return false;
                    // A folder that isn't in the archive (typed by hand, or gone since) opens the archive's top.
                    if (!archive.HasFolder(target.Inner)) target = target.Inside("");
                    entries = archive.List(target.Inner);
                    break;
            }
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (loading != _loading) return false;
            // A network place that wants a login asks for one, then tries again.
            if (!signedIn && target.Kind == LocationKind.Folder && Network.WantsLogin(target.Path, e) && Host != null && await Host.SignIn(target.Path))
                return await Navigate(target, select, record, keepSelected, signedIn: true);
            Host?.ShowNotice($"Can't open {target.Display}: {e.Message}");
            return false;
        }
        if (loading != _loading) return false;

        var moved = Location != target;
        if (record && moved && _loaded)
        {
            _back.Add(Location);
            if (_back.Count > HistoryLimit) _back.RemoveAt(0);
            _forward.Clear();
        }
        _loaded = true;
        Location = target;
        _entries = entries;
        if (target == Location.Network) _ = RefreshWhenFound();
        Archive = archive;
        if (moved && (Host?.Settings.Display ?? new()).ClearFilterOnFolderChange) _filter = null;
        if (moved) _measuring?.Cancel();
        PathBox.Text = target.Display;
        PathLabel.Text = target.Display;
        Watch();
        Follow(target.Search);
        Rebuild(select, keepSelected);
        UpdateNavigationButtons();
        UpdateFavorite();
        UpdateDrive();
        if (moved) UpdateTabs();
        if (moved) Host?.FolderOpened(this);
        return true;
    }

    // Same place, fresh listing, same selection. A search runs again.
    // Network discovery adds computers when it's done; the list catches up if it's still showing.
    private async Task RefreshWhenFound()
    {
        var discovering = Network.Discover();
        if (discovering.IsCompleted) return;
        await discovering;
        if (Location == Location.Network) await Refresh();
    }

    internal Task Refresh()
    {
        if (Location.Search is { } search)
        {
            search.Stop();
            var again = new SearchRun(search.Query);
            again.Start();
            return Navigate(Location.Searching(again), record: false);
        }
        var selected = SelectedEntries.Select(e => e.Name).ToList();
        return Navigate(Location, Current?.Name, record: false, keepSelected: selected);
    }

    internal async Task GoUp()
    {
        if (Location.Up() is not { } up) return;
        // An archive that can't be listed any more still lets its parent open.
        if (!await Navigate(up.Location, up.Select) && up.Location.Kind == LocationKind.Archive)
            await Navigate(Location.Folder(Path.GetDirectoryName(up.Location.ArchivePath!)!), Path.GetFileName(up.Location.ArchivePath));
    }

    // The top of the drive (or share, or device) this panel is on. Null on the drive list, or already there.
    internal Location? Root()
    {
        var root = Location.Kind switch
        {
            LocationKind.Device => Location.DeviceRoot,
            _ when Location.DiskFolder is { } folder && Path.GetPathRoot(folder) is { Length: > 0 } top => Location.Folder(top),
            _ => null
        };
        return root == Location ? null : root;
    }

    internal async Task GoRoot()
    {
        if (Root() is { } root) await Navigate(root);
    }

    // A mouse's thumb buttons go back and forward in the panel under it.
    private async void MouseBackForward(object? sender, PointerPressedEventArgs e)
    {
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind is not (PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed)) return;
        e.Handled = true;
        await Run(kind == PointerUpdateKind.XButton1Pressed ? GoBack : GoForward);
    }

    internal bool CanGoBack => _back.Count > 0;
    internal bool CanGoForward => _forward.Count > 0;

    internal async Task GoBack()
    {
        if (_back.Count == 0) return;
        var target = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        var from = Location;
        if (await Navigate(target, record: false)) _forward.Add(from);
        UpdateNavigationButtons();
    }

    internal async Task GoForward()
    {
        if (_forward.Count == 0) return;
        var target = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        var from = Location;
        if (await Navigate(target, record: false)) _back.Add(from);
        UpdateNavigationButtons();
    }

    // Enter on a row: into a folder or archive, or the file opens in its own app.
    internal async Task OpenCurrent(bool withWindows = false)
    {
        if (List.SelectedItem is not FileRow row || Host == null) return;
        var entry = row.Entry;
        // A result opens as it would in its folder, but a folder or archive goes in a new tab beside the results,
        // which stay as they are.
        if (Location.Kind == LocationKind.Search)
        {
            if (entry.IsFolder) await NewTab(Location.Folder(entry.Path));
            else if (!withWindows && (Host.Settings.Archives ?? new()).OpenAsFolders && ArchiveFormats.IsArchive(entry.Path))
                await NewTab(Location.InArchive(entry.Path));
            else Host.ShellOpen(entry.Path);
            return;
        }
        if (Location.Kind == LocationKind.Archive)
        {
            if (entry.IsFolder) await Navigate(Location.Inside(entry.Key!));
            // An archive inside this one opens like a folder too, from a copy.
            else if (!withWindows && (Host.Settings.Archives ?? new()).OpenAsFolders && ArchiveFormats.IsArchive(entry.Name))
            {
                if (await Host.OpenNestedArchive(this, entry) is { } nested) await Navigate(nested);
            }
            else await Host.OpenArchiveEntry(this, entry);
            return;
        }
        // Phones and watches: their folders are browsed through the shell, their files open from a copy.
        if (Location.Kind == LocationKind.Device || entry.IsDrive && Devices.IsDevicePath(entry.Path))
        {
            if (entry.IsFolder) await Navigate(Location.OnDevice(entry.Path, entry.Name, Location));
            else await Host.OpenDeviceFile(entry);
            return;
        }
        if (entry.IsFolder) await Navigate(Location.Place(entry.Path) ?? Location.Folder(entry.Path));
        else if (!withWindows && (Host.Settings.Archives ?? new()).OpenAsFolders && ArchiveFormats.IsArchive(entry.Path))
            await Navigate(Location.InArchive(entry.Path));
        else Host.ShellOpen(entry.Path);
    }

    // A result's folder in a new tab beside the results, with it picked.
    internal async Task ShowInItsFolder()
    {
        if (List.SelectedItem is FileRow row && Path.GetDirectoryName(row.Entry.Path) is { } folder)
            await NewTab(Location.Folder(folder), row.Entry.Name);
    }

    internal void SelectAll() => List.SelectAll();

    internal void Select(string name)
    {
        if (List.ItemsSource is not IList<FileRow> rows) return;
        if (rows.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } row) return;
        List.SelectedItem = row;
        List.ScrollIntoView(row, null);
    }

    // Shows a search's results as they come in. The search runs on, and keeps its results, when the panel moves on.
    private void Follow(SearchRun? search)
    {
        ShowColumns(search);
        if (search == _search) return;
        if (_search != null && _searchChanged != null) _search.Changed -= _searchChanged;
        _search = search;
        _searchChanged = null;
        if (search == null) return;
        var pending = 0;
        _searchChanged = () =>
        {
            if (Interlocked.Exchange(ref pending, 1) != 0) return;
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref pending, 0);
                if (Location.Search != search) return;
                if (!search.Done && List.ItemsSource is ObservableCollection<FileRow> rows)
                {
                    AppendMatches(search, rows);
                    return;
                }
                if (_entries.Count == search.Count && _entries.Count > 0 && List.ItemsSource is not ObservableCollection<FileRow>)
                {
                    UpdateStatus();
                    return;
                }
                _entries = search.Snapshot();
                Rebuild(Current?.Name, SelectedEntries.Select(s => s.Name).ToList(), scroll: false);
            }, DispatcherPriority.Background);
        };
        search.Changed += _searchChanged;
        // It may have found more, or finished, between the listing and listening; catch up once.
        _searchChanged();
    }

    // Keep the rows under the pointer still while searching. Rebuild sorts them when the search finishes.
    private void AppendMatches(SearchRun search, ObservableCollection<FileRow> rows)
    {
        var added = search.Snapshot(_entries.Count, 128);
        if (added.Count > 0)
        {
            var display = Host?.Settings.Display ?? new();
            var filter = new NameFilter(FilterText);
            _entries.AddRange(added);
            foreach (var entry in added)
            {
                if (entry.IsHidden && (!display.ShowHidden || entry.IsSystem && !display.ShowSystem)) continue;
                _shownCount++;
                if (filter.Matches(entry.Name)) rows.Add(new FileRow(entry, display.ExactSizes));
            }
            FilterCount.Text = $"{rows.Count} of {_shownCount}";
            if (rows.Count > 0 && EmptyText.IsVisible)
            {
                EmptyText.IsVisible = false;
                List.SelectedItem = rows[0];
            }
            if (_entries.Count < search.Count) _searchChanged?.Invoke();
        }
        if (rows.Count == 0) EmptyText.Text = _shownCount > 0 ? "Nothing here matches the filter." : $"Searching…  {search.Read:N0} files read";
        UpdateStatus();
    }

    private int _shownCount;

    // After a delete or move: results that are gone go.
    internal void PruneResults()
    {
        if (Location.Search is not { } search) return;
        search.Prune();
        _entries = search.Snapshot();
        Rebuild(Current?.Name, SelectedEntries.Select(s => s.Name).ToList());
    }

    // Rebuilds the rows from the last listing: hidden files, filter and sort.
    internal void Rebuild(string? select = null, IReadOnlyCollection<string>? keepSelected = null, bool scroll = true)
    {
        var display = Host?.Settings.Display ?? new();
        var filter = new NameFilter(FilterText);
        var onDisk = Location.Kind is LocationKind.Folder or LocationKind.Search;
        var shown = _entries.Where(e => !onDisk || ((display.ShowHidden || !e.IsHidden) && (display.ShowSystem || !(e.IsHidden && e.IsSystem))))
            .ToList();
        var matching = shown.Where(e => filter.Matches(e.Name)).ToList();
        _shownCount = shown.Count;
        matching.Sort(Compare(display.FoldersFirst));
        var rows = new List<FileRow>(matching.Count);
        rows.AddRange(matching.Select(e => new FileRow(e, display.ExactSizes, folderSize: Measured(e))));
        // Swapping the rows clears the selection and puts it back; only react once it settles.
        _rebuilding = true;
        try
        {
            // Different folders can have matches with the same name.
            var paths = Location.Search != null && keepSelected is { Count: > 0 }
                ? SelectedEntries.Select(e => e.Path).ToHashSet(PathRules.Comparer) : null;
            var currentPath = paths != null ? Current?.Path : null;
            List.ItemsSource = Location.Search is { Done: false, Query.Text.Length: > 0 }
                ? new ObservableCollection<FileRow>(rows) : rows;

            var focus = paths != null ? rows.FirstOrDefault(r => PathRules.AreEqual(r.Entry.Path, currentPath))
                : select != null ? rows.FirstOrDefault(r => string.Equals(r.Name, select, StringComparison.OrdinalIgnoreCase)) : null;
            if (paths != null && focus != null) List.SelectedItem = focus;
            if (keepSelected is { Count: > 0 })
                foreach (var row in rows)
                    if (paths != null ? row != focus && paths.Contains(row.Entry.Path) : keepSelected.Contains(row.Name, StringComparer.OrdinalIgnoreCase))
                        List.SelectedItems.Add(row);
            focus ??= List.SelectedItems.OfType<FileRow>().FirstOrDefault() ?? rows.FirstOrDefault();
            if (focus != null)
            {
                if (!List.SelectedItems.Contains(focus)) List.SelectedItem = focus;
                if (scroll) List.ScrollIntoView(focus, null);
            }
        }
        finally { _rebuilding = false; }
        SelectionMoved();

        FilterChip.IsVisible = _filter != null;
        FilterLabel.Text = _filter is { Length: > 0 } ? $"Filter: {_filter}▏" : "Filter: type to narrow the list▏";
        FilterCount.Text = $"{matching.Count} of {shown.Count}";
        EmptyText.IsVisible = matching.Count == 0;
        EmptyText.Text = shown.Count > 0 ? "Nothing here matches the filter."
            : Location.Search is { } search ? search.Done ? search.Error ?? (search.Stopped ? "Stopped before anything turned up." : "Nothing found.")
                : search.Query.Text is { Length: > 0 } ? $"Searching…  {search.Read:N0} files read" : "Searching…"
            : Location.Kind == LocationKind.Archive ? "This archive is empty."
            : Location == Location.Network ? Network.Discovering ? "Looking for computers on the network…" : "No computers found. Type \\\\server in the folder box."
            : Location == Location.Linux ? "No Linux distros installed."
            : "This folder is empty.";
    }

    private Comparison<FileEntry> Compare(bool foldersFirst) => (a, b) =>
    {
        // Folders stay on top whichever way the list is sorted.
        if (foldersFirst && a.IsFolder != b.IsFolder) return a.IsFolder ? -1 : 1;
        var result = Sort switch
        {
            SortColumn.Size => Nullable.Compare(a.IsFolder ? Measured(a) : a.Size, b.IsFolder ? Measured(b) : b.Size),
            SortColumn.Type => string.Compare(a.IsFolder ? "" : a.Extension, b.IsFolder ? "" : b.Extension, StringComparison.OrdinalIgnoreCase),
            SortColumn.Modified => Nullable.Compare(a.Modified, b.Modified),
            SortColumn.Folder => NaturalComparer.Instance.Compare(Path.GetDirectoryName(a.Path), Path.GetDirectoryName(b.Path)),
            _ => 0
        };
        if (result == 0) result = NaturalComparer.Instance.Compare(a.Name, b.Name);
        return Descending ? -result : result;
    };

    private long? Measured(FileEntry entry) => entry.IsFolder && _measured.TryGetValue(entry.Path, out var size) ? size : null;

    // Works out folder sizes and shows them in the Size column; the tab keeps them, and those of every folder
    // underneath, until it closes. Runs in the background; leaving the folder stops it.
    // All measures every folder here; otherwise the picked folders, or every folder when none is picked.
    internal async Task CalculateSizes(bool all = false)
    {
        if (Location.Kind != LocationKind.Folder)
        {
            Host?.ShowNotice("Sizes can only be worked out for folders on disk.");
            return;
        }
        var (folders, _) = FoldersToMeasure(all);
        if (folders.Count == 0) return;
        _measuring?.Cancel();
        var measuring = new CancellationTokenSource();
        _measuring = measuring;
        // This tab's, even if another is shown by the time a size comes in.
        var sizes = _measured;

        // A bar and a running total on the folder being measured, and the total in the status bar, ten times a second.
        long done = 0, counted = 0;
        var index = 0;
        FileRow? working = null;
        // The row now showing a folder. A refresh (C:\ changes all the time) makes new rows, so look it up each time.
        FileRow? RowOf(string path) => ((IEnumerable<FileRow>?)List.ItemsSource ?? []).FirstOrDefault(r => string.Equals(r.Entry.Path, path, StringComparison.OrdinalIgnoreCase));
        void Tick(object? sender, EventArgs e)
        {
            if (measuring.IsCancellationRequested) return;
            var showing = RowOf(folders[index].Path);
            if (showing != working)
            {
                if (working != null) working.Working = null;
                working = showing;
            }
            var sofar = Interlocked.Read(ref counted);
            if (working != null) working.Working = SizeText.Short(sofar);
            var of = folders.Count > 1 ? $"  ·  {index + 1} of {folders.Count}" : "";
            SizingBar.Value = index;
            StatusText.Text = $"Sizing {folders[index].Name}{of}  ·  {SizeText.Short(done + sofar)} so far  ·  Esc stops";
        }
        SizingBar.Maximum = folders.Count;
        SizingBar.IsVisible = folders.Count > 1;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += Tick;
        timer.Start();
        try
        {
            for (index = 0; index < folders.Count; index++)
            {
                if (measuring.IsCancellationRequested) return;
                var path = folders[index].Path;
                Interlocked.Exchange(ref counted, 0);
                if (working != null) working.Working = null;
                working = RowOf(path);
                Tick(null, EventArgs.Empty);
                // No token for Task.Run itself: a cancelled start would throw, and Measure already stops when asked.
                var below = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                var size = await Task.Run(() => FolderSize.Measure(path, measuring.Token, total => Interlocked.Exchange(ref counted, total), below));
                if (working != null) working.Working = null;
                working = RowOf(path);
                if (working != null) working.Working = null;
                if (size is not { } bytes || measuring.IsCancellationRequested) return;
                done += bytes;
                foreach (var (folder, under) in below) sizes[folder] = under;
                sizes[path] = bytes;
                if (working != null) working.FolderSize = bytes;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Host?.ShowNotice($"Can't work out every size: {e.Message}"); }
        finally
        {
            timer.Stop();
            SizingBar.IsVisible = false;
            if (working != null) working.Working = null;
            if (_measuring == measuring) _measuring = null;
            UpdateStatus();
        }
        if (Sort == SortColumn.Size) Rebuild(Current?.Name, SelectedEntries.Select(e => e.Name).ToList());
    }

    // Sizes a change in folder makes wrong, in every tab here: its own, those of the folders above it,
    // and those of everything in it.
    internal void ForgetSizes(string folder)
    {
        foreach (var tab in _tabs)
            foreach (var known in tab.Sizes.Keys.Where(k => PathRules.IsSameOrDescendant(folder, k) || PathRules.IsSameOrDescendant(k, folder)).ToList())
                tab.Sizes.Remove(known);
    }

    internal (List<FileEntry> Folders, bool All) FoldersToMeasure(bool all = false)
    {
        var picked = all ? [] : SelectedEntries.Where(e => e.IsFolder).ToList();
        return picked.Count > 0 ? (picked, false) : (_entries.Where(e => e.IsFolder).ToList(), true);
    }

    // Esc while sizes are being worked out stops it; what's done so far stays.
    internal bool StopMeasuring()
    {
        if (_measuring is not { } measuring) return false;
        measuring.Cancel();
        return true;
    }

    private void UpdateStatus()
    {
        var folders = Location.Search?.Query.FilesOnly == true ? 0 : _entries.Count(e => e.IsFolder);
        var files = _entries.Count - folders;
        var selected = SelectedEntries;
        static string Plural(int n, string one) => n == 1 ? $"1 {one}" : $"{n} {one}{(one.EndsWith("ch") ? "es" : "s")}";
        var text = Location.Kind == LocationKind.Computer ? Plural(_entries.Count, "drive") : $"{Plural(folders, "folder")}, {Plural(files, "file")}";
        if (Location.Search is { } search)
            text = !search.Done ? $"Searching {search.Looking ?? search.Query.Root}…  {Plural(_entries.Count, "match")} so far"
                    + (search.Query.Text is { Length: > 0 } ? $", {search.Read:N0} files read" : "") + " (Esc stops)"
                : search.Restored ? $"{Plural(_entries.Count, "match")} saved{(search.Stopped ? ", partial" : "")} · Ctrl+R to refresh"
                : $"{Plural(_entries.Count, "match")} in {search.Took.TotalSeconds:0.0} s"
                    + (search.Query.Text is { Length: > 0 } ? $", {search.Read:N0} files read" : "") + (search.ViaEverything ? " with Everything" : "")
                    + (search.Stopped ? ", stopped" : "");
        if (selected.Count > 1 || selected.Count == 1 && !selected[0].IsFolder)
        {
            var bytes = selected.Sum(e => (e.IsFolder ? Measured(e) : e.Size) ?? 0);
            text += $"  ·  {selected.Count} selected" + (bytes > 0 ? $" ({SizeText.Short(bytes)})" : "");
        }
        if (Location.Kind == LocationKind.Archive && Archive != null)
            text += $"  ·  in {Path.GetFileName(Archive.ArchivePath)}" + (Archive.HasEncrypted ? ", password protected" : "");
        else if (Location.Kind == LocationKind.Folder && FreeSpace(Location.Path) is { } free)
            text += $"  ·  {SizeText.Short(free)} free";
        StatusText.Text = text;
    }

    private static long? FreeSpace(string path)
    {
        try { return Path.GetPathRoot(path) is { Length: > 0 } root && !root.StartsWith(@"\\") ? new DriveInfo(root).AvailableFreeSpace : null; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    private void UpdateHeaders()
    {
        // Columns are found by their sort name: the person may have dragged them into another order.
        foreach (var column in List.Columns)
        {
            if (column.SortMemberPath is not { } label) continue;
            column.Header = label == Sort.ToString() ? SortedHeader(label) : label;
        }
    }

    // The arrow is drawn rather than typed: a typed ▲ came out wider than measured and got cut in half.
    private Control SortedHeader(string label)
    {
        var arrow = new Shape
        {
            Data = Geometry.Parse(Descending ? "M 0,0 L 8,0 L 4,5 Z" : "M 0,5 L 8,5 L 4,0 Z"),
            Width = 8, Height = 5, VerticalAlignment = VerticalAlignment.Center
        };
        arrow.Bind(Shape.FillProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppTextBrush"));
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, arrow }
        };
    }

    private void UpdateNavigationButtons()
    {
        if (_backButton != null) _backButton.IsEnabled = _back.Count > 0;
        if (_forwardButton != null) _forwardButton.IsEnabled = _forward.Count > 0;
        if (_upButton != null) _upButton.IsEnabled = Location.Up() != null;
        if (_rootButton != null) _rootButton.IsEnabled = Root() != null;
    }

    // A filled star when this folder is a favorite.
    internal void UpdateFavorite()
    {
        if (_favoriteIcon == null) return;
        var favorite = Location.Kind != LocationKind.Computer && Host?.Settings.IsFavorite(Location.Path) == true;
        _favoriteIcon.Fill = favorite ? _favoriteIcon.Stroke : null;
    }

    // The drive button shows which drive this is.
    private void UpdateDrive()
    {
        if (_driveText == null) return;
        var root = Path.GetPathRoot(Location.DiskFolder ?? "") ?? "";
        var device = Location.DeviceRoot?.Name;
        _driveText.Text = device != null ? ShortName(device) : root.StartsWith(@"\\") ? "Network" : root.TrimEnd('\\');
        ToolTip.SetTip(_driveText, device);
        _driveText.IsVisible = _driveText.Text.Length > 0;
    }

    // Drive-letter size: the initials of the name before any " - " or " (", at most four.
    // "fenix 8 Pro - 51mm" → "F8P". A one-word name keeps its first three letters: "Pixel" → "Pix".
    internal static string ShortName(string name)
    {
        var cut = name.IndexOfAny(['(', '-']) is var at and > 0 && name[at - 1] == ' ' ? name[..at] : name;
        var words = cut.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "";
        if (words.Length == 1) return words[0].Length <= 3 ? words[0] : words[0][..3];
        return new string(words.Take(4).Select(w => char.ToUpperInvariant(w[0])).ToArray());
    }

    // Rebuilt from settings, so the buttons can be chosen and put in any order around the folder box.
    internal void BuildToolbar()
    {
        foreach (var child in Toolbar.Children.Where(c => c != PathBox && c != PathLabel).ToList()) Toolbar.Children.Remove(child);
        Toolbar.ColumnDefinitions.Clear();
        _backButton = _forwardButton = _upButton = _rootButton = null;
        _favoriteIcon = null;
        _driveText = null;
        var commands = Host?.Settings.Commands;
        foreach (var item in ToolbarItems.Parse(Host?.Settings.Display?.Toolbar, commands))
        {
            // In single pane, buttons aimed at the other panel go until both are back.
            var key = item;
            if (Host?.SinglePane == true)
            {
                var left = MenuItems.Leaves(key).Where(k => !OtherPanelOnly.Contains(k)).ToList();
                if (left.Count == 0) continue;
                if (MenuItems.IsSplit(key)) key = left.Count == 1 ? left[0] : MenuItems.Split(left);
            }
            var column = Toolbar.ColumnDefinitions.Count;
            Toolbar.ColumnDefinitions.Add(new ColumnDefinition(key == ToolbarItems.Path ? GridLength.Star : GridLength.Auto));
            Control control = key == ToolbarItems.Path ? PathBox : MenuItems.IsSplit(key) ? SplitTool(key)
                : MainWindow.FindCommand(key) is { } builtIn ? ToolButton(builtIn) : CommandButton(CustomCommands.Find(key, commands)!);
            Grid.SetColumn(control, column);
            if (control == PathBox) Grid.SetColumn(PathLabel, column);
            if (control != PathBox) Toolbar.Children.Add(control);
        }
        // Room from the buttons beside it; at the toolbar's ends, the toolbar's own margin is enough.
        var at = Grid.GetColumn(PathBox);
        PathBox.Margin = new Thickness(at > 0 ? 4 : 0, 0, at < Toolbar.ColumnDefinitions.Count - 1 ? 4 : 0, 0);
        // The trimmed path drawn over it moves with it.
        PathLabel.Margin = new Thickness(PathBox.Margin.Left + 11, 0, PathBox.Margin.Right + 32, 0);
        UpdateNavigationButtons();
        UpdateFavorite();
        UpdateDrive();
    }

    // Commands that only make sense with the other panel in view.
    internal static readonly HashSet<string> OtherPanelOnly = ["Swap", "Mirror", "OpenInOtherPanel", "ExtractToOther"];

    private Button ToolButton(AppCommand item)
    {
        var icon = new Shape { Width = 18, Height = 18, Stretch = Stretch.Uniform, StrokeThickness = 1.5, StrokeJoin = PenLineJoin.Round, Data = Geometry.Parse(item.Icon) };
        var button = new Button { Classes = { "quiet" }, [!HeightProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppToolSize"),
            [!MinWidthProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppToolSize"), Padding = new Thickness(5) };
        MainWindow.CenterIcon(icon, 18);
        Control content = icon;
        icon[!Shape.StrokeProperty] = button[!Button.ForegroundProperty];
        ToolTip.SetTip(button, ToolbarItems.Tip(item.Key));
        AutomationProperties.SetName(button, ToolbarItems.Label(item.Key));
        switch (item.Key)
        {
            case "Back": _backButton = button; break;
            case "Forward": _forwardButton = button; break;
            case "Up": _upButton = button; break;
            case "Root": _rootButton = button; break;
            case "Favorites": _favoriteIcon = icon; break;
            case "Drives":
                _driveText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
                content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { icon, _driveText } };
                button.Padding = new Thickness(5, 5, 8, 5);
                break;
        }
        button.Content = content;
        button.Click += async (_, _) =>
        {
            if (Host != null) await Host.Run(() => ToolClicked(item, button));
        };
        return button;
    }

    // A dropdown: its first choice's button, and an arrow beside it listing every choice.
    private StackPanel SplitTool(string key)
    {
        var commands = Host?.Settings.Commands;
        var choices = MenuItems.Choices(key);
        Button Face(string choice) => MainWindow.FindCommand(choice) is { } builtIn ? ToolButton(builtIn) : CommandButton(CustomCommands.Find(choice, commands)!);
        var face = Face(choices[0]);
        var chevron = new Shape { Width = 8, Height = 5, Stretch = Stretch.Uniform, StrokeThickness = 1.5, StrokeJoin = PenLineJoin.Round, Data = Geometry.Parse("M 0,0 L 4,4 L 8,0") };
        var arrow = new Button { Classes = { "quiet" }, Content = chevron, Padding = new Thickness(3, 5), MinWidth = 14,
            [!HeightProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppToolSize") };
        chevron[!Shape.StrokeProperty] = arrow[!Button.ForegroundProperty];
        var names = choices.Select(c => ToolbarItems.Name(c, commands)).ToList();
        ToolTip.SetTip(arrow, "More: " + string.Join(", ", names.Skip(1)));
        AutomationProperties.SetName(arrow, $"More choices for {names[0]}");
        arrow.Click += (_, _) =>
        {
            var flyout = new MenuFlyout();
            foreach (var choice in choices)
            {
                var item = new MenuItem { Header = ToolbarItems.Name(choice, commands) };
                if (MainWindow.FindCommand(choice) is { } builtIn)
                {
                    if (builtIn.Icon.Length > 0) item.Icon = MainWindow.Glyph(builtIn.Icon);
                    item.Click += async (_, _) => { if (Host != null) await Host.Run(() => ToolClicked(builtIn, face)); };
                }
                else if (CustomCommands.Find(choice, Host?.Settings.Commands) is { } command)
                {
                    if (CommandIcons.View(command) is { } icon) item.Icon = icon;
                    item.Click += (_, _) => Host?.RunCommand(command, this, elevate: MainWindow.ShiftHeld());
                }
                flyout.Items.Add(item);
            }
            FlyoutBase.SetAttachedFlyout(arrow, flyout);
            flyout.ShowAt(arrow);
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { face, arrow } };
    }

    // The program's own icon, with the label beside it when there is one. No icon and no label shows the name.
    private Button CommandButton(CustomCommand command)
    {
        var button = new Button { Classes = { "quiet" }, [!HeightProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppToolSize"),
            [!MinWidthProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppToolSize"), Padding = new Thickness(5), Tag = command };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        if (CommandIcons.View(command) is { } icon) content.Children.Add(icon);
        var text = command.Label is { Length: > 0 } label ? label : content.Children.Count == 0 ? command.Name : null;
        if (text != null)
        {
            content.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            button.Padding = new Thickness(5, 5, 8, 5);
        }
        button.Content = content;
        ToolTip.SetTip(button, command.Description is { Length: > 0 } about ? $"{command.Name}: {about}" : command.Name);
        AutomationProperties.SetName(button, command.Name);
        button.Click += (_, _) => Host?.RunCommand(command, this, elevate: MainWindow.ShiftHeld());
        return button;
    }

    // The drives and favorites buttons drop down a list; the rest do what they do anywhere, on this panel.
    private async Task ToolClicked(AppCommand item, Button button)
    {
        switch (item.Key)
        {
            case "Drives": await ShowDrives(button); break;
            case "Favorites": await ShowFavorites(button); break;
            default:
                Host!.SetActive(this);
                await item.Run(Host, this);
                break;
        }
    }

    private async Task OpenFolder(string path)
    {
        if (Location.Parse(path) is not { } target) { Host?.ShowNotice($"{path} isn't there any more."); return; }
        if (await Navigate(target)) FocusList();
    }

    // A folder in a menu: its name, with the whole path quieter beside it. A long path loses folders from
    // the middle, like the folder box, rather than running off the menu; hovering shows all of it.
    // A row fits the menu's usual width (456, less its margins): wider, the theme clips it rather than trimming.
    // No row in this menu has a shortcut, which would take a column every row keeps room for.
    // The path takes what's left beside the name, losing folders from the middle to fit.
    private static DockPanel FolderHeader(string path, string? shownAs = null)
    {
        var name = shownAs ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var title = new TextBlock { Text = string.IsNullOrEmpty(name) ? path : name, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(title, Dock.Left);
        var header = new DockPanel
        {
            MaxWidth = 388, Children =
            {
                title,
                new TextBlock { Text = path, Opacity = 0.55, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.PathSegmentEllipsis }
            }
        };
        ToolTip.SetTip(header, path);
        return header;
    }

    // Marks the one that is open now. Target is for places a path can't find again, such as devices.
    private MenuItem FolderItem(object header, string path, bool current, Location? target = null)
    {
        var item = new MenuItem { Header = header };
        if (current)
        {
            item.ToggleType = MenuItemToggleType.Radio;
            item.IsChecked = true;
        }
        item.Click += async (_, _) =>
        {
            if (Host == null) return;
            await Host.Run(async () =>
            {
                if (target == null) await OpenFolder(path);
                else if (await Navigate(target)) FocusList();
            });
        };
        return item;
    }

    // Read fresh each time, so a drive plugged in a moment ago is there. The same list as the star's.
    private Task ShowDrives(Control anchor) => ShowLocations(anchor, PlacementMode.BottomEdgeAlignedLeft);

    // The last drive list, shared by both panels and first read at startup. A mapped drive whose server is asleep can
    // take seconds to answer, so the menu opens on this at once and swaps in the fresh list if anything changed.
    internal static List<FileEntry>? _lastDrives;
    // How drives are read; tests hold it back.
    internal static Func<List<FileEntry>> ReadDrives = FolderListing.Drives;
    // The Locations menu last shown, for tests.
    internal MenuFlyout? LocationsShown { get; private set; }
    internal static readonly Task WarmDrives = Task.Run(() =>
    {
        try { ReadAndKeep(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    });
    private static readonly object DrivesLock = new();
    private static long _drivesAsked, _drivesKept;

    // Reads run side by side (a slow mapped drive, two panels), so one is kept only if it started after the one it
    // would replace: a slow old read can't put back a list from before a drive was plugged in.
    internal static List<FileEntry> ReadAndKeep()
    {
        long ticket;
        lock (DrivesLock) ticket = ++_drivesAsked;
        var drives = ReadDrives();
        lock (DrivesLock)
            if (ticket > _drivesKept)
            {
                _drivesKept = ticket;
                _lastDrives = drives;
            }
        return drives;
    }

    internal async Task ShowLocations(Control anchor, PlacementMode placement)
    {
        var reading = Task.Run(ReadAndKeep);
        if (_lastDrives is not { } last)
        {
            last = await reading;
            if (FavoritesMenu(last) is { } first)
            {
                first.Placement = placement;
                first.ShowAt(anchor);
                LocationsShown = first;
            }
            return;
        }
        if (FavoritesMenu(last) is not { } menu) return;
        menu.Placement = placement;
        menu.ShowAt(anchor);
        LocationsShown = menu;
        var fresh = await reading;
        if (fresh.SequenceEqual(last) || !menu.IsOpen || FavoritesMenu(fresh) is not { } rebuilt) return;
        var items = rebuilt.Items.ToList();
        rebuilt.Items.Clear();
        menu.Items.Clear();
        foreach (var item in items) menu.Items.Add(item);
    }

    // Each drive with its note, the one open now marked; Network, Linux and devices open as their own places.
    private void AddDrives(MenuFlyout menu, List<FileEntry> drives)
    {
        var current = Path.GetPathRoot(Location.DiskFolder ?? "") ?? "";
        foreach (var drive in drives)
        {
            Control header = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10, Children =
                {
                    new TextBlock { Text = drive.Name },
                    new TextBlock { Text = drive.Free is { } free && drive.Size is { } size ? $"{SizeText.Short(free)} free of {SizeText.Short(size)}" : drive.Note, Opacity = 0.55, FontSize = 11, VerticalAlignment = VerticalAlignment.Center }
                }
            };
            // How full it is, under its line; red when nearly full, as in Explorer.
            if (drive.Free is { } left && drive.Size is { } total && total > 0)
            {
                var used = 1 - (double)left / total;
                var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = used, Height = 3, MinHeight = 3, Margin = new Thickness(0, 3, 0, 0) };
                if (used >= 0.9) bar.Foreground = Brushes.IndianRed;
                header = new StackPanel { Children = { header, bar } };
            }
            if (Devices.IsDevicePath(drive.Path))
                menu.Items.Add(FolderItem(header, drive.Path, Location.DeviceRoot?.Path == drive.Path, Location.OnDevice(drive.Path, drive.Name, Location.Computer)));
            else if (Location.Place(drive.Path) is { } place) menu.Items.Add(FolderItem(header, drive.Path, Location == place, place));
            else menu.Items.Add(FolderItem(header, drive.Path, PathRules.AreEqual(drive.Path, current)));
        }
    }

    private Task ShowFavorites(Control anchor) => ShowLocations(anchor, PlacementMode.BottomEdgeAlignedRight);

    // One list for anywhere: the drives when given (with All drives), then the favorites, then adding and editing them.
    internal MenuFlyout? FavoritesMenu(List<FileEntry>? drives = null)
    {
        if (Host is not { } host) return null;
        // Folders on devices can't be found again by path next time, so they can't be favorites.
        var here = Location.Kind is not (LocationKind.Computer or LocationKind.Device or LocationKind.Search);
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        if (drives is { Count: > 0 })
        {
            AddDrives(menu, drives);
            var all = new MenuItem { Header = "All drives" };
            all.Click += async (_, _) =>
            {
                if (await Navigate(Location.Computer)) FocusList();
            };
            menu.Items.Add(all);
            menu.Items.Add(new Separator());
        }
        // One line between groups however the separators fall, and none at either end.
        foreach (var favorite in host.Settings.FavoriteList)
        {
            if (favorite == AppSettings.FavoriteSeparator)
            {
                if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
                continue;
            }
            var path = KnownFolders.Resolve(favorite);
            menu.Items.Add(FolderItem(FolderHeader(path, host.Settings.FavoriteName(favorite)), path, here && PathRules.AreEqual(path, Location.Path)));
        }
        if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
        // Only adding: one already a favorite is taken out in Edit favorites (or with Ctrl+D).
        if (!here || !host.Settings.IsFavorite(Location.Path))
        {
            // Ctrl+D goes in the row's own text: as a shortcut it would take a column every row keeps room for,
            // squeezing the paths. The key itself works either way.
            var shortcut = new TextBlock { Text = "Ctrl+D", Opacity = 0.65, Margin = new Thickness(24, 0, 0, 0) };
            DockPanel.SetDock(shortcut, Dock.Right);
            var add = new MenuItem { Header = new DockPanel { Children = { shortcut, new TextBlock { Text = "Add this folder to favorites" } } }, IsEnabled = here };
            add.Click += (_, _) => host.ToggleFavorite(this);
            menu.Items.Add(add);
        }
        var edit = new MenuItem { Header = "Edit favorites…" };
        edit.Click += async (_, _) => await host.Run(host.EditFavorites);
        menu.Items.Add(edit);
        return menu;
    }

    // The path box's dropdown: the last folders opened, newest first.
    private void ShowRecent()
    {
        PathPopup.IsOpen = false;
        var recent = Host?.Settings.RecentFolders ?? [];
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var path in recent)
            menu.Items.Add(FolderItem(FolderHeader(path), path, Location.Kind == LocationKind.Folder && PathRules.AreEqual(path, Location.Path)));
        if (recent.Length == 0) menu.Items.Add(new MenuItem { Header = "No recent folders yet", IsEnabled = false });
        menu.ShowAt(PathBox);
    }

    private void Toolbar_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Host is not { } host) return;
        e.Handled = true;
        var menu = new ContextMenu();
        var button = (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
        if (button?.Tag is CustomCommand command)
        {
            var edit = new MenuItem { Header = $"Edit {command.Name}…" };
            edit.Click += async (_, _) => await host.Run(() => host.OpenSettings(SettingsDialog.CommandsTab, command.Id));
            menu.Items.Add(edit);
        }
        // The drive button: the drive this panel is on.
        if (button != null && _driveText?.FindAncestorOfType<Button>() == button && host.DriveItems(Location) is { Count: > 0 } drive)
        {
            foreach (var item in drive) menu.Items.Add(item);
            menu.Items.Add(new Separator());
        }
        var customize = new MenuItem { Header = "Customize the toolbar…" };
        customize.Click += async (_, _) => await host.Run(() => host.Customize(menu: false));
        menu.Items.Add(customize);
        menu.Open(Toolbar);
    }

    // A folder on disk refreshes itself when something in it changes, a moment after the changes stop.
    private void Watch()
    {
        _refreshSoon.Stop();
        _watcher?.Dispose();
        _watcher = null;
        if (Location.Kind != LocationKind.Folder || !(Host?.Settings.Display ?? new()).AutoRefresh) return;
        try
        {
            _watcher = new FileSystemWatcher(Location.Path)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.Attributes,
                IncludeSubdirectories = false
            };
            FileSystemEventHandler changed = (sender, _) => Dispatcher.UIThread.Post(() =>
            {
                if (sender != _watcher) return;
                _refreshSoon.Stop();
                _refreshSoon.Start();
            });
            _watcher.Changed += changed;
            _watcher.Created += changed;
            _watcher.Deleted += changed;
            _watcher.Renamed += (s, e) => changed(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Some network folders can't be watched; Ctrl+R still refreshes them.
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    internal void ResetWatcher() => Watch();

    private void Recent_Click(object? sender, RoutedEventArgs e) => ShowRecent();
    private void ClearFilter_Click(object? sender, RoutedEventArgs e) => SetFilter(null);

    private void SuggestPaths()
    {
        var matches = PathBox.IsFocused && PathBox.Text is { Length: > 0 } text
            ? Host?.Settings.RecentFolders?.Where(path => path.StartsWith(text, StringComparison.OrdinalIgnoreCase)).ToArray()
            : null;
        if (matches is not { Length: > 0 })
        {
            PathPopup.IsOpen = false;
            return;
        }
        PathMatches.ItemsSource = matches;
        PathMatches.SelectedIndex = -1;
        PathPopup.Width = PathBox.Bounds.Width;
        PathPopup.IsOpen = true;
    }

    private void CompletePath(string path)
    {
        PathBox.Text = path;
        PathBox.CaretIndex = path.Length;
        PathPopup.IsOpen = false;
    }

    private async void PathBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (PathPopup.IsOpen && e.KeyModifiers == KeyModifiers.None)
        {
            if (e.Key is Key.Down or Key.Up)
            {
                e.Handled = true;
                var count = PathMatches.ItemCount;
                var index = PathMatches.SelectedIndex;
                PathMatches.SelectedIndex = e.Key == Key.Down ? (index + 1) % count : index <= 0 ? count - 1 : index - 1;
                PathMatches.ScrollIntoView(PathMatches.SelectedIndex);
                return;
            }
            if (e.Key == Key.Tab)
            {
                e.Handled = true;
                CompletePath((string)(PathMatches.SelectedItem ?? PathMatches.Items[0])!);
                return;
            }
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                PathPopup.IsOpen = false;
                return;
            }
            if (e.Key == Key.Enter && PathMatches.SelectedItem is string path) PathBox.Text = path;
        }
        if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.Alt)
        {
            e.Handled = true;
            ShowRecent();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            PathBox.Text = Location.Display;
            FocusList();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            PathPopup.IsOpen = false;
            var text = (PathBox.Text ?? "").Trim();
            if (text.StartsWith('~')) text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + text[1..];
            if (Location.Parse(text) is { } target)
            {
                if (await Navigate(target)) FocusList();
            }
            else Host?.ShowNotice($"Can't find {text}.");
        }
    }

    private void PathBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        PathPopup.IsOpen = false;
        PathBox.Text = Location.Display;
        ShowPathLabel(true);
    }

    // Not being typed in, the box shows its path trimmed in the middle, so the drive and the end both show.
    // Typing in it brings the whole path back.
    private void ShowPathLabel(bool show)
    {
        PathLabel.IsVisible = show;
        if (show) PathBox.Foreground = Avalonia.Media.Brushes.Transparent;
        else PathBox.ClearValue(TextBox.ForegroundProperty);
    }

    internal static readonly string[] HiddenInResultsAtFirst = ["Type"];
    private (DataGridLength Size, DataGridLength Type)? _placeWidths;

    private static string ColumnKey(DataGridColumn column) => column.SortMemberPath ?? column.Tag as string ?? "";

    private GridLength _previewWidth = new(2, GridUnitType.Star);

    private void PlacePreview()
    {
        var placement = Host?.Settings.Search?.Preview ?? PreviewPlacement.Auto;
        var right = SearchPreview.IsVisible && (placement == PreviewPlacement.Right ||
            placement == PreviewPlacement.Auto && ResultsLayout.Bounds.Width >= 1000);
        var below = SearchPreview.IsVisible && !right;
        if (PreviewRightSplitter.IsVisible == right && PreviewBelowSplitter.IsVisible == below) return;
        PreviewRightSplitter.IsVisible = right;
        PreviewBelowSplitter.IsVisible = below;
        // Collapse the unused side without losing the size set by dragging.
        var column = ResultsLayout.ColumnDefinitions[2];
        var row = ResultsLayout.RowDefinitions[2];
        if (column.Width.IsStar) _previewWidth = column.Width;
        column.Width = right ? _previewWidth : new GridLength(0);
        column.MinWidth = right ? 100 : 0;
        row.MinHeight = below ? 55 : 0;
        row.MaxHeight = below ? double.PositiveInfinity : 0;
        Grid.SetColumn(SearchPreview, right ? 2 : 0);
        Grid.SetRow(SearchPreview, right ? 0 : 2);
    }

    private CancellationTokenSource? _indexing;
    private SearchHit? _indexedHit;
    private List<(int Row, int Column, int Length)> _matches = [];
    private int _matchIndex;
    private SearchHit? _activeMatch;
    internal SearchHit? CurrentMatch => Current?.Hit == null ? null : _activeMatch;

    private async void IndexMatches()
    {
        _indexing?.Cancel();
        _matches = [];
        _matchIndex = 0;
        MatchNavigation.IsVisible = false;
        var entry = Current;
        _indexedHit = _activeMatch = entry?.Hit;
        if (entry?.Hit is not { } hit || Location.Search is not { } search) return;
        using var reading = new CancellationTokenSource();
        _indexing = reading;
        var token = reading.Token;
        try
        {
            await Task.Delay(150, token);
            var matches = await Task.Run(() => search.Query.TextMatcher() is { } matcher
                ? SearchRun.FindMatches(entry.Path, matcher, token) : [], token);
            if (token.IsCancellationRequested || matches.Count < 2) return;
            var index = matches.FindIndex(m => m.Row == hit.Row && m.Column == hit.Column);
            if (index < 0) return;
            _matches = matches;
            _matchIndex = index;
            MatchCount.Text = $"{index + 1} of {matches.Count}";
            MatchNavigation.IsVisible = true;
            _firstDrawn = -1;
            DrawPreview();
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException
            or ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException) { }
        finally { if (_indexing == reading) _indexing = null; }
    }

    private void MoveMatch_Click(object? sender, RoutedEventArgs e)
    {
        if (_matches.Count < 2 || _indexedHit == null) return;
        _matchIndex = (_matchIndex + (sender == NextMatch ? 1 : -1) + _matches.Count) % _matches.Count;
        MatchCount.Text = $"{_matchIndex + 1} of {_matches.Count}";
        var (row, column, length) = _matches[_matchIndex];
        _activeMatch = new SearchHit(row, column, row, [], column - 1, length);
        UpdatePreview(moving: true);
    }

    private CancellationTokenSource? _readingPreview;
    private const int PreviewLineHeight = 16;
    private int _extraLines, _requestedLines, _firstDrawn = -1, _lastDrawn;
    private bool _wholeFile;
    private SearchHit? _shownHit;
    private string? _previewPath;
    private int PreviewLineCount => _wholeFile ? int.MaxValue :
        Math.Max(7, (int)(PreviewScroll.Bounds.Height / PreviewLineHeight)) + _extraLines;

    private void MoreContext_Click(object? sender, RoutedEventArgs e)
    {
        _extraLines += 20;
        UpdatePreview();
    }

    private void ExpandPreview_Click(object? sender, RoutedEventArgs e)
    {
        _wholeFile = !_wholeFile;
        _extraLines = 0;
        UpdatePreview();
    }

    private async void UpdatePreview(bool moving = false)
    {
        _readingPreview?.Cancel();
        var previous = _shownHit;
        _shownHit = null;
        _firstDrawn = -1;
        MatchBands.Children.Clear();
        PreviewBody.Height = double.NaN;
        PreviewText.Margin = default;
        var entry = Current;
        var hit = CurrentMatch;
        SearchPreview.IsVisible = hit != null;
        PlacePreview();
        var runs = PreviewText.Inlines!;
        runs.Clear();
        if (entry == null || hit == null) return;
        MatchPosition.Text = $"Line {hit.Row}, column {hit.Column}";
        _requestedLines = PreviewLineCount;
        MoreContext.IsVisible = !_wholeFile;
        ExpandPreview.Content = _wholeFile ? "Back to match" : "Show entire file";
        ToolTip.SetTip(ExpandPreview, $"{ExpandPreview.Content} (Ctrl+E)");
        PreviewScroll.Offset = default;
        if (moving && _wholeFile && previous != null && previous.Lines.Count >= hit.Row &&
            previous.Lines[hit.Row - 1].Length >= hit.HighlightStart + hit.HighlightLength)
            hit = hit with { FirstRow = 1, Lines = previous.Lines };
        else if ((hit.Lines.Count == 0 || _requestedLines > 7) && Location.Search is { } search)
        {
            using var reading = new CancellationTokenSource();
            _readingPreview = reading;
            var token = reading.Token;
            if (hit.Lines.Count > 0)
            {
                _shownHit = hit;
                PreviewBody.Height = hit.Lines.Count * PreviewLineHeight;
                DrawPreview();
            }
            else runs.Add(new Run("Reading preview…"));
            SearchHit? found = null;
            var count = _requestedLines;
            try
            {
                if (!_wholeFile && _extraLines == 0) await Task.Delay(80, token);
                found = await Task.Run(() => search.Query.TextMatcher() is { } matcher
                    ? SearchRun.FindText(entry.Path, matcher, token, hit.Row, count, hit.Column) : null, token);
            }
            catch (OperationCanceledException) { return; }
            catch (ArgumentException) { }
            finally { if (_readingPreview == reading) _readingPreview = null; }
            if (token.IsCancellationRequested) return;
            _shownHit = null;
            _firstDrawn = -1;
            MatchBands.Children.Clear();
            PreviewBody.Height = double.NaN;
            runs.Clear();
            if (found == null || found.Column != hit.Column)
            {
                runs.Add(new Run("Saved match unavailable. Ctrl+R to refresh."));
                return;
            }
            hit = found;
        }
        _shownHit = hit;
        PreviewBody.Height = (double)hit.Lines.Count * PreviewLineHeight;
        DrawPreview();
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_shownHit, hit)) return;
            PreviewScroll.UpdateLayout();
            var center = (hit.Row - hit.FirstRow + 0.5) * PreviewLineHeight - PreviewScroll.Bounds.Height / 2;
            PreviewScroll.Offset = new Vector(0, Math.Max(0, center));
            DrawPreview();
            if (hit.HighlightStart == 0) return;
            PreviewScroll.UpdateLayout();
            var before = $"> {hit.Row,5}  " + hit.Lines[hit.Row - hit.FirstRow][..hit.HighlightStart];
            using var layout = new Avalonia.Media.TextFormatting.TextLayout(before, new Typeface(PreviewText.FontFamily),
                PreviewText.FontSize, PreviewText.Foreground);
            if (layout.WidthIncludingTrailingWhitespace > PreviewScroll.Viewport.Width - 80)
                PreviewScroll.Offset = new Vector(Math.Max(0, layout.WidthIncludingTrailingWhitespace - PreviewScroll.Viewport.Width / 2),
                    PreviewScroll.Offset.Y);
        }, DispatcherPriority.Loaded);
    }

    // Only build syntax runs for visible lines, even when showing the entire file.
    private void DrawPreview()
    {
        if (_shownHit is not { } hit || Current is not { } entry) return;
        var first = Math.Max(0, (int)(PreviewScroll.Offset.Y / PreviewLineHeight) - 2);
        var last = Math.Min(hit.Lines.Count, first + Math.Max(7, (int)(PreviewScroll.Bounds.Height / PreviewLineHeight) + 5));
        if (_firstDrawn == first && _lastDrawn == last) return;
        (_firstDrawn, _lastDrawn) = (first, last);
        PreviewText.Margin = new Thickness(0, first * (double)PreviewLineHeight, 0, 0);
        var runs = PreviewText.Inlines!;
        runs.Clear();
        var syntax = PreviewSyntax.For(entry.Extension);
        MatchBands.Children.Clear();
        var next = ~_matches.BinarySearch((hit.FirstRow + first, 0, 0));
        for (var i = first; i < last; i++)
        {
            var line = hit.Lines[i];
            var row = hit.FirstRow + i;
            if (i > first) runs.Add(new LineBreak());
            runs.Add(new Run($"{(row == hit.Row ? '>' : ' ')} {row,5}  "));
            var matched = row == hit.Row;
            if (matched || (next < _matches.Count && _matches[next].Row == row))
            {
                MatchBands.Children.Add(new Border
                {
                    Height = PreviewLineHeight, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, i * (double)PreviewLineHeight, 0, 0), Opacity = matched ? 0.65 : 0.35,
                    [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppSelectionBrush")
                });
                while (next < _matches.Count && _matches[next].Row == row) next++;
            }
            PreviewSyntax.AddLine(runs, line.Length > 4096 ? null : syntax, line,
                matched ? hit.HighlightStart : 0, matched ? hit.HighlightLength : 0);
        }
    }

    // Name always shows. Folder only belongs to results, and drives have no date.
    internal void ShowColumns(SearchRun? search)
    {
        // Drives show "2.45 TB free of 3.64 TB" under Size and their kind under Type, so those two share Modified's room;
        // a folder gets the widths back.
        var places = Location.Kind is LocationKind.Computer or LocationKind.Network;
        var size = List.Columns.First(c => c.SortMemberPath == "Size");
        var type = List.Columns.First(c => c.SortMemberPath == "Type");
        var modified = List.Columns.First(c => c.SortMemberPath == "Modified");
        if (places && _placeWidths == null)
        {
            _placeWidths = (size.Width, type.Width);
            var room = size.ActualWidth + type.ActualWidth + modified.ActualWidth is > 0 and var all ? all : 320;
            size.Width = new DataGridLength(Math.Max(size.ActualWidth, 170));
            type.Width = new DataGridLength(Math.Max(room - size.Width.Value, 150));
        }
        else if (!places && _placeWidths is { } widths)
        {
            (size.Width, type.Width) = widths;
            _placeWidths = null;
        }
        var display = Host?.Settings.Display ?? new();
        Classes.Set("byname", display.PickByName);
        var hidden = search != null ? display.HiddenResultColumns ?? HiddenInResultsAtFirst : display.HiddenColumns ?? [];
        var hadFolder = FolderColumn.IsVisible;
        foreach (var column in List.Columns)
        {
            var key = ColumnKey(column);
            column.IsVisible = key == "Name" || (!hidden.Contains(key) && key switch
            {
                "Folder" => search != null,
                "Modified" => Location.Kind is not (LocationKind.Computer or LocationKind.Network),
                _ => true
            });
        }
        if (hadFolder != FolderColumn.IsVisible || (search != _search && FolderColumn.IsVisible))
        {
            NameColumn.Width = FolderColumn.IsVisible ? DataGridLength.SizeToCells : new DataGridLength(3, DataGridLengthUnitType.Star);
            FolderColumn.Width = new DataGridLength(2, DataGridLengthUnitType.Star);
        }
        Dispatcher.UIThread.Post(NameFillsAgain, DispatcherPriority.Background);
    }

    internal MenuFlyout ColumnsMenu()
    {
        var search = Location.Search;
        var display = Host?.Settings.Display ?? new();
        var hidden = search != null ? display.HiddenResultColumns ?? HiddenInResultsAtFirst : display.HiddenColumns ?? [];
        var menu = new MenuFlyout();
        foreach (var column in List.Columns.OrderBy(c => c.DisplayIndex))
        {
            var key = ColumnKey(column);
            if (key == "Name" || (search == null && key == "Folder")
                || (key == "Modified" && Location.Kind is LocationKind.Computer or LocationKind.Network)) continue;
            var item = new MenuItem { Header = key, ToggleType = MenuItemToggleType.CheckBox, IsChecked = !hidden.Contains(key) };
            item.Click += (_, _) => Host?.ToggleColumn(search != null, key);
            menu.Items.Add(item);
        }
        return menu;
    }

    // Name fills the room the other columns leave. A fill column can only take room from the columns after it,
    // so while its edge is dragged it gets a fixed width and can grow past the panel, pushing the others over.
    private DataGridColumn NameColumn => List.Columns.First(c => c.SortMemberPath == "Name");
    private DataGridColumn FolderColumn => List.Columns.First(c => c.SortMemberPath == "Folder");

    private void NameHeader_Pressed(object? sender, PointerPressedEventArgs e)
    {
        var column = NameColumn;
        if ((!column.Width.IsStar && !column.Width.IsSizeToCells) || (e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) is not { } header) return;
        // Its own header, or the left edge of the next one, which drags the same line.
        var next = List.Columns.Where(c => c.IsVisible && c.DisplayIndex > column.DisplayIndex).MinBy(c => c.DisplayIndex);
        if (!Equals(header.Content, column.Header) && (next == null || !Equals(header.Content, next.Header) || e.GetPosition(header).X >= 8)) return;
        // Folder (in results) fills too; it holds its width while Name pushes it over.
        foreach (var fills in List.Columns.Where(c => c.Width.IsStar)) fills.Width = new DataGridLength(fills.ActualWidth);
    }

    // Back to filling once it's no wider than the room it would fill anyway.
    private void NameFillsAgain()
    {
        var name = NameColumn;
        if (name.Width.IsStar || (name.Width.IsSizeToCells && FolderColumn.Width.IsStar)) return;
        var bar = List.GetVisualDescendants().OfType<ScrollBar>().FirstOrDefault(b => b.Orientation == Orientation.Vertical && b.IsVisible);
        var room = List.Bounds.Width - (bar?.Bounds.Width ?? 0) - List.Columns.Where(c => c.IsVisible && c != name).Sum(c => c.ActualWidth);
        if (name.ActualWidth > room + 1) return;
        name.Width = FolderColumn.IsVisible ? DataGridLength.SizeToCells : new DataGridLength(3, DataGridLengthUnitType.Star);
        FolderColumn.Width = new DataGridLength(2, DataGridLengthUnitType.Star);
    }

    private void List_Sorting(object? sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;
        var column = e.Column.SortMemberPath switch
        {
            "Size" => SortColumn.Size, "Type" => SortColumn.Type, "Modified" => SortColumn.Modified, "Folder" => SortColumn.Folder, _ => SortColumn.Name
        };
        Descending = column == Sort && !Descending;
        Sort = column;
        UpdateHeaders();
        Rebuild(Current?.Name, SelectedEntries.Select(s => s.Name).ToList());
        Host?.SavePanels(saveResults: false);
    }

    private async void List_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (!OnRow(e.Source, v => e.GetPosition(v))) return;
        await OpenCurrent();
    }

    private async void List_KeyDown(object? sender, KeyEventArgs e)
    {
        if (SearchPreview.IsVisible)
        {
            var button = (e.Key, e.KeyModifiers) switch
            {
                (Key.G, KeyModifiers.Control) when MatchNavigation.IsVisible => NextMatch,
                (Key.G, KeyModifiers.Control | KeyModifiers.Shift) when MatchNavigation.IsVisible => PreviousMatch,
                (Key.M, KeyModifiers.Control) when MoreContext.IsVisible => MoreContext,
                (Key.E, KeyModifiers.Control) => ExpandPreview,
                _ => null
            };
            if (button != null)
            {
                e.Handled = true;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return;
            }
        }
        // While filtering, Backspace takes back a letter and Esc drops the filter.
        if (_filter != null && e.KeyModifiers == KeyModifiers.None && e.Key is Key.Escape or Key.Back)
        {
            e.Handled = true;
            SetFilter(e.Key == Key.Escape || _filter.Length == 0 ? null : _filter[..^1]);
            return;
        }
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && StopMeasuring())
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && Location.Search is { Done: false } running)
        {
            e.Handled = true;
            running.Stop();
            return;
        }
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.Enter, KeyModifiers.None):
                e.Handled = true;
                await OpenCurrent();
                break;
            case (Key.Enter, KeyModifiers.Shift):
                e.Handled = true;
                await OpenCurrent(withWindows: true);
                break;
            case (Key.Back, KeyModifiers.None):
                e.Handled = true;
                await GoUp();
                break;
            // Insert marks the row and moves on, the way two-panel file managers always have.
            case (Key.Insert, KeyModifiers.None) when List.SelectedItem is FileRow row:
                e.Handled = true;
                ToggleAndMoveDown(row);
                break;
        }
    }

    private void ToggleAndMoveDown(FileRow row)
    {
        if (List.ItemsSource is not IList<FileRow> rows) return;
        var marked = List.SelectedItems.OfType<FileRow>().ToList();
        if (marked.Contains(row)) marked.Remove(row);
        else marked.Add(row);
        var next = rows[Math.Min(rows.IndexOf(row) + 1, rows.Count - 1)];
        List.SelectedItems.Clear();
        // The cursor row goes in first so it becomes the current one; it stays marked only if it was.
        List.SelectedItem = next;
        if (!marked.Contains(next)) List.SelectedItems.Remove(next);
        foreach (var r in marked) if (!List.SelectedItems.Contains(r)) List.SelectedItems.Add(r);
        List.ScrollIntoView(next, null);
    }

    // Typing a name jumps to it; a pause starts a new search. * starts a filter instead, and then typing goes into it.
    private void List_TextInput(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        // \ goes to the top of the drive, as in Directory Opus. No name starts with one, so type-ahead loses nothing.
        if (_filter == null && e.Text == "\\")
        {
            e.Handled = true;
            _ = Host?.Run(GoRoot);
            return;
        }
        // Text can come in more than one letter at a time, from a paste or an input method.
        if (_filter != null || e.Text.StartsWith('*'))
        {
            e.Handled = true;
            SetFilter(_filter == null ? e.Text[1..] : _filter + e.Text);
            return;
        }
        if (List.ItemsSource is not IList<FileRow> rows) return;
        e.Handled = true;
        var now = Environment.TickCount64;
        _typeAhead = now - _typeAheadAt > 900 ? e.Text : _typeAhead + e.Text;
        _typeAheadAt = now;
        var start = List.SelectedItem is FileRow current ? rows.IndexOf(current) : 0;
        // A repeated single letter steps through the names that start with it.
        var step = _typeAhead.Length == 1 ? 1 : 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[(start + step + i) % rows.Count];
            if (!row.Name.StartsWith(_typeAhead, StringComparison.CurrentCultureIgnoreCase)) continue;
            List.SelectedItem = row;
            List.ScrollIntoView(row, null);
            return;
        }
    }

    private FileRow? RowAt(object? source) => ((source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true))?.DataContext as FileRow;

    // Whether a click on a row counts as on it. With PickByName only the Name cell does; beside it is the folder,
    // as on blank space. The cell itself is checked, so a list scrolled sideways still gets it right.
    private bool OnRow(object? source, Func<Visual, Point> at)
    {
        if ((source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true) is not { } row) return false;
        if (Host?.Settings.Display?.PickByName == false) return true;
        // Name is always the first column, and the columns can't be reordered.
        if (row.GetVisualDescendants().OfType<DataGridCell>().FirstOrDefault() is not { } name) return true;
        var x = at(name).X;
        return x >= 0 && x < name.Bounds.Width;
    }

    private FileRow? _caret;

    private void SetCaret(FileRow? row)
    {
        if (_caret != null) _caret.Caret = false;
        _caret = row;
        if (row != null) row.Caret = true;
    }

    // The last right-click was beside a name, so its menu is the folder's.
    private bool _besideName;

    private void List_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(List);
        var row = RowAt(e.Source);
        _collapseTo = null;
        _dragPress = null;
        _besideName = false;
        if (row != null && !OnRow(e.Source, v => e.GetPosition(v)))
        {
            // Beside a name: the selection goes and the row is just outlined; a right-click is about the folder.
            e.Handled = true;
            List.Focus();
            if (point.Properties.IsRightButtonPressed) _besideName = true;
            if (point.Properties.IsRightButtonPressed || point.Properties.IsLeftButtonPressed && e.KeyModifiers == KeyModifiers.None)
            {
                // Picking it first moves the keyboard cursor there; clearing keeps the cursor.
                List.SelectedItem = row;
                List.SelectedItems.Clear();
                SetCaret(row);
            }
            return;
        }
        if (point.Properties.IsRightButtonPressed)
        {
            // Right-clicking a row outside the selection picks it, as Explorer does.
            if (row != null && !List.SelectedItems.Contains(row)) List.SelectedItem = row;
            // A right-button drag out gets Windows' own Copy here / Move here menu.
            if (row != null && OperatingSystem.IsWindows())
            {
                _dragPress = e;
                _dragFrom = point.Position;
            }
            return;
        }
        if (!point.Properties.IsLeftButtonPressed || row == null || e.ClickCount > 1) return;
        _dragPress = e;
        _dragFrom = point.Position;
        // Pressing inside a multi-selection keeps it, so it can be dragged; a click without a drag picks just this row.
        if (e.KeyModifiers == KeyModifiers.None && List.SelectedItems.Count > 1 && List.SelectedItems.Contains(row))
        {
            _collapseTo = row;
            e.Handled = true;
            List.Focus();
        }
    }

    private async void List_PointerMoved(object? sender, PointerEventArgs e)
    {
        var buttons = e.GetCurrentPoint(List).Properties;
        PreviewHover(e.Source, buttons.IsLeftButtonPressed || buttons.IsRightButtonPressed || buttons.IsMiddleButtonPressed);
        if (_dragPress == null || _dragging || !buttons.IsLeftButtonPressed && !buttons.IsRightButtonPressed) return;
        var position = e.GetPosition(List);
        if (Math.Abs(position.X - _dragFrom.X) < 6 && Math.Abs(position.Y - _dragFrom.Y) < 6) return;
        var press = _dragPress;
        _dragPress = null;
        _collapseTo = null;
        if (Location.Kind != LocationKind.Folder || TopLevel.GetTopLevel(this) is not { StorageProvider: { } storage } top) return;
        // Windows: Explorer's own drag, so every program that takes files from Explorer takes these.
        if (OperatingSystem.IsWindows() && top.TryGetPlatformHandle()?.Handle is { } window && window != IntPtr.Zero)
        {
            var paths = SelectedEntries.Select(entry => entry.Path).ToList();
            press.Pointer.Capture(null);
            _dragging = true;
            try
            {
                if (buttons.IsLeftButtonPressed && e.KeyModifiers == KeyModifiers.Alt &&
                    paths.Count == 1 && Shortcuts.IsShortcut(paths[0]) && File.Exists(paths[0]))
                {
                    try { ShellMenu.DragTaskbarShortcut(window, paths[0]); }
                    catch (Exception error) { Host?.ShowNotice($"Couldn't drag the taskbar shortcut: {error.Message}"); }
                    return;
                }
                if (ShellMenu.Drag(window, paths) != null) return;
            }
            finally { _dragging = false; }
            if (!buttons.IsLeftButtonPressed) return;
        }
        var data = new DataTransfer();
        foreach (var entry in SelectedEntries)
        {
            IStorageItem? item = entry.IsFolder ? await storage.TryGetFolderFromPathAsync(entry.Path) : await storage.TryGetFileFromPathAsync(entry.Path);
            if (item != null) data.Add(DataTransferItem.CreateFile(item));
        }
        if (data.Items.Count == 0) return;
        _dragging = true;
        try { await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy | DragDropEffects.Move); }
        finally { _dragging = false; }
    }

    private void List_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_collapseTo is { } row) List.SelectedItem = row;
        _collapseTo = null;
        _dragPress = null;
    }

    private void List_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        if ((e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) is { } header)
        {
            ColumnsMenu().ShowAt(header, showAtPointer: true);
            return;
        }
        // A click that lands on no row is about the folder itself; the keyboard's menu key is about the selection.
        var mouse = e.TryGetPosition(List, out _);
        var blank = (RowAt(e.Source) == null || _besideName) && mouse;
        _besideName = false;
        // A folder's menu has nothing picked, or file items would creep back in.
        if (blank) List.SelectedItems.Clear();
        // Shift+right-click is Windows' own menu, as in Explorer.
        if (mouse && MainWindow.ShiftHeld() && Host != null && Host.ShowWindowsMenu(this, blank, extended: true)) return;
        Host?.ShowContextMenu(this, List, blank);
    }

    // Shift moves, Ctrl copies; otherwise it moves on the same drive and copies to another, like Explorer.
    private DragDropEffects EffectFor(DragEventArgs e, IReadOnlyList<string> sources, string target)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return DragDropEffects.Move;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) return DragDropEffects.Copy;
        var root = Path.GetPathRoot(target);
        return sources.All(s => string.Equals(Path.GetPathRoot(s), root, StringComparison.OrdinalIgnoreCase)) ? DragDropEffects.Move : DragDropEffects.Copy;
    }

    // Dropped on a folder row it goes into that folder; anywhere else, into this panel's folder.
    private string? DropTarget(DragEventArgs e) =>
        Location.Kind != LocationKind.Folder ? null
        : RowAt(e.Source) is { IsFolder: true } row ? row.Entry.Path : Location.Path;

    private static List<string> DroppedPaths(DragEventArgs e) =>
        (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().ToList();

    private void List_DragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = DropEffect(e, Location, Location.Kind == LocationKind.Folder ? DropTarget(e) : null);

    private async void List_Drop(object? sender, DragEventArgs e) =>
        await DropOnto(e, Location, Location.Kind == LocationKind.Folder ? DropTarget(e) : null, List);

    // What a drag would do over this place: a folder (the row's, if it's dropped on one), an archive or a device.
    private DragDropEffects DropEffect(DragEventArgs e, Location place, string? folder)
    {
        var sources = DroppedPaths(e);
        if (sources.Count == 0) return DragDropEffects.None;
        // Into an archive or onto a device it copies, or moves with Shift; an archive can't go inside itself.
        if (place.Kind == LocationKind.Device)
            return e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? DragDropEffects.Move : DragDropEffects.Copy;
        if (place.Kind == LocationKind.Archive)
            return sources.Any(s => PathRules.IsSameOrDescendant(place.ArchivePath!, s)) ? DragDropEffects.None
                : e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? DragDropEffects.Move : DragDropEffects.Copy;
        return folder == null || sources.Any(s => PathRules.AreEqual(s, folder)) ? DragDropEffects.None : EffectFor(e, sources, folder);
    }

    private async Task DropOnto(DragEventArgs e, Location place, string? folder, Control anchor)
    {
        var sources = DroppedPaths(e);
        if (sources.Count == 0 || Host == null || DropEffect(e, place, folder) == DragDropEffects.None) return;
        // Ctrl copies and Shift moves straight away; a plain drop asks. Set before anything is awaited,
        // which is when the drag source reads it. A drop that asks says "copy", so Explorer never deletes
        // anything itself: a move is done here.
        bool? asked = null;
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.DragEffects = DragDropEffects.Copy;
            // Archives dropped on a folder can also be unpacked there.
            var extractable = place.Kind == LocationKind.Folder && sources.All(s => ArchiveFormats.IsArchive(s) && File.Exists(s)) ? sources : null;
            // Moving things into the folder they're already in does nothing, so it isn't offered.
            var canMove = place.Kind != LocationKind.Folder || !sources.All(s => PathRules.AreEqual(Path.GetDirectoryName(s) ?? "", folder!));
            var choice = await AskCopyOrMove(anchor, e.GetPosition(anchor), place.Kind == LocationKind.Archive, extractable, canMove,
                canLink: place.Kind == LocationKind.Folder);
            if (choice == null) return;
            if (choice == DropChoice.Shortcut)
            {
                await Host.Run(() => Host.CreateShortcuts(sources, folder!));
                return;
            }
            if (choice is DropChoice.ExtractHere or DropChoice.ExtractToFolder)
            {
                await Host.Run(() => Host.ExtractArchiveFiles(sources, folder!, ownFolder: choice == DropChoice.ExtractToFolder));
                return;
            }
            asked = choice == DropChoice.Move;
        }
        if (place.Kind == LocationKind.Device)
        {
            var moving = asked ?? e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (asked == null) e.DragEffects = moving ? DragDropEffects.Move : DragDropEffects.Copy;
            await Host.Run(() => Host.SendToDevice(this, sources, moving, place.Path));
            return;
        }
        if (place.Kind == LocationKind.Archive)
        {
            var into = asked ?? e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (asked == null) e.DragEffects = into ? DragDropEffects.Move : DragDropEffects.Copy;
            await Host.Run(() => Host.AddToArchive(place, sources, into, confirm: false));
            return;
        }
        var move = asked ?? EffectFor(e, sources, folder!) == DragDropEffects.Move;
        if (asked == null) e.DragEffects = move ? DragDropEffects.Move : DragDropEffects.Copy;
        if (!move && sources.Count == 1 && PathRules.AreEqual(Path.GetDirectoryName(sources[0]) ?? "", folder!))
        {
            await Host.Run(() => Host.CopyBeside(sources[0]));
            return;
        }
        await Host.Transfer(sources, folder!, move, confirm: false);
    }

    private enum DropChoice { Copy, Move, Shortcut, ExtractHere, ExtractToFolder }

    // Null when the menu is dismissed. Extract choices show only when archives are given.
    private Task<DropChoice?> AskCopyOrMove(Control anchor, Point at, bool archive, IReadOnlyList<string>? archives, bool canMove, bool canLink)
    {
        var answer = new TaskCompletionSource<DropChoice?>();
        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.AnchorAndGravity,
            PlacementRect = new Rect(at, new Size(1, 1)),
            PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft,
            PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight,
        };
        MenuItem Choice(string header, DropChoice? choice)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => answer.TrySetResult(choice);
            return item;
        }
        menu.Items.Add(Choice(archive ? "Add to the archive" : "Copy here", DropChoice.Copy));
        if (canMove) menu.Items.Add(Choice(archive ? "Move into the archive" : "Move here", DropChoice.Move));
        if (canLink) menu.Items.Add(Choice("Create shortcut here", DropChoice.Shortcut));
        menu.Items.Add(new Separator());
        if (archives != null)
        {
            menu.Items.Add(Choice("Extract here", DropChoice.ExtractHere));
            menu.Items.Add(Choice(archives.Count == 1 ? $"Extract to \"{MainWindow.StripArchiveExtension(Path.GetFileName(archives[0]))}\\\"" : "Extract each to its own folder",
                DropChoice.ExtractToFolder));
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Choice("Cancel", null));
        // Closed comes before a click's handler runs, so the answer waits a turn before giving up.
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(() => answer.TrySetResult(null));
        DropMenu = menu;
        menu.Open(anchor);
        return answer.Task;
    }

    // The menu a plain drop opens, for tests.
    internal ContextMenu? DropMenu { get; private set; }
}
