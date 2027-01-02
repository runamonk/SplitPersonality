using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using SplitPersonality.Core;
using Location = SplitPersonality.Core.Location;

namespace SplitPersonality;

internal sealed record LaunchBounds(int X, int Y, double Width, double Height, bool Maximized)
{
    private const string Prefix = "--bounds=";
    internal string Argument => Prefix + JsonSerializer.Serialize(this);

    internal static LaunchBounds? Read(string[] args)
    {
        var arg = args.FirstOrDefault(a => a.StartsWith(Prefix, StringComparison.Ordinal));
        if (arg == null) return null;
        try { return JsonSerializer.Deserialize<LaunchBounds>(arg[Prefix.Length..]); }
        catch (JsonException) { return null; }
    }
}

public partial class MainWindow : Window
{
    internal AppSettings Settings => _settings;
    private AppSettings _settings;
    private readonly string? _settingsPath;
    private readonly ThemeCatalog _themes;
    private FilePanel _active;
    private PixelPoint? _normalPosition;
    private Size _normalSize;
    private bool _closed, _inDialog, _closeConfirmed;
    private readonly (string? Left, string? Right) _startPaths;
    // One panel shown instead of two; the other keeps its tabs. Share is the left panel's part of two.
    private bool _single;
    private double _share = 0.5;
    private readonly bool _newWindow;
    // Drive letters as last seen, so a USB stick or card plugged in (or pulled out) shows up by itself.
    private string[] _drives = Environment.GetLogicalDrives();
    private readonly DispatcherTimer _driveCheck = new() { Interval = TimeSpan.FromSeconds(2) };

    public MainWindow() : this(null, null) { }

    // Tests pass their own folders and settings file.
    internal MainWindow(string? left, string? right, string? settingsPath = null, bool newWindow = false, LaunchBounds? bounds = null)
    {
        _settingsPath = settingsPath;
        _newWindow = newWindow;
        _settings = AppSettings.Read(settingsPath);
        Everything.Instance = _settings.Search?.EverythingInstance;
        if (_settings.Programs != null) Remember(s => s.MovePrograms());
        if (!_settings.DefaultFavoritesAdded) Remember(s => s.AddDefaultFavorites());
        if (settingsPath != null) CommandIcons.Folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "icons");
        // A settings file that failed to read has no commands; its icons stay until it reads again.
        if (_settings.Commands != null) CommandIcons.Clean(_settings.Commands);
        _themes = new ThemeCatalog(settingsPath);
        _startPaths = (left, right);
        string? themeError = null;
        try { _themes.Reload(_settings.ColorTheme); }
        catch (Exception error) { themeError = "Could not load themes; using defaults. " + error.Message; }
        InitializeComponent();
        InitializeUpdates();
        LeftPanel.Host = this;
        RightPanel.Host = this;
        LeftPanel.SetSort(_settings.Left?.Sort ?? SortColumn.Name, _settings.Left?.Descending ?? false);
        RightPanel.SetSort(_settings.Right?.Sort ?? SortColumn.Name, _settings.Right?.Descending ?? false);
        _active = _settings.RightActive && !newWindow ? RightPanel : LeftPanel;
        _active.IsActive = true;
        _single = _settings.SinglePane || newWindow;
        _share = Math.Clamp(_settings.LeftShare ?? 0.5, 0.15, 0.85);
        RestoreWindowBounds(bounds);
        if (newWindow && bounds == null) Position += new PixelPoint(40, 40);
        ApplyDisplaySettings();
        Opened += async (_, _) =>
        {
            AppThemes.ApplyTitleBar(this, _themes.Resolve(_settings));
            if (WindowState == WindowState.Normal)
            {
                _normalPosition = Position;
                _normalSize = ClientSize;
            }
            if (themeError != null) ShowNotice(themeError);
            await OpenStartFolders();
            _driveCheck.Start();
            _started = true;
            OpenSentFolders();
            // Tests bring their own settings file, and must leave Windows' folder handling alone.
            if (settingsPath == null) RepairExplorerIntegration();
            UpdateJumpListSoon();
        };
        _driveCheck.Tick += async (_, _) => await DrivesChanged();
        PositionChanged += (_, _) =>
        {
            if (IsVisible && WindowState == WindowState.Normal) _normalPosition = Position;
        };
        SizeChanged += (_, e) =>
        {
            if (IsVisible && WindowState == WindowState.Normal) _normalSize = e.NewSize;
        };
        Closing += (_, e) =>
        {
            // Copies still running would stop halfway, so closing asks first.
            if (!_closeConfirmed && _jobs.Count > 0)
            {
                e.Cancel = true;
                Dispatcher.UIThread.Post(async () =>
                {
                    if (!await Confirm("Stop and close?", $"{_jobs.Count} job(s) still running. Closing cancels them; files already done stay done.", "Stop and close")) return;
                    foreach (var job in _jobs.ToList()) job.Cancel();
                    _closeConfirmed = true;
                    Close();
                });
                return;
            }
            // A second copy's size would overwrite the first copy's.
            if (!Program.OwnsSession || _newWindow) return;
            SaveWindowBounds();
            SavePanels();
        };
        Closed += (_, _) => { _closed = true; _driveCheck.Stop(); _jumpListTimer?.Stop(); CleanOpenedCopies(); };
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        ApplyTheme();
    }

    private bool _started;
    private bool _openingSent;

    // Folders Windows sent through SplitPersonalityOpen.exe: each in a new tab of the panel in use,
    // unless a tab already shows it (this panel's first, then the other's): then that tab comes up.
    // Waits until the start folders are open, so one sent while starting isn't overwritten by them.
    internal void OpenSentFolders() => _ = Run(ProcessSentFolders);

    private async Task ProcessSentFolders()
    {
        if (!_started || _openingSent) return;
        _openingSent = true;
        try
        {
            while (Program.FoldersToOpen.TryDequeue(out var folder))
            {
                // Only a folder, the drives list or an archive file: anyone of this user's may send, even to a copy run as administrator.
                var place = folder == "Computer" ? Location.Computer
                    : Directory.Exists(folder) ? Location.Parse(folder)
                    : (_settings.Archives ?? new()).OpenAsFolders && ArchiveFormats.IsArchive(folder) && File.Exists(folder) ? Location.InArchive(Path.GetFullPath(folder))
                    : null;
                if (place is not { Kind: LocationKind.Folder or LocationKind.Computer or LocationKind.Archive }) { ShowNotice($"Can't open {folder}: it isn't a folder."); continue; }
                var open = new[] { _active, Other(_active) }
                    .Select(p => (Panel: p, Index: p.TabLocations.ToList().FindIndex(l => l.Kind == place.Kind && PathRules.AreEqual(l.Path, place.Path))))
                    .FirstOrDefault(t => t.Index >= 0);
                if (open.Panel != null)
                {
                    SetActive(open.Panel);
                    await Run(() => open.Panel.SwitchTab(open.Index));
                }
                else await Run(() => _active.NewTab(place));
                _active.FocusList();
            }
        }
        finally { _openingSent = false; }
        if (Program.TakeQuickOpen()) await QuickOpen();
    }

    // Rebuilt a moment after the recent folders change, not on every folder opened.
    private DispatcherTimer? _jumpListTimer;

    private void UpdateJumpListSoon()
    {
        // Tests use their own settings and leave the real taskbar alone.
        if (_settingsPath != null || !OperatingSystem.IsWindows()) return;
        if (_jumpListTimer == null)
        {
            _jumpListTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _jumpListTimer.Tick += (_, _) =>
            {
                _jumpListTimer.Stop();
                var app = Path.Combine(AppContext.BaseDirectory, "SplitPersonality.exe");
                if (!File.Exists(app)) return;
                // One taken off the taskbar menu is forgotten here too, or the next rebuild would put it back.
                var gone = JumpList.Update(app, (_settings.RecentFolders ?? []).Take(10).ToList());
                if (gone.Count > 0) Remember(s => s with { RecentFolders = s.RecentFolders?.Where(f => !gone.Contains(f, PathRules.Comparer)).ToArray() });
            };
        }
        _jumpListTimer.Stop();
        _jumpListTimer.Start();
    }

    // The picked folders (and drives) in new tabs after this one. One goes straight to its tab;
    // more open behind, and past the limit in Settings it asks first.
    internal async Task OpenInNewTabs(FilePanel panel)
    {
        if (panel.Location.Kind is not (LocationKind.Folder or LocationKind.Computer or LocationKind.Search)) return;
        var places = panel.SelectedEntries.Where(e => e.IsFolder && !Devices.IsDevicePath(e.Path)).Select(e => Location.Folder(e.Path)).ToList();
        if (places.Count == 0) return;
        if (places.Count == 1) { await panel.NewTab(places[0]); return; }
        var limit = (_settings.Display ?? new()).ConfirmTabsOver;
        if (limit > 0 && places.Count > limit
            && !await Confirm("Open them all?", $"That opens {places.Count} new tabs.", $"Open {places.Count} tabs")) return;
        panel.AddTabs(places);
    }

    // On, but pointing at the helper in a folder the app has since moved from: point it here.
    private void RepairExplorerIntegration()
    {
        if (!OperatingSystem.IsWindows()) return;
        var integration = ExplorerIntegration.ForThisUser();
        if (!integration.HelperExists) return;
        try
        {
            if (integration.NeedsRepair) integration.TurnOn();
            integration.StartShortcut();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        { Trace.TraceWarning("Could not repair Explorer integration: " + e.Message); }
    }

    private string SearchFile => Path.ChangeExtension(_settingsPath ?? AppSettings.FilePath, "searches.json");

    // Command line or tests first, then the start folders from settings, then where each panel was last time.
    private async Task OpenStartFolders()
    {
        var startup = _settings.Startup ?? new();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var restore = !_newWindow && startup.RememberFolders;
        Dictionary<Guid, SavedSearch> searches = restore ? await Task.Run(() => SavedSearch.Read(SearchFile)) : [];
        async Task Open(FilePanel panel, string? given, string? fixedFolder, PanelState? last)
        {
            if (restore && last is { Tabs.Length: > 0 } &&
                panel.RestoreTabs(last.Tabs, last.ActiveTab, searches) is { } results && string.IsNullOrWhiteSpace(given))
            {
                await panel.Navigate(results, record: false);
                return;
            }
            foreach (var candidate in new[] { given, startup.RememberFolders ? last?.Path : fixedFolder, home })
                if (!string.IsNullOrWhiteSpace(candidate) && Location.Parse(candidate) is { } location && await panel.Navigate(location, record: false))
                    return;
            await panel.Navigate(Location.Computer, record: false);
        }
        // A new window starts on its folder alone, not with the first window's tabs.
        // In single pane the hidden panel opens nothing: it waits on the drive list until F9.
        var hidden = _single ? Other(_active) : null;
        if (hidden == LeftPanel) await LeftPanel.Navigate(Location.Computer, record: false);
        else await Open(LeftPanel, _startPaths.Left, startup.LeftFolder, _settings.Left);
        if (hidden == RightPanel) await RightPanel.Navigate(Location.Computer, record: false);
        else await Open(RightPanel, _startPaths.Right, startup.RightFolder, _settings.Right);
        _active.FocusList();
    }

    internal void SetActive(FilePanel panel)
    {
        if (_active == panel) return;
        _active.IsActive = false;
        _active = panel;
        panel.IsActive = true;
        // In single pane the panel in use is the one shown.
        if (_single) ShowPanes();
    }

    internal FilePanel Active => _active;
    internal bool SinglePane => _single;

    internal void ToggleSinglePane()
    {
        if (!_single) _share = CurrentShare();
        _single = !_single;
        // The hidden panel lets go of everything; back again, it starts where the other is.
        var other = Other(_active);
        if (_single) _ = other.Park();
        else if (_active.Location.Kind != LocationKind.Search) _ = other.Navigate(_active.Location, record: false);
        ShowPanes();
        // Saved now, so Settings shows it; a second window keeps its own.
        if (Program.OwnsSession && !_newWindow) Remember(s => s with { SinglePane = _single });
        _active.FocusList();
        StatusText.Text = _single ? "Single pane (F9 shows both)" : "Both panels";
    }

    // The left panel's part of the width, as the splitter left it.
    private double CurrentShare() =>
        PanelsGrid.ColumnDefinitions[0].ActualWidth is var left and > 0 && PanelsGrid.ColumnDefinitions[2].ActualWidth is var right and > 0
            ? left / (left + right) : _share;

    private void ShowPanes()
    {
        LeftPanel.IsVisible = !_single || _active == LeftPanel;
        RightPanel.IsVisible = !_single || _active == RightPanel;
        PanelSplitter.IsVisible = !_single;
        PanelsGrid.ColumnDefinitions[0].Width = !LeftPanel.IsVisible ? new GridLength(0) : new GridLength(_single ? 1 : _share, GridUnitType.Star);
        PanelsGrid.ColumnDefinitions[2].Width = !RightPanel.IsVisible ? new GridLength(0) : new GridLength(_single ? 1 : 1 - _share, GridUnitType.Star);
        foreach (var panel in new[] { LeftPanel, RightPanel })
        {
            panel.UpdateTabs();
            panel.BuildToolbar();
        }
        UpdateSharedTabs();
    }

    // Another copy, in single pane, on this panel's folder.
    internal void NewWindow(FilePanel panel) =>
        OpenWindow(panel.Location.Kind == LocationKind.Search ? panel.Location.Search?.Query.Root : panel.Location.DiskFolder);

    // Where a pinned tab would have gone: a new tab beside the pinned ones, or a window for a folder on disk.
    internal async Task OpenFromPinned(FilePanel panel, Location target, string? select)
    {
        if ((_settings.Display ?? new()).PinnedOpenWindows && target.Kind == LocationKind.Folder) OpenWindow(target.Path);
        else await panel.NewTab(target, select);
    }

    // The picked folders, each in a window of its own; past the tabs limit it asks first.
    internal async Task OpenInNewWindows(FilePanel panel)
    {
        var folders = panel.SelectedEntries.Where(e => e.IsFolder && !Devices.IsDevicePath(e.Path)).Select(e => e.Path).ToList();
        if (folders.Count == 0) return;
        var limit = (_settings.Display ?? new()).ConfirmTabsOver;
        if (limit > 0 && folders.Count > limit
            && !await Confirm("Open them all?", $"That opens {folders.Count} new windows.", $"Open {folders.Count} windows")) return;
        foreach (var folder in folders) OpenWindow(folder);
    }

    private LaunchBounds? _cascadeSource, _lastCascade;

    internal LaunchBounds? NextWindowBounds()
    {
        if (_settings.NewWindows == WindowPlacement.LastSaved) return null;
        var maximized = WindowState == WindowState.Maximized;
        var size = maximized ? _normalSize : ClientSize;
        var position = maximized ? _normalPosition ?? Position : Position;
        var screen = Screens.ScreenFromWindow(this);
        if (maximized && screen != null && !screen.WorkingArea.Contains(position))
            position = screen.WorkingArea.Position;
        var source = new LaunchBounds(position.X, position.Y, size.Width, size.Height, maximized);
        if (maximized || _settings.NewWindows == WindowPlacement.MatchCurrent || screen == null) return source;

        // Several folders can be opened from the same window in one go.
        var previous = _cascadeSource == source ? _lastCascade! : source;
        _cascadeSource = source;
        var area = screen.WorkingArea;
        var frame = PixelSize.FromSize(FrameSize ?? size, screen.Scaling);
        var step = (int)Math.Round(40 * screen.Scaling);
        return _lastCascade = source with
        {
            X = previous.X + step + frame.Width > area.Right ? area.X : Math.Max(area.X, previous.X + step),
            Y = previous.Y + step + frame.Height > area.Bottom ? area.Y : Math.Max(area.Y, previous.Y + step)
        };
    }

    internal void OpenWindow(string? folder)
    {
        // Run from VS Code the process is dotnet.exe, so it's the app's own exe beside it.
        var app = Path.Combine(AppContext.BaseDirectory, "SplitPersonality.exe");
        if (!File.Exists(app)) app = Environment.ProcessPath ?? "";
        if (app.Length == 0) return;
        var start = new ProcessStartInfo(app) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        start.ArgumentList.Add(Program.NewWindow);
        start.ArgumentList.Add(Program.NoElevate);
        if (NextWindowBounds() is { } bounds) start.ArgumentList.Add(bounds.Argument);
        if (folder != null && Directory.Exists(folder)) start.ArgumentList.Add(folder);
        try { Process.Start(start)?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { ShowNotice("Couldn't open a new window: " + e.Message); }
    }

    // The bar between the panels, when tabs go there and either panel has more than one.
    internal void UpdateSharedTabs()
    {
        SharedTabs.Child = null;
        SharedTabs.IsVisible = false;
        if ((_settings.Display?.Tabs ?? TabPlacement.Top) != TabPlacement.Center) return;
        var strips = new[] { LeftPanel, RightPanel }.Where(p => p.IsVisible).Select(p => p.TabStrip(upright: true)).OfType<StackPanel>().ToList();
        if (strips.Count == 0) return;
        var bar = new StackPanel { Spacing = 8 };
        foreach (var strip in strips)
        {
            if (bar.Children.Count > 0)
            {
                var line = new Border { Height = 1, Margin = new Thickness(4, 0) };
                line.Bind(Border.BackgroundProperty, new DynamicResourceExtension("AppLineBrush"));
                bar.Children.Add(line);
            }
            bar.Children.Add(strip);
        }
        SharedTabs.Child = new ScrollViewer
        {
            Content = bar,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        SharedTabs.IsVisible = true;
    }
    internal FilePanel Other(FilePanel panel) => panel == LeftPanel ? RightPanel : LeftPanel;

    internal void FolderOpened(FilePanel panel)
    {
        if (panel.Location.Kind != LocationKind.Folder) return;
        var before = _settings.RecentFolders?.FirstOrDefault();
        Remember(s => s.RememberFolder(panel.Location.Path));
        if (!PathRules.AreEqual(before ?? "", panel.Location.Path)) UpdateJumpListSoon();
    }

    internal void ToggleFavorite(FilePanel panel)
    {
        // A device folder can't be found again by its path in a later session.
        if (panel.Location.Kind is LocationKind.Computer or LocationKind.Device) return;
        var path = panel.Location.Path;
        var adding = !_settings.IsFavorite(path);
        if (!Remember(s => s.ToggleFavorite(path))) return;
        LeftPanel.UpdateFavorite();
        RightPanel.UpdateFavorite();
        StatusText.Text = adding ? $"Added {Path.GetFileName(path)} to favorites" : $"Removed {Path.GetFileName(path)} from favorites";
    }

    // The toolbar's buttons or the menu's items, in their own window; saved straight away.
    internal async Task Customize(bool menu)
    {
        var display = _settings.Display ?? new();
        var keys = menu ? MenuItems.Parse(display.Menu, _settings.Commands) : ToolbarItems.Parse(display.Toolbar, _settings.Commands);
        var dialog = new CustomizeDialog(menu, keys, _settings.Commands ?? [], (_settings.Display ?? new()).MenuButtons);
        // It opens where it was left, at that size, kept on a screen that's still there.
        if (_settings.CustomizeWindow is { } was && double.IsFinite(was.Width) && double.IsFinite(was.Height)
            && (Screens.ScreenFromPoint(new PixelPoint(was.X, was.Y)) ?? Screens.Primary) is { } screen)
        {
            var area = screen.WorkingArea;
            dialog.Width = Math.Clamp(was.Width, dialog.MinWidth, Math.Max(dialog.MinWidth, area.Width / screen.Scaling));
            dialog.Height = Math.Clamp(was.Height, dialog.MinHeight, Math.Max(dialog.MinHeight, area.Height / screen.Scaling));
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Position = new PixelPoint(
                Math.Clamp(was.X, area.X, Math.Max(area.X, area.Right - (int)Math.Ceiling(dialog.Width * screen.Scaling))),
                Math.Clamp(was.Y, area.Y, Math.Max(area.Y, area.Bottom - (int)Math.Ceiling(dialog.Height * screen.Scaling))));
        }
        dialog.Closing += (_, _) =>
        {
            if (dialog.WindowState == WindowState.Normal)
                Remember(s => s with { CustomizeWindow = new DialogBounds(dialog.Position.X, dialog.Position.Y, dialog.ClientSize.Width, dialog.ClientSize.Height) });
        };
        if (await ShowOwnedDialogAsync<string[]?>(dialog) is not { } chosen) return;
        // Null for the standard layout, so a better standard in a later version reaches everyone who never changed it.
        var saved = chosen.SequenceEqual(menu ? MenuItems.DefaultKeys : ToolbarItems.DefaultKeys) ? null : chosen;
        if (!Remember(s => s with { Display = menu ? (s.Display ?? new()) with { Menu = saved } : (s.Display ?? new()) with { Toolbar = saved } })) return;
        if (!menu) foreach (var panel in new[] { LeftPanel, RightPanel }) panel.BuildToolbar();
        StatusText.Text = menu ? "Menu saved" : "Toolbar saved";
    }

    internal async Task EditFavorites()
    {
        var dialog = new FavoritesDialog(_settings.FavoriteList, _settings.FavoriteNames);
        var favorites = await ShowOwnedDialogAsync<string[]?>(dialog);
        if (favorites == null) return;
        if (!Remember(s => s with { Favorites = favorites, FavoriteNames = dialog.Names })) return;
        LeftPanel.UpdateFavorite();
        RightPanel.UpdateFavorite();
        StatusText.Text = "Favorites saved";
    }

    // Changes the saved settings without losing what another copy of the app saved meanwhile.
    private bool Remember(Func<AppSettings, AppSettings> change)
    {
        var saved = AppSettings.TryRead(_settingsPath);
        if (saved == null)
        {
            Trace.TraceWarning("Settings could not be read; leaving the file alone.");
            if (_started) ShowNotice("Can't read settings.json. Your changes weren't saved.");
            return false;
        }
        var updated = change(saved);
        try { updated.Save(_settingsPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not save settings: " + e.Message);
            if (_started) ShowNotice("Could not save settings: " + e.Message);
            return false;
        }
        _settings = updated;
        return true;
    }

    internal void SavePanels(bool saveResults = true)
    {
        // Only the first copy keeps the tabs and layout; sorting saves too, not just closing.
        if (!Program.OwnsSession || _newWindow) return;
        var share = _single ? _share : CurrentShare();
        var remember = _settings.Startup?.RememberFolders != false;
        if (saveResults)
        {
            var runs = LeftPanel.TabLocations.Concat(RightPanel.TabLocations).Select(at => at.Search).OfType<SearchRun>();
            try { SavedSearch.Save(SearchFile, remember ? runs : []); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.TraceWarning("Could not save search results: " + e.Message); }
        }
        Remember(s => s with
        {
            Left = LeftPanel.SaveState(remember),
            Right = RightPanel.SaveState(remember),
            RightActive = _active == RightPanel,
            LeftShare = share,
            SinglePane = _single
        });
    }

    // A panel listing the drives lists them again; one on a drive that has gone goes back to the list.
    private async Task DrivesChanged()
    {
        // Looking for devices can take longer than a tick.
        if (_checkingDrives) return;
        _checkingDrives = true;
        try
        {
            var devices = await DevicesChanged();
            var now = Environment.GetLogicalDrives();
            if (!devices && now.SequenceEqual(_drives, StringComparer.OrdinalIgnoreCase)) return;
            var gone = _drives.Except(now, StringComparer.OrdinalIgnoreCase).ToList();
            _drives = now;
            foreach (var panel in new[] { LeftPanel, RightPanel })
            {
                if (panel.Location.Kind == LocationKind.Computer) await panel.Refresh();
                else if (Path.GetPathRoot(panel.Location.DiskFolder ?? "") is { Length: > 0 } root && gone.Contains(root, StringComparer.OrdinalIgnoreCase))
                {
                    await panel.Navigate(Location.Computer);
                    StatusText.Text = $"{root.TrimEnd('\\')} was removed";
                }
            }
        }
        finally { _checkingDrives = false; }
    }

    // Turns a column on or off, for folders or for search results, in both panels.
    internal void ToggleColumn(bool results, string key)
    {
        Remember(s =>
        {
            var display = s.Display ?? new();
            var hidden = (results ? display.HiddenResultColumns ?? FilePanel.HiddenInResultsAtFirst : display.HiddenColumns ?? []).ToList();
            if (!hidden.Remove(key)) hidden.Add(key);
            return s with { Display = results ? display with { HiddenResultColumns = [.. hidden] } : display with { HiddenColumns = [.. hidden] } };
        });
        foreach (var panel in new[] { LeftPanel, RightPanel }) panel.ShowColumns(panel.Location.Search);
    }

    private void ApplyDisplaySettings()
    {
        DensityStyles.Apply(_settings.Display?.Density ?? Density.Comfortable);
        // Keeps the split as dragged; with one panel shown it's the one kept from before.
        if (!_single) _share = CurrentShare();
        ShowPanes();
        foreach (var panel in new[] { LeftPanel, RightPanel })
        {
            panel.ResetWatcher();
            panel.ShowColumns(panel.Location.Search);
            panel.BuildToolbar();
            panel.UpdateTabs();
        }
        UpdateSharedTabs();
    }

    private void Splitter_DoubleTapped(object? sender, TappedEventArgs e)
    {
        PanelsGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        PanelsGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
    }

    private void RestoreWindowBounds(LaunchBounds? bounds)
    {
        if ((bounds?.Width ?? _settings.WindowWidth) is double savedWidth && double.IsFinite(savedWidth) && savedWidth > 0)
            Width = Math.Max(MinWidth, savedWidth);
        if ((bounds?.Height ?? _settings.WindowHeight) is double savedHeight && double.IsFinite(savedHeight) && savedHeight > 0)
            Height = Math.Max(MinHeight, savedHeight);
        var x = bounds?.X ?? _settings.WindowX;
        var y = bounds?.Y ?? _settings.WindowY;
        var hasPosition = x.HasValue && y.HasValue;
        var position = hasPosition ? new PixelPoint(x!.Value, y!.Value) : Position;
        var screen = Screens.ScreenFromPoint(position) ?? Screens.Primary;
        if (screen != null)
        {
            var area = screen.WorkingArea;
            Width = Math.Clamp(Width, MinWidth, Math.Max(MinWidth, area.Width / screen.Scaling));
            Height = Math.Clamp(Height, MinHeight, Math.Max(MinHeight, area.Height / screen.Scaling));
            var width = (int)Math.Ceiling(Width * screen.Scaling);
            var height = (int)Math.Ceiling(Height * screen.Scaling);
            position = new PixelPoint(
                Math.Clamp(position.X, area.X, Math.Max(area.X, area.Right - width)),
                Math.Clamp(position.Y, area.Y, Math.Max(area.Y, area.Bottom - height)));
        }
        if (hasPosition)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = position;
        }
        _normalPosition = position;
        _normalSize = new Size(Width, Height);
        if (bounds?.Maximized ?? _settings.WindowMaximized) WindowState = WindowState.Maximized;
    }

    private void SaveWindowBounds()
    {
        var position = WindowState == WindowState.Normal ? Position : _normalPosition;
        if (position is not PixelPoint point) return;
        var size = WindowState == WindowState.Normal ? ClientSize : _normalSize;
        Remember(s => s with
        {
            WindowX = point.X, WindowY = point.Y,
            WindowWidth = size.Width, WindowHeight = size.Height,
            WindowMaximized = WindowState == WindowState.Maximized
        });
    }

    // How much room everything gets; takes effect straight away.
    private void Density_Click(object? sender, RoutedEventArgs e) => DensityMenu().ShowAt(DensityButton);

    internal MenuFlyout DensityMenu()
    {
        var current = _settings.Display?.Density ?? Density.Comfortable;
        var menu = new MenuFlyout { Placement = PlacementMode.Top };
        foreach (var density in Enum.GetValues<Density>())
        {
            var item = new MenuItem { Header = density.ToString(), Icon = new TextBlock { Text = density == current ? "●" : "" } };
            item.Click += (_, _) =>
            {
                if (!Remember(s => s with { Display = (s.Display ?? new()) with { Density = density } })) return;
                ApplyDisplaySettings();
                StatusText.Text = $"Density: {density}";
            };
            menu.Items.Add(item);
        }
        return menu;
    }

    private void Theme_Click(object? sender, RoutedEventArgs e)
    {
        var active = _themes.Resolve(_settings);
        var menu = new MenuFlyout { Placement = PlacementMode.Top };
        // Disabled so it can't be picked, but in the theme's text color rather than the dim disabled one.
        var heading = new TextBlock { Text = "APPEARANCE" };
        heading.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("AppTextBrush"));
        menu.Items.Add(new MenuItem { Header = heading, IsEnabled = false });
        foreach (var theme in _themes.Themes.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("24,*,24"), Width = 230 };
            row.Children.Add(new TextBlock { Text = theme.Name == active.Name ? "●" : "○", Foreground = new SolidColorBrush(Color.Parse(theme.Accent)) });
            var label = new TextBlock { Text = theme.Name };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            var swatch = new Border { Width = 16, Height = 16, BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(Color.Parse(theme.Swatch ?? theme.Accent)) };
            swatch.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("AppLineBrush"));
            swatch.Bind(Border.CornerRadiusProperty, new DynamicResourceExtension("ControlCornerRadius"));
            Grid.SetColumn(swatch, 2);
            row.Children.Add(swatch);
            var item = new MenuItem { Header = row, Tag = theme.Name };
            item.Click += async (_, _) => await Run(() =>
            {
                if (Remember(s => s with { ColorTheme = theme.Name, DarkTheme = theme.Dark })) ApplyTheme();
                return Task.CompletedTask;
            });
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var editThemes = new MenuItem { Header = "Edit themes…" };
        editThemes.Click += async (_, _) => await Run(async () =>
        {
            var dialog = new ThemeEditorDialog(_themes, _themes.Resolve(_settings).Name);
            if (await ShowOwnedDialogAsync<bool>(dialog))
            {
                ApplyTheme();
                StatusText.Text = "Themes saved";
            }
        });
        menu.Items.Add(editThemes);
        var reload = new MenuItem { Header = "Reload themes" };
        reload.Click += async (_, _) => await Run(() =>
        {
            _themes.Reload(_settings.ColorTheme);
            ApplyTheme();
            StatusText.Text = "Themes reloaded";
            return Task.CompletedTask;
        });
        menu.Items.Add(reload);
        AppearanceButton.Flyout = menu;
        menu.ShowAt(AppearanceButton);
    }

    private void ApplyTheme()
    {
        var theme = _themes.Resolve(_settings);
        var (lines, dark) = (AppThemes.LineIcons, AppThemes.Dark);
        AppThemes.Apply(theme);
        AppThemes.ApplyTitleBar(this, theme);
        // The rows hold their icons, so a switch between line and Windows icons redraws them.
        if (lines != AppThemes.LineIcons)
            foreach (var panel in new[] { LeftPanel, RightPanel })
                panel.Rebuild(panel.Current?.Name, panel.SelectedEntries.Select(e => e.Name).ToList(), scroll: false);
        // So do the toolbars' command buttons, whose tint depends on both.
        if (lines != AppThemes.LineIcons || dark != AppThemes.Dark)
            foreach (var panel in new[] { LeftPanel, RightPanel }) panel.BuildToolbar();
    }

    private void Dismiss_Click(object? sender, RoutedEventArgs e) => Notice.IsVisible = false;

    internal void ShowNotice(string text)
    {
        NoticeText.Text = text;
        Notice.IsVisible = true;
    }

    private async void Settings_Click(object? sender, RoutedEventArgs e) => await Run(OpenSettings);

    private Task OpenSettings() => OpenSettings(0);

    // CommandId opens the Commands tab on that command. Apply saves without closing.
    internal async Task OpenSettings(int tab, string? commandId = null)
    {
        var result = await ShowOwnedDialogAsync<AppSettings?>(new SettingsDialog(_settings, tab, commandId, ApplySettings,
            (owner, settings) => ExportSettings(owner, settings), owner => ImportSettings(owner)));
        if (result != null) ApplySettings(result);
    }

    internal void ApplySettings(AppSettings result)
    {
        // Only what the dialog shows; window placement and panels stay as they are now.
        if (!Remember(saved => saved with
        {
            AllowMultipleCopies = result.AllowMultipleCopies, RunAsAdministrator = result.RunAsAdministrator,
            NewWindows = result.NewWindows,
            Updates = (result.Updates ?? new()) with { LastCheckUtc = saved.Updates?.LastCheckUtc },
            Startup = result.Startup, Display = result.Display, Operations = result.Operations,
            Archives = result.Archives, QuickOpen = result.QuickOpen, Search = result.Search,
            Commands = result.Commands, SinglePane = result.SinglePane
        })) return;
        // A second window keeps its own; F9 still switches it.
        if (Program.OwnsSession && !_newWindow && _single != _settings.SinglePane) ToggleSinglePane();
        ShowChangedSettings();
        StatusText.Text = "Settings saved";
    }

    private void ShowChangedSettings()
    {
        Everything.Instance = _settings.Search?.EverythingInstance;
        if (!(_settings.Archives ?? new()).RememberPasswords) _passwords.Clear();
        ApplyDisplaySettings();
        LeftPanel.Rebuild(LeftPanel.Current?.Name);
        RightPanel.Rebuild(RightPanel.Current?.Name);
    }

    // Settings as the dialog has them (or as saved), to a file for another PC. Owner is the window to show dialogs over.
    internal async Task ExportSettings(Window? owner = null, AppSettings? settings = null)
    {
        owner ??= this;
        if (await AskExportParts(owner) is not { } parts) return;
        var file = await owner.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Export settings", SuggestedFileName = "Split Personality settings", DefaultExtension = "json",
            FileTypeChoices = [new("Settings file") { Patterns = ["*.json"] }]
        });
        if (file == null) return;
        var json = SettingsTransfer.Export(settings ?? _settings, parts, ThemeCatalog.Serialize(_themes.Themes));
        await using (var stream = await file.OpenWriteAsync())
        await using (var writer = new StreamWriter(stream))
            await writer.WriteAsync(json);
        StatusText.Text = $"Settings exported to {file.Name}";
    }

    // True when settings were imported and saved. A bad file throws InvalidDataException or IOException.
    internal async Task<bool> ImportSettings(Window? owner = null)
    {
        owner ??= this;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "Import settings", FileTypeFilter = [new("Settings file") { Patterns = ["*.json"] }]
        });
        if (files.Count == 0) return false;
        string json;
        await using (var stream = await files[0].OpenReadAsync())
        using (var reader = new StreamReader(stream))
            json = await reader.ReadToEndAsync();
        var current = AppSettings.TryRead(_settingsPath) ?? throw new IOException("Can't read the current settings.");
        var (settings, themes, parts, icons) = SettingsTransfer.Import(json, current);
        var extras = new[] { (parts.Commands, "your commands"), (themes != null, "color themes"), (parts.Favorites, "favorites"), (parts.StartupFolders, "start folders") }
            .Where(p => p.Item1).Select(p => p.Item2).ToList();
        var also = extras.Count == 0 ? "" : $" It also brings {string.Join(", ", extras[..^1])}{(extras.Count > 1 ? " and " : "")}{extras[^1]}.";
        if (!await Confirm("Import settings?", $"Replace your settings with the ones in {files[0].Name}?{also} This PC keeps its window, open folders and history.", "Import", owner))
            return false;
        if (themes != null) _themes.Replace(themes);
        CommandIcons.Unpack(icons);
        if (!Remember(_ => settings)) return false;
        ShowChangedSettings();
        ApplyTheme();
        StatusText.Text = "Settings imported";
        return true;
    }

    // Which extras go in an export; null when cancelled.
    private async Task<SettingsParts?> AskExportParts(Window owner)
    {
        var dialog = Dialog("Export settings");
        CheckBox Part(string text) => new() { Content = text, IsChecked = true };
        var commands = Part("Your commands");
        var themes = Part("Color themes, including ones you've changed");
        var favorites = Part("Favorite folders");
        var folders = Part("Fixed start folders");
        var accept = new Button { Content = "Export…", Classes = { "action", "primary" } };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "action", "quiet" } };
        accept.Click += (_, _) => dialog.Close(new SettingsParts(commands.IsChecked == true, themes.IsChecked == true,
            favorites.IsChecked == true, folders.IsChecked == true));
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel { [!MarginProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppDialogMargin"), Spacing = 12, Children =
        {
            new TextBlock { Text = "Export settings", FontSize = 23, FontWeight = FontWeight.SemiBold },
            new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.65,
                Text = "Everything in Settings goes in, plus the toolbar, menu and theme choice. Window placement, open folders and history stay on this PC. Also include:" },
            commands, themes, favorites, folders,
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 8, 0, 0), Children = { cancel, accept } }
        }};
        dialog.Opened += (_, _) => accept.Focus();
        return await ShowOwnedDialogAsync<SettingsParts?>(dialog, owner);
    }

    // Ctrl+P. The picked command runs on the panel that was active, once the palette has closed.
    private async Task ShowPalette()
    {
        var panel = _active;
        var picked = await ShowOwnedDialogAsync<PaletteItem?>(new CommandPaletteDialog(PaletteItems(panel)));
        if (picked == null) return;
        panel.FocusList();
        await picked.Run();
    }

    internal List<PaletteItem> PaletteItems(FilePanel panel)
    {
        var items = Commands.Select(c => new PaletteItem(c.Name.TrimEnd('…'), ShortcutOf(c) is { } keys ? CustomCommands.KeyText(keys) : "") { Run = () => c.Run(this, panel) }).ToList();
        foreach (var command in _settings.Commands ?? [])
            items.Add(new PaletteItem(command.Name, command.Shortcut is { } keys ? CustomCommands.KeyText(keys) : "Your command") { Run = () => { RunCommand(command, panel); return Task.CompletedTask; } });
        return items;
    }

    private async void QuickOpen_Click(object? sender, RoutedEventArgs e) => await Run(QuickOpen);

    // Ctrl+F: the results open in a new tab beside this one, once something's found. From a results tab it starts
    // from that search; from any other tab, from what was last looked for there, in the folder it's on now.
    internal async Task Search(FilePanel panel)
    {
        var results = panel.Location.Search?.Query;
        var root = results?.Root ?? panel.Location.DiskFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dialog = new SearchDialog(_settings, root, results ?? panel.LastSearch);
        var run = await ShowOwnedDialogAsync<SearchRun?>(dialog);
        if (results == null && dialog.Criteria is { } criteria) panel.LastSearch = criteria;
        if (run == null) return;
        Remember(s => s.RememberSearch(run.Query.Name, run.Query.Text, run.Query.Root));
        SetActive(panel);
        await panel.NewTab(Location.Searching(run));
        panel.FocusList();
    }

    private async Task QuickOpen()
    {
        var choice = await ShowOwnedDialogAsync<QuickOpenDialog.Choice?>(new QuickOpenDialog(_settings, _active.Location));
        if (choice == null) return;
        var panel = choice.OtherPanel ? Other(_active) : _active;
        SetActive(panel);
        if (choice.IsFile)
        {
            var folder = Path.GetDirectoryName(choice.Path)!;
            if (await panel.Navigate(Location.Folder(folder), Path.GetFileName(choice.Path))) panel.FocusList();
        }
        else if (Location.Parse(choice.Path) is { } location)
        {
            if (await panel.Navigate(location)) panel.FocusList();
        }
        else ShowNotice($"{choice.Path} isn't there any more.");
    }

    private CustomCommand? CommandFor(KeyEventArgs e, bool typing) =>
        (_settings.Commands ?? []).FirstOrDefault(c => CustomCommands.Gesture(c) is { } gesture && gesture.Matches(e)
            && (!typing || gesture.Key is >= Key.F1 and <= Key.F24));

    // A built-in's shortcut, unless one of the user's commands has taken it.
    internal string? ShortcutOf(AppCommand command) =>
        command.Shortcut is { } shortcut && (_settings.Commands ?? []).Any(c => c.Shortcut is { } mine && ShortcutsMatch(mine, shortcut)) ? null : command.Shortcut;

    internal static bool ShortcutsMatch(string left, string right)
    {
        return CustomCommands.ParseKeys(left) is { } a && CustomCommands.ParseKeys(right) is { } b ? a.Equals(b)
            : string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private async void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (_inDialog) return;
        var typing = FocusManager?.GetFocusedElement() is TextBox;
        var ctrl = e.KeyModifiers == KeyModifiers.Control;
        var ctrlShift = e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift);
        var none = e.KeyModifiers == KeyModifiers.None;
        var alt = e.KeyModifiers == KeyModifiers.Alt;
        var shift = e.KeyModifiers == KeyModifiers.Shift;
        // The user's own come first, so one can take a built-in's key. In a text box only function keys
        // count, so Ctrl+C and the like still copy text.
        if (CommandFor(e, typing) is { } command)
        {
            e.Handled = true;
            RunCommand(command, _active);
            return;
        }
        Func<Task>? action = (e.Key, typing) switch
        {
            (Key.O, _) when ctrlShift => QuickOpen,
            // With one panel there's no other to go to, so Tab and Shift+Tab step through its tabs instead.
            (Key.Tab, false) when _single && (none || shift) => () => _active.NextTab(shift ? -1 : 1),
            (Key.Tab, false) when none || shift => () => { var other = Other(_active); SetActive(other); other.FocusList(); return Task.CompletedTask; },
            (Key.F3, _) when none => OpenWithWindows,
            (Key.F4, _) when none => EditCurrent,
            (Key.F4, _) when shift => NewFile,
            (Key.F5, _) when none => () => CopyOrMove(move: false),
            (Key.F6, _) when none => () => CopyOrMove(move: true),
            (Key.F5, _) when shift => () => CopyOrMoveAs(move: false),
            (Key.F6, _) when shift => () => CopyOrMoveAs(move: true),
            (Key.F2, false) when none => Rename,
            (Key.F9, _) when none => () => { ToggleSinglePane(); return Task.CompletedTask; },
            (Key.N, _) when ctrl => () => { NewWindow(_active); return Task.CompletedTask; },
            (Key.F7, _) when none => NewFolder,
            (Key.N, _) when ctrlShift => NewFolder,
            (Key.F8, _) when none => () => Delete(permanently: false),
            (Key.Delete, false) when none => () => Delete(permanently: false),
            (Key.Delete, false) when shift => () => Delete(permanently: true),
            (Key.F5, _) when alt => CreateArchive,
            (Key.F9, _) when alt => () => ExtractSelected(toOther: true),
            (Key.F, _) when ctrl => () => Search(_active),
            (Key.L, _) when ctrl => () => { _active.FocusPath(); return Task.CompletedTask; },
            (Key.D, _) when alt => () => { _active.FocusPath(); return Task.CompletedTask; },
            (Key.D, _) when ctrl => () => { ToggleFavorite(_active); return Task.CompletedTask; },
            (Key.R, _) when ctrl => () => { _active.ForgetSizes(_active.Location.Path); return _active.Refresh(); },
            (Key.A, false) when ctrl => () => { _active.SelectAll(); return Task.CompletedTask; },
            (Key.C, false) when ctrl => () => ClipboardCopy(cut: false),
            (Key.X, false) when ctrl => () => ClipboardCopy(cut: true),
            (Key.V, false) when ctrl => ClipboardPaste,
            (Key.Z, false) when ctrl => Undo,
            (Key.C, false) when ctrlShift => () => CopyPaths(),
            (Key.U, _) when ctrl => SwapPanels,
            (Key.OemPlus, _) when ctrl => () => MirrorPanel(),
            (Key.Up, _) when alt => () => _active.GoUp(),
            (Key.Left, _) when alt => () => _active.GoBack(),
            (Key.Right, _) when alt => () => _active.GoForward(),
            (Key.Enter, false) when alt => ShowProperties,
            (Key.Enter, false) when ctrl => () => OpenInNewTabs(_active),
            (Key.OemComma, _) when ctrl => OpenSettings,
            (Key.S, _) when ctrlShift => () => _active.CalculateSizes(),
            (Key.P, _) when ctrl => ShowPalette,
            (Key.P, _) when ctrlShift => () => { _active.TogglePin(); return Task.CompletedTask; },
            (Key.T, _) when ctrl => async () => { await _active.NewTab(); _active.FocusList(); },
            (Key.W, _) when ctrl => () => _active.CloseTab(),
            // What browsers take too.
            (Key.F4, _) when ctrl => () => _active.CloseTab(),
            (Key.Tab, _) when ctrl => () => _active.NextTab(1),
            (Key.Tab, _) when ctrlShift => () => _active.NextTab(-1),
            _ => null
        };
        if (action == null) return;
        e.Handled = true;
        await Run(action);
    }

    internal async Task SwapPanels()
    {
        if (_single) return;
        var left = LeftPanel.TakeTabs();
        var right = RightPanel.TakeTabs();
        await LeftPanel.GiveTabs(right);
        await RightPanel.GiveTabs(left);
        SetActive(Other(_active));
        _active.FocusList();
    }

    // Ctrl+= shows the active panel's folder in the other one too.
    internal async Task MirrorPanel()
    {
        if (_single) return;
        await Other(_active).Navigate(_active.Location);
    }

    internal async Task Run(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) { ShowNotice(e.Message); }
    }

    // Owner is the main window unless the dialog opens over another dialog.
    internal async Task<T> ShowOwnedDialogAsync<T>(Window dialog, Window? owner = null)
    {
        var wasInDialog = _inDialog;
        _inDialog = true;
        try { return await dialog.ShowDialog<T>(owner ?? this); }
        finally { _inDialog = wasInDialog; }
    }

    // A one-line question. Check returns an error to show, or null when the text is fine.
    internal async Task<string?> Prompt(string title, string description, string initial, string action, Func<string, string?>? check = null,
        bool password = false, int selectLength = -1, int selectStart = 0, Window? owner = null)
    {
        var input = new TextBox { Text = initial };
        if (password) input.PasswordChar = '●';
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        error.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("AppErrorBrush"));
        var dialog = Dialog(title);
        var accept = new Button { Content = action, Classes = { "action", "primary" } };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "action", "quiet" } };
        void Submit()
        {
            var text = input.Text ?? "";
            if (check?.Invoke(text) is { } problem)
            {
                error.Text = problem;
                error.IsVisible = true;
                return;
            }
            dialog.Close(text);
        }
        accept.Click += (_, _) => Submit();
        cancel.Click += (_, _) => dialog.Close(null);
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Submit(); } };
        dialog.Content = new StackPanel { [!MarginProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppDialogMargin"), Spacing = 16, Children =
        {
            new TextBlock { Text = title, FontSize = 23, FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = description, Opacity = 0.65, TextWrapping = TextWrapping.Wrap }, input, error,
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, accept } }
        }};
        dialog.Opened += (_, _) =>
        {
            input.Focus();
            if (selectLength >= 0) { input.SelectionStart = selectStart; input.SelectionEnd = selectStart + selectLength; }
            else input.SelectAll();
        };
        return await ShowOwnedDialogAsync<string?>(dialog, owner);
    }

    internal async Task<bool> Confirm(string title, string description, string action, Window? owner = null)
    {
        var dialog = Dialog(title);
        var accept = new Button { Content = action, Classes = { "action", "primary" } };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "action", "quiet" } };
        accept.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel { [!MarginProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppDialogMargin"), Spacing = 20, Children =
        {
            new TextBlock { Text = title, FontSize = 23, FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap },
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, accept } }
        }};
        dialog.Opened += (_, _) => accept.Focus();
        return await ShowOwnedDialogAsync<bool>(dialog, owner);
    }

    internal static Window Dialog(string title)
    {
        var dialog = new Window
        {
            Title = title, Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        dialog.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            dialog.Close(); // Default result: null for prompts, false for confirmations.
        }, RoutingStrategies.Tunnel);
        return dialog;
    }
}
