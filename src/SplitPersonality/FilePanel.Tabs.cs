using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SplitPersonality.Core;
using Location = SplitPersonality.Core.Location;
using Dynamic = Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension;

namespace SplitPersonality;

// One of a panel's tabs: where it is, its back and forward history, and its sort. The panel shows one at a time.
internal sealed class PanelTab
{
    public Location Location = Location.Computer;
    public List<Location> Back = [], Forward = [];
    public SortColumn Sort;
    public bool Descending;
    // What Ctrl+F last looked for from here.
    public SearchQuery? LastSearch;
    // Stays on its folder: going anywhere else opens a new tab (or window). Pinned tabs come first.
    public bool Pinned;
    // Folder sizes Calculate sizes worked out here, every folder under the ones measured too, until the tab closes.
    public Dictionary<string, long> Sizes = new(StringComparer.OrdinalIgnoreCase);
}

public partial class FilePanel
{
    private List<PanelTab> _tabs;
    private PanelTab _tab;
    // Tabs in the order they were last shown, latest last, so closing one goes back to the one before.
    private readonly List<PanelTab> _used = [];

    internal int TabCount => _tabs.Count;
    internal int ShowingTab => _tabs.IndexOf(_tab);
    internal bool Pinned => _tab.Pinned;
    private int PinnedCount => _tabs.Count(t => t.Pinned);
    // New tabs go after this one, but never among the pinned ones.
    private int NextSpot => Math.Max(_tabs.IndexOf(_tab) + 1, PinnedCount);

    internal SearchQuery? LastSearch
    {
        get => _tab.LastSearch;
        set => _tab.LastSearch = value;
    }

    internal IReadOnlyList<Location> TabLocations
    {
        get { SaveTab(); return _tabs.Select(t => t.Location).ToList(); }
    }

    // The showing tab's copy of where the panel is is only brought up to date when it matters.
    private void SaveTab()
    {
        _tab.Location = Location;
        _tab.Sort = Sort;
        _tab.Descending = Descending;
    }

    // A new tab next to this one, on the given place or on this tab's.
    // Select picks a row there, such as the file a search found.
    internal async Task NewTab(Location? at = null, string? select = null)
    {
        SaveTab();
        var tab = new PanelTab { Location = at ?? Location, Sort = Sort, Descending = Descending };
        // Results sort by folder; that column isn't in an ordinary folder.
        if (tab.Sort == SortColumn.Folder && tab.Location.Kind != LocationKind.Search) tab.Sort = SortColumn.Name;
        _tabs.Insert(NextSpot, tab);
        await ShowTab(tab, save: false, select);
    }

    // Tabs after this one, in order, without leaving this one.
    internal void AddTabs(IEnumerable<Location> places)
    {
        SaveTab();
        var at = NextSpot;
        foreach (var place in places) _tabs.Insert(at++, new PanelTab { Location = place, Sort = Sort, Descending = Descending });
        UpdateTabs();
    }

    // The last tab can't close: a panel always shows somewhere.
    internal async Task CloseTab(PanelTab? tab = null)
    {
        tab ??= _tab;
        // A pinned tab is unpinned first.
        if (_tabs.Count < 2 || tab.Pinned) return;
        var index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        // A search still running in a closed tab has nobody to show its results to.
        if (tab != _tab) tab.Location.Search?.Stop();
        else Location.Search?.Stop();
        if (tab == _tab) await ShowTab(LastUsed(index), save: false);
        else UpdateTabs();
    }

    // Hidden by single pane: every tab goes, pinned too, and one is left on the drive list,
    // so nothing here keeps a folder or archive open.
    internal async Task Park()
    {
        foreach (var tab in _tabs) tab.Location.Search?.Stop();
        Location.Search?.Stop();
        _used.Clear();
        var parked = new PanelTab { Location = Location.Computer, Sort = Sort == SortColumn.Folder ? SortColumn.Name : Sort, Descending = Descending };
        _tabs = [parked];
        await ShowTab(parked, save: false);
    }

    // The tab, with its history, goes after the other panel's tab and is shown there. The last tab is copied instead.
    internal async Task MoveTabToOther(PanelTab? tab = null)
    {
        tab ??= _tab;
        if (Host?.Other(this) is not { } other) return;
        SaveTab();
        if (_tabs.Count < 2)
        {
            await other.NewTab(tab.Location);
            return;
        }
        var index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        if (tab == _tab) await ShowTab(LastUsed(index), save: false);
        else UpdateTabs();
        await other.TakeTab(tab);
    }

    private async Task TakeTab(PanelTab tab)
    {
        SaveTab();
        _tabs.Insert(tab.Pinned ? PinnedCount : NextSpot, tab);
        await ShowTab(tab, save: false);
    }

    // Pinned, a tab moves to the end of the pinned ones and forgets its history, so Back can't take it away.
    // Unpinned, it goes just after them.
    internal void TogglePin(PanelTab? tab = null)
    {
        tab ??= _tab;
        SaveTab();
        _tabs.Remove(tab);
        tab.Pinned = !tab.Pinned;
        if (tab.Pinned)
        {
            tab.Back.Clear();
            tab.Forward.Clear();
        }
        _tabs.Insert(PinnedCount, tab);
        UpdateNavigationButtons();
        UpdateTabs();
    }

    private async Task CloseOtherTabs(PanelTab keep)
    {
        SaveTab();
        var closing = _tabs.Where(t => t != keep && !t.Pinned)
            .Select(t => t.Location.Search).OfType<SearchRun>().Distinct().ToList();
        _tabs.RemoveAll(t => t != keep && !t.Pinned);
        foreach (var search in closing)
            if (!_tabs.Any(t => t.Location.Search == search)
                && Host?.Other(this).TabLocations.Any(l => l.Search == search) != true)
                search.Stop();
        if (keep != _tab) await ShowTab(keep, save: false);
        else UpdateTabs();
    }

    // Ctrl+Tab and Ctrl+Shift+Tab, round and round.
    internal Task NextTab(int step) =>
        _tabs.Count < 2 ? Task.CompletedTask : ShowTab(_tabs[((ShowingTab + step) % _tabs.Count + _tabs.Count) % _tabs.Count]);

    internal Task SwitchTab(int index) => index >= 0 && index < _tabs.Count && _tabs[index] != _tab ? ShowTab(_tabs[index]) : Task.CompletedTask;

    private PanelTab LastUsed(int index)
    {
        _used.RemoveAll(t => !_tabs.Contains(t));
        return _used.Count > 0 ? _used[^1] : _tabs[Math.Min(index, _tabs.Count - 1)];
    }

    private async Task ShowTab(PanelTab tab, bool save = true, string? select = null)
    {
        if (save) SaveTab();
        if (_tab != null && _tab != tab)
        {
            _used.Remove(_tab);
            _used.Add(_tab);
        }
        _used.Remove(tab);
        _tab = tab;
        _back = tab.Back;
        _forward = tab.Forward;
        _filter = null;
        SetSort(tab.Sort, tab.Descending);
        // A tab whose folder has gone since (a drive pulled out, say) shows the drive list instead,
        // unless the panel has already gone somewhere else meanwhile.
        var mine = _navigations + 1;
        if (!await Navigate(tab.Location, select, record: false) && _navigations == mine) await Navigate(Location.Computer, record: false);
        UpdateNavigationButtons();
        UpdateTabs();
    }

    // Swapping panels swaps their tabs, history and all.
    internal (List<PanelTab> Tabs, PanelTab Showing) TakeTabs()
    {
        SaveTab();
        return (_tabs, _tab);
    }

    internal async Task GiveTabs((List<PanelTab> Tabs, PanelTab Showing) set)
    {
        _tabs = set.Tabs;
        await ShowTab(set.Showing, save: false);
    }

    // Last time's tabs. The showing one opens the usual start-up way; the rest only when they're picked.
    internal Location? RestoreTabs(IReadOnlyList<PanelState> saved, int showing, IReadOnlyDictionary<Guid, SavedSearch> searches)
    {
        var home = Location.Folder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _tabs = saved.Select(s => new PanelTab
        {
            Location = s.Results is { } id && s.LastSearch is { } query && searches.TryGetValue(id, out var result)
                ? Location.Searching(result.Restore(query, id))
                : s.Path is { } path && Location.Parse(path) is { } at ? at : home,
            LastSearch = s.LastSearch,
            Sort = s.Sort,
            Descending = s.Descending,
            Pinned = s.Pinned
        }).ToList();
        // Pinned first, however the file came.
        _tabs = [.. _tabs.Where(t => t.Pinned), .. _tabs.Where(t => !t.Pinned)];
        _tab = _tabs[Math.Clamp(showing, 0, _tabs.Count - 1)];
        _back = _tab.Back;
        _forward = _tab.Forward;
        return _tab.Location.Search != null ? _tab.Location : null;
    }

    // For the settings file. The drive list and devices can't be found again by path, so they're left blank.
    internal PanelState SaveState(bool rememberSearches = true)
    {
        SaveTab();
        // A nested archive's copy is gone after a restart, so the tab comes back where it was opened.
        static string? PathOf(Location at) => at.Kind is LocationKind.Computer or LocationKind.Device ? null
            : at is { Kind: LocationKind.Archive, Parent: { } outer } ? PathOf(outer) : at.Path;
        var tabs = _tabs.Count > 1 || PinnedCount > 0 || (rememberSearches && (LastSearch != null || Location.Search != null))
            ? _tabs.Select(t => new PanelState(PathOf(t.Location), t.Sort, t.Descending, Pinned: t.Pinned,
                LastSearch: rememberSearches ? t.Location.Search?.Query ?? t.LastSearch : null,
                Results: rememberSearches ? t.Location.Search?.Id : null)).ToArray() : null;
        return new PanelState(PathOf(Location), Sort, Descending, tabs, tabs == null ? 0 : ShowingTab);
    }

    // The last part of where a tab is: the folder's name, or "C:" for the top of a drive.
    internal static string TabTitle(Location location)
    {
        if (location.Kind == LocationKind.Search) return "Search: " + location.Name;
        var display = location.Display.TrimEnd('\\');
        var cut = display.LastIndexOf('\\');
        return cut >= 0 ? display[(cut + 1)..] : display.Length > 0 ? display : location.Display;
    }

    // Where a folder row leads, to open it somewhere else. Null for files.
    internal Location? Into(FileEntry entry) =>
        !entry.IsFolder ? null
        : Location.Kind == LocationKind.Archive ? Location.Inside(entry.Key!)
        : Location.Kind == LocationKind.Device || entry.IsDrive && Devices.IsDevicePath(entry.Path) ? Location.OnDevice(entry.Path, entry.Name, Location)
        : Location.Place(entry.Path) ?? Location.Folder(entry.Path);

    internal void UpdateTabs()
    {
        foreach (var spot in new[] { TabsTop, TabsBottom })
        {
            spot.Child = null;
            spot.IsVisible = false;
        }
        var placement = Host?.Settings.Display?.Tabs ?? TabPlacement.Top;
        // Between the panels, both panels' tabs share one bar in the window.
        if (placement == TabPlacement.Center)
        {
            Host?.UpdateSharedTabs();
            return;
        }
        if (TabStrip(upright: false) is not { } strip) return;
        var spotFor = placement == TabPlacement.Bottom ? TabsBottom : TabsTop;
        spotFor.Child = Scroller(strip, _tabs.IndexOf(_tab));
        spotFor.IsVisible = true;
    }

    // Tabs that don't fit scroll with ‹ › buttons at the ends (and the wheel), not a scrollbar over them.
    private static Grid Scroller(StackPanel strip, int current)
    {
        var viewer = new ScrollViewer
        {
            Content = strip,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        Button Arrow(string text, string tip, int direction)
        {
            var button = new Button
            {
                Content = text, Classes = { "quiet" }, Padding = new Thickness(6, 0), MinHeight = 0, FontSize = 14, Focusable = false,
                VerticalAlignment = VerticalAlignment.Stretch, IsVisible = false
            };
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetName(button, tip);
            button.Click += (_, _) => viewer.Offset = viewer.Offset.WithX(viewer.Offset.X + direction * Math.Max(80, viewer.Viewport.Width * 0.7));
            return button;
        }
        var left = Arrow("‹", "Scroll tabs left", -1);
        var right = Arrow("›", "Scroll tabs right", 1);
        void Update()
        {
            var spare = viewer.Extent.Width - viewer.Viewport.Width;
            left.IsVisible = right.IsVisible = spare > 1;
            left.IsEnabled = viewer.Offset.X > 1;
            right.IsEnabled = viewer.Offset.X < spare - 1;
        }
        viewer.ScrollChanged += (_, _) => Update();
        viewer.SizeChanged += (_, _) => Update();
        viewer.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            viewer.Offset = viewer.Offset.WithX(viewer.Offset.X - (e.Delta.Y + e.Delta.X) * 60);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Keep the tab you're on in sight, once the strip has been laid out.
        if (current >= 0 && current < strip.Children.Count)
        {
            var tab = strip.Children[current];
            void Reveal(object? sender, EventArgs e)
            {
                if (viewer.Viewport.Width <= 0) return;
                viewer.LayoutUpdated -= Reveal;
                var x = viewer.Offset.X;
                if (tab.Bounds.Right > x + viewer.Viewport.Width) x = tab.Bounds.Right - viewer.Viewport.Width;
                if (tab.Bounds.Left < x) x = tab.Bounds.Left;
                viewer.Offset = viewer.Offset.WithX(x);
            }
            viewer.LayoutUpdated += Reveal;
        }
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(left);
        Grid.SetColumn(viewer, 1);
        grid.Children.Add(viewer);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    // This panel's tabs and a + to add one; null while there's only one tab.
    internal StackPanel? TabStrip(bool upright)
    {
        // A lone pinned tab still shows, pin and all.
        if (_tabs.Count < 2 && PinnedCount == 0) return null;
        var strip = new StackPanel { Orientation = upright ? Orientation.Vertical : Orientation.Horizontal, Spacing = 2 };
        foreach (var tab in _tabs) strip.Children.Add(TabFace(tab, upright, strip));
        var add = new Button
        {
            Content = "+", Classes = { "quiet" }, Padding = new Thickness(9, 1), MinHeight = 0, FontSize = 14, Focusable = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(add, "New tab (Ctrl+T)");
        AutomationProperties.SetName(add, "New tab");
        add.Click += async (_, _) => { Host?.SetActive(this); await Run(() => NewTab()); FocusList(); };
        strip.Children.Add(add);
        return strip;
    }

    private Task Run(Func<Task> action) => Host?.Run(action) ?? action();

    private Control TabFace(PanelTab tab, bool upright, StackPanel strip)
    {
        var showing = tab == _tab;
        var title = new TextBlock
        {
            Text = TabTitle(showing ? Location : tab.Location), FontSize = 12, MaxWidth = 180,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };
        var close = new Button
        {
            Content = "✕", Classes = { "quiet" }, FontSize = 9, Padding = new Thickness(4, 0), MinHeight = 0, Height = 18,
            Focusable = false, VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(close, "Close tab (Ctrl+W)");
        AutomationProperties.SetName(close, "Close tab");
        close.Click += async (_, e) => { e.Handled = true; await Run(() => CloseTab(tab)); };
        // A pinned tab shows a pin where its close button would be.
        Control end = close;
        if (tab.Pinned)
        {
            var pin = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 5,1 L 11,1 L 10,6 L 13,9 L 3,9 L 6,6 Z M 8,9 L 8,15"), Width = 9, Height = 12, Stretch = Stretch.Uniform,
                StrokeThickness = 1.3, Margin = new Thickness(2, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center
            };
            pin.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new Dynamic("AppTextBrush"));
            ToolTip.SetTip(pin, "Pinned: other folders open in a new " + (Host?.Settings.Display?.PinnedOpenWindows == true ? "window" : "tab"));
            end = pin;
        }
        var face = new Border
        {
            Padding = new Thickness(10, 3, 3, 3),
            Background = Brushes.Transparent,
            // The accent edge faces the tab's own panel. Standing up, a tab's bottom edge is on its left and its top
            // edge on its right, so the right panel's tabs mark their top.
            BorderThickness = upright && Grid.GetColumn(this) == 2 ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2),
            Opacity = showing ? 1 : 0.7,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { title, end } }
        };
        face.Bind(Border.CornerRadiusProperty, new Dynamic("ControlCornerRadius"));
        if (showing)
        {
            face.Bind(Border.BackgroundProperty, new Dynamic("AppSelectionBrush"));
            face.Bind(Border.BorderBrushProperty, new Dynamic("AppAccentBrush"));
        }
        ToolTip.SetTip(face, (showing ? Location : tab.Location).Display);
        AutomationProperties.SetName(face, "Tab " + title.Text);
        Control shown = upright ? new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = face } : face;
        // Click picks it, middle-click closes it, and dragging it along the strip moves it.
        Point? pressed = null;
        var dragging = false;
        face.PointerPressed += async (_, e) =>
        {
            var button = e.GetCurrentPoint(face).Properties;
            if (button.IsMiddleButtonPressed) { e.Handled = true; if (!tab.Pinned) await Run(() => CloseTab(tab)); }
            else if (button.IsLeftButtonPressed)
            {
                e.Handled = true;
                pressed = e.GetPosition(strip);
                dragging = false;
                e.Pointer.Capture(face);
            }
        };
        // While dragging, the tab follows the mouse and where its leading edge is decides where it goes.
        var edge = 0.0;
        face.PointerMoved += (_, e) =>
        {
            if (pressed is not { } from) return;
            var at = e.GetPosition(strip);
            if (!dragging && Math.Abs(upright ? at.Y - from.Y : at.X - from.X) < 6) return;
            if (!dragging)
            {
                // Picked up: drawn above the others, and solid so they don't show through it.
                shown.ZIndex = 1;
                if (!showing) { face.Bind(Border.BackgroundProperty, new Dynamic("AppSelectionBrush")); face.Opacity = 1; }
            }
            dragging = true;
            edge = SlideTabs(tab, strip, upright ? at.Y - from.Y : at.X - from.X, upright);
        };
        face.PointerReleased += async (_, e) =>
        {
            if (pressed == null) return;
            pressed = null;
            e.Pointer.Capture(null);
            if (dragging) MoveTab(tab, strip, edge, upright);
            else
            {
                // In the shared bar a tab is outside its panel, so picking it says which panel is in use.
                Host?.SetActive(this);
                if (tab != _tab) await Run(() => ShowTab(tab));
                FocusList();
            }
        };
        face.PointerCaptureLost += (_, _) =>
        {
            // A drag that's cut off puts everything back where it was.
            if (pressed == null || !dragging) { pressed = null; return; }
            pressed = null;
            UpdateTabs();
        };
        // Files dropped on a tab go into its folder, the same as dropping them on its list.
        var place = showing ? Location : tab.Location;
        var folder = place.Kind == LocationKind.Folder ? place.Path : null;
        DragDrop.SetAllowDrop(face, true);
        face.AddHandler(DragDrop.DragEnterEvent, (_, _) => face.Opacity = 1);
        face.AddHandler(DragDrop.DragLeaveEvent, (_, _) => face.Opacity = showing ? 1 : 0.7);
        face.AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DropEffect(e, place, folder));
        face.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            face.Opacity = showing ? 1 : 0.7;
            await Run(() => DropOnto(e, place, folder, face));
        });
        MenuItem Item(string header, Func<Task> action, string? gesture = null, bool visible = true)
        {
            var item = new MenuItem { Header = header, InputGesture = CustomCommands.ParseKeys(gesture), IsVisible = visible };
            item.Click += async (_, _) => { await Run(action); FocusList(); };
            return item;
        }
        face.ContextMenu = new ContextMenu
        {
            Items =
            {
                Item("New tab", () => NewTab(showing ? null : tab.Location), "Ctrl+T"),
                Item("Open in new window", () => { Host?.OpenWindow(folder); return Task.CompletedTask; }, visible: folder != null),
                Item("Copy path", () => Host!.CopyPaths(place), visible: place.Kind is not (LocationKind.Computer or LocationKind.Device)),
                Item("Copy name", () => Host!.CopyNames(place), visible: place.Kind is LocationKind.Folder or LocationKind.Archive),
                Item("Calculate folder sizes", async () =>
                {
                    if (!_tabs.Contains(tab)) return;
                    var target = tab == _tab ? Location : tab.Location;
                    if (target.Kind != LocationKind.Folder) return;
                    Host?.SetActive(this);
                    if (tab != _tab) await ShowTab(tab);
                    if (tab == _tab && Location == target) await CalculateSizes(all: true);
                }, visible: folder != null),
                Item(tab.Pinned ? "Unpin tab" : "Pin tab", () => { TogglePin(tab); return Task.CompletedTask; }),
                Item("Move to the other panel", () => MoveTabToOther(tab), visible: Host?.SinglePane != true),
                Item("Close tab", () => CloseTab(tab), "Ctrl+W", visible: !tab.Pinned),
                Item("Close the other tabs", () => CloseOtherTabs(tab))
            }
        };
        var fixedItems = face.ContextMenu.Items.Count;
        // Your commands, run on the tab's folder. Built when it opens, so new or changed commands show.
        face.ContextMenu.Opened += (_, _) =>
        {
            var items = face.ContextMenu.Items;
            while (items.Count > fixedItems) items.RemoveAt(fixedItems);
            if (Host is not { } host) return;
            // A drive's tab gets the drive's Eject and Properties; a folder's tab, the folder's Properties.
            var at = showing ? Location : tab.Location;
            if (at.Kind == LocationKind.Folder && MainWindow.IsDriveRoot(at.Path))
            {
                if (host.DriveItems(at) is { Count: > 0 } drive)
                {
                    items.Add(new Separator());
                    foreach (var item in drive) items.Add(item);
                }
            }
            else if (at.Kind == LocationKind.Folder)
            {
                items.Add(new Separator());
                var properties = new MenuItem { Header = "Properties" };
                properties.Click += async (_, _) => await host.Run(() => host.ShowPropertiesDialog([at.Path]));
                items.Add(properties);
            }
            if (host.Settings.Commands?.ToList() is not { Count: > 0 } commands) return;
            items.Add(new Separator());
            foreach (var command in commands)
            {
                var item = new MenuItem { Header = command.Name };
                if (CommandIcons.View(command) is { } icon) item.Icon = icon;
                ToolTip.SetTip(item, "Runs on this tab's folder. Hold Shift to run it as administrator.");
                item.Click += (_, _) => host.RunCommand(command, this, place: showing ? Location : tab.Location, elevate: MainWindow.ShiftHeld());
                items.Add(item);
            }
        };
        return shown;
    }

    // Where a dragged tab would go if let go here: before the first tab whose middle is past that point.
    // Pinned tabs move among themselves; the rest stay after them.
    private int DropIndex(PanelTab tab, StackPanel strip, double at, bool upright)
    {
        var index = 0;
        for (var i = 0; i < _tabs.Count; i++)
        {
            if (_tabs[i] == tab) continue;
            var bounds = strip.Children[i].Bounds;
            var middle = upright ? bounds.Y + bounds.Height / 2 : bounds.X + bounds.Width / 2;
            if (at > middle) index++;
        }
        var pinned = _tabs.Count(t => t != tab && t.Pinned);
        return tab.Pinned ? Math.Min(index, pinned) : Math.Max(index, pinned);
    }

    // Moves the dragged tab by how far the mouse has gone, kept among the tabs of its kind (pinned or not), and
    // slides the tabs it has passed over to make its gap. A tab is passed once the dragged one's leading edge is past
    // its middle, so a wide tab can still get past a narrow one at the ends. Returns where that edge is.
    private double SlideTabs(PanelTab tab, StackPanel strip, double moved, bool upright)
    {
        var from = _tabs.IndexOf(tab);
        double Start(Rect b) => upright ? b.Y : b.X;
        double End(Rect b) => upright ? b.Bottom : b.Right;
        var own = strip.Children[from].Bounds;
        var pinned = PinnedCount;
        int first = tab.Pinned ? 0 : pinned, last = tab.Pinned ? pinned - 1 : _tabs.Count - 1;
        moved = Math.Clamp(moved, Start(strip.Children[first].Bounds) - Start(own), End(strip.Children[last].Bounds) - End(own));
        var edge = (moved >= 0 ? End(own) : Start(own)) + moved;
        var to = DropIndex(tab, strip, edge, upright);
        var gap = (upright ? own.Height : own.Width) + strip.Spacing;
        for (var i = 0; i < _tabs.Count; i++)
        {
            var shift = i == from ? moved
                : i < from && i >= to ? gap // passed going back: moves up one
                : i > from && i <= to ? -gap // passed going on: moves back one
                : 0;
            strip.Children[i].RenderTransform = shift == 0 ? null : upright ? new TranslateTransform(0, shift) : new TranslateTransform(shift, 0);
        }
        return edge;
    }

    // Puts a dragged tab where it was let go.
    private void MoveTab(PanelTab tab, StackPanel strip, double at, bool upright)
    {
        var others = _tabs.Where(t => t != tab).ToList();
        var index = DropIndex(tab, strip, at, upright);
        others.Insert(index, tab);
        _tabs.Clear();
        _tabs.AddRange(others);
        UpdateTabs();
    }
}
