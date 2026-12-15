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
    // What Ctrl+F last looked for from here, until the app closes.
    public SearchQuery? LastSearch;
}

public partial class FilePanel
{
    private List<PanelTab> _tabs;
    private PanelTab _tab;

    internal int TabCount => _tabs.Count;
    internal int ShowingTab => _tabs.IndexOf(_tab);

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
        _tabs.Insert(_tabs.IndexOf(_tab) + 1, tab);
        await ShowTab(tab, save: false, select);
    }

    // Tabs after this one, in order, without leaving this one.
    internal void AddTabs(IEnumerable<Location> places)
    {
        SaveTab();
        var at = _tabs.IndexOf(_tab) + 1;
        foreach (var place in places) _tabs.Insert(at++, new PanelTab { Location = place, Sort = Sort, Descending = Descending });
        UpdateTabs();
    }

    // The last tab can't close: a panel always shows somewhere.
    internal async Task CloseTab(PanelTab? tab = null)
    {
        tab ??= _tab;
        if (_tabs.Count < 2) return;
        var index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        // A search still running in a closed tab has nobody to show its results to.
        if (tab != _tab) tab.Location.Search?.Stop();
        else Location.Search?.Stop();
        if (tab == _tab) await ShowTab(_tabs[Math.Min(index, _tabs.Count - 1)], save: false);
        else UpdateTabs();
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
        if (tab == _tab) await ShowTab(_tabs[Math.Min(index, _tabs.Count - 1)], save: false);
        else UpdateTabs();
        await other.TakeTab(tab);
    }

    private async Task TakeTab(PanelTab tab)
    {
        SaveTab();
        _tabs.Insert(_tabs.IndexOf(_tab) + 1, tab);
        await ShowTab(tab, save: false);
    }

    private async Task CloseOtherTabs(PanelTab keep)
    {
        SaveTab();
        _tabs.RemoveAll(t => t != keep);
        if (keep != _tab) await ShowTab(keep, save: false);
        else UpdateTabs();
    }

    // Ctrl+Tab and Ctrl+Shift+Tab, round and round.
    internal Task NextTab(int step) =>
        _tabs.Count < 2 ? Task.CompletedTask : ShowTab(_tabs[((ShowingTab + step) % _tabs.Count + _tabs.Count) % _tabs.Count]);

    internal Task SwitchTab(int index) => index >= 0 && index < _tabs.Count && _tabs[index] != _tab ? ShowTab(_tabs[index]) : Task.CompletedTask;

    private async Task ShowTab(PanelTab tab, bool save = true, string? select = null)
    {
        if (save) SaveTab();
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
    internal void RestoreTabs(IReadOnlyList<PanelState> saved, int showing)
    {
        var home = Location.Folder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _tabs = saved.Select(s => new PanelTab
        {
            Location = s.Path is { } path && Location.Parse(path) is { } at ? at : home,
            Sort = s.Sort,
            Descending = s.Descending
        }).ToList();
        _tab = _tabs[Math.Clamp(showing, 0, _tabs.Count - 1)];
        _back = _tab.Back;
        _forward = _tab.Forward;
    }

    // For the settings file. The drive list and devices can't be found again by path, so they're left blank.
    internal PanelState SaveState()
    {
        SaveTab();
        // A nested archive's copy is gone after a restart, so the tab comes back where it was opened.
        static string? PathOf(Location at) => at.Kind is LocationKind.Computer or LocationKind.Device ? null
            : at is { Kind: LocationKind.Archive, Parent: { } outer } ? PathOf(outer) : at.Path;
        var tabs = _tabs.Count > 1 ? _tabs.Select(t => new PanelState(PathOf(t.Location), t.Sort, t.Descending)).ToArray() : null;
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
        if (_tabs.Count < 2) return null;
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
        var face = new Border
        {
            Padding = new Thickness(10, 3, 3, 3),
            Background = Brushes.Transparent,
            // The accent edge faces the tab's own panel. Standing up, a tab's bottom edge is on its left and its top
            // edge on its right, so the right panel's tabs mark their top.
            BorderThickness = upright && Grid.GetColumn(this) == 2 ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2),
            Opacity = showing ? 1 : 0.7,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { title, close } }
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
            if (button.IsMiddleButtonPressed) { e.Handled = true; await Run(() => CloseTab(tab)); }
            else if (button.IsLeftButtonPressed)
            {
                e.Handled = true;
                pressed = e.GetPosition(strip);
                dragging = false;
                e.Pointer.Capture(face);
            }
        };
        face.PointerMoved += (_, e) =>
        {
            if (pressed is not { } from) return;
            var at = e.GetPosition(strip);
            if (!dragging && Math.Abs(upright ? at.Y - from.Y : at.X - from.X) < 6) return;
            dragging = true;
            shown.Opacity = 0.5;
        };
        face.PointerReleased += async (_, e) =>
        {
            if (pressed == null) return;
            pressed = null;
            e.Pointer.Capture(null);
            if (dragging) MoveTab(tab, strip, upright ? e.GetPosition(strip).Y : e.GetPosition(strip).X, upright);
            else
            {
                // In the shared bar a tab is outside its panel, so picking it says which panel is in use.
                Host?.SetActive(this);
                if (tab != _tab) await Run(() => ShowTab(tab));
                FocusList();
            }
        };
        face.PointerCaptureLost += (_, _) => { pressed = null; shown.Opacity = 1; };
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
            await DropOnto(e, place, folder, face);
        });
        MenuItem Item(string header, Func<Task> action, string? gesture = null, bool visible = true)
        {
            var item = new MenuItem { Header = header, InputGesture = gesture == null ? null : KeyGesture.Parse(gesture), IsVisible = visible };
            item.Click += async (_, _) => { await Run(action); FocusList(); };
            return item;
        }
        face.ContextMenu = new ContextMenu
        {
            Items =
            {
                Item("New tab", () => NewTab(showing ? null : tab.Location), "Ctrl+T"),
                Item("Move to the other panel", () => MoveTabToOther(tab), visible: Host?.SinglePane != true),
                Item("Close tab", () => CloseTab(tab), "Ctrl+W"),
                Item("Close the other tabs", () => CloseOtherTabs(tab))
            }
        };
        // Your commands, run on the tab's folder. Built when it opens, so new or changed commands show.
        face.ContextMenu.Opened += (_, _) =>
        {
            var items = face.ContextMenu.Items;
            while (items.Count > 4) items.RemoveAt(4);
            if (Host is not { } host || host.Settings.Commands?.ToList() is not { Count: > 0 } commands) return;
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

    // Puts a dragged tab where it was let go: before the first tab whose middle is past that point.
    private void MoveTab(PanelTab tab, StackPanel strip, double at, bool upright)
    {
        var others = _tabs.Where(t => t != tab).ToList();
        var index = 0;
        for (var i = 0; i < _tabs.Count; i++)
        {
            if (_tabs[i] == tab) continue;
            var bounds = strip.Children[i].Bounds;
            var middle = upright ? bounds.Y + bounds.Height / 2 : bounds.X + bounds.Width / 2;
            if (at > middle) index++;
        }
        others.Insert(index, tab);
        _tabs.Clear();
        _tabs.AddRange(others);
        UpdateTabs();
    }
}
