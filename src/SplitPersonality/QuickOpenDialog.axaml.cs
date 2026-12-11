using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using SplitPersonality.Core;
using Location = SplitPersonality.Core.Location;

namespace SplitPersonality;

// Kind is what the row is: Favorite, Recent, Drive, Path, or Everything for what it found.
public sealed record QuickOpenItem(string Path, string Name, string Location, string Kind, bool IsFile = false)
{
    public string IconData => Kind switch
    {
        "Favorite" => "M 10,2 L 12.4,7.2 L 18,7.8 L 13.8,11.6 L 15,17.2 L 10,14.4 L 5,17.2 L 6.2,11.6 L 2,7.8 L 7.6,7.2 Z",
        "Recent" => "M 18,10 A 8,8 0 1 1 18,9.99 M 10,5 L 10,10 L 13,12",
        "Drive" => "M 2,6 L 18,6 L 18,14 L 2,14 Z M 14,10 L 15,10",
        _ when IsFile => "M 4,2 L 12,2 L 16,6 L 16,18 L 4,18 Z M 12,2 L 12,6 L 16,6",
        _ => "M 2,4 L 8,4 L 10,6 L 18,6 L 18,16 L 2,16 Z"
    };
}

public partial class QuickOpenDialog : Window
{
    public sealed record Choice(string Path, bool IsFile, bool OtherPanel);

    private readonly QuickOpenSettings _options = new();
    private readonly List<QuickOpenItem> _local = [];
    // The folder used before this one, picked while nothing is typed, so Enter flips back to it.
    private string? _last;
    private CancellationTokenSource? _search;

    public QuickOpenDialog()
    {
        InitializeComponent();
        Opened += (_, _) => Query.Focus();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Closed += (_, _) => _search?.Cancel();
    }

    internal QuickOpenDialog(AppSettings settings, Location current) : this()
    {
        _options = settings.QuickOpen ?? new();
        var saved = settings.FavoriteList.Where(f => f != AppSettings.FavoriteSeparator).ToList();
        var favorites = saved.Select(KnownFolders.Resolve).ToList();
        // A favorite with a name of its own is listed, and found, by it.
        foreach (var favorite in saved)
            _local.Add(Item(KnownFolders.Resolve(favorite), "Favorite") is var item && settings.FavoriteName(favorite) is { } name ? item with { Name = name } : item);
        _last = (settings.RecentFolders ?? []).FirstOrDefault(p => !PathRules.AreEqual(p, current.Path));
        foreach (var path in (settings.RecentFolders ?? []).Where(p => !PathRules.AreEqual(p, current.Path) && !favorites.Contains(p, PathRules.Comparer)))
            _local.Add(Item(path, "Recent"));
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
                _local.Add(new QuickOpenItem(drive.Name, drive.Name.TrimEnd('\\'), DriveLabel(drive), "Drive"));
        }
        catch (IOException) { }
        EverythingStatus.Text = !_options.UseEverything ? "Everything is off in Settings"
            : Everything.IsRunning ? "Searching with Everything" : "Everything isn't running";
        Filter();
    }

    private static string DriveLabel(DriveInfo drive)
    {
        try { return drive.IsReady && drive.VolumeLabel.Length > 0 ? drive.VolumeLabel : drive.DriveType.ToString(); }
        catch (IOException) { return drive.DriveType.ToString(); }
    }

    private static QuickOpenItem Item(string path, string kind, bool isFile = false)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return new QuickOpenItem(path, name.Length == 0 ? path : name, Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path, kind, isFile);
    }

    private void Query_Changed(object? sender, TextChangedEventArgs e) => Filter();

    // A path being typed: ~, %VARIABLES%, a drive or a share.
    private static bool LooksLikePath(string term) =>
        term.StartsWith('~') || term.StartsWith('%') || term.StartsWith(@"\\") || term.Length >= 2 && term[1] == ':' || KnownFolders.IsKnown(term);

    private void Filter()
    {
        if (Results == null) return;
        _search?.Cancel();
        var term = (Query.Text ?? "").Trim();
        var items = new List<QuickOpenItem>();
        if (LooksLikePath(term)) items.AddRange(PathMatches(term));
        if (term.Length == 0) items.AddRange(_local);
        else
            items.AddRange(_local.Select(i => (Item: i, Score: QuickOpenSearch.Score(term, i.Path)))
                .Where(r => r.Score >= 0).OrderByDescending(r => r.Score).Select(r => r.Item));
        // A drive typed as a path shows as the drive, in the path's place at the top.
        var shown = items.GroupBy(i => i.Path, PathRules.Comparer).Select(g => g.FirstOrDefault(i => i.Kind == "Drive") ?? g.First()).ToList();
        Show(shown, term.Length == 0 && _last != null ? shown.FirstOrDefault(i => PathRules.AreEqual(i.Path, _last)) : null);
        if (_options.UseEverything && term.Length >= 2 && !LooksLikePath(term)) _ = AskEverything(term, items);
    }

    // The folder typed so far and, below it, the folders whose names start with the last part.
    private static IEnumerable<QuickOpenItem> PathMatches(string term)
    {
        var expanded = term.StartsWith('~') ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + term[1..]
            : Environment.ExpandEnvironmentVariables(KnownFolders.Resolve(term));
        var found = new List<QuickOpenItem>();
        if (Location.Parse(expanded) is { Kind: not LocationKind.Computer } exact) found.Add(Item(exact.Path, "Path"));
        var cut = expanded.LastIndexOf('\\');
        if (cut < 0) return found;
        var folder = expanded[..(cut + 1)];
        var start = expanded[(cut + 1)..];
        try
        {
            if (Directory.Exists(folder))
                found.AddRange(new DirectoryInfo(folder).EnumerateDirectories(start + "*", new EnumerationOptions { IgnoreInaccessible = true })
                    .Take(40).Select(d => Item(d.FullName, "Path")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return found;
    }

    // Everything's answer goes below what's already listed, so rows never jump around under the cursor.
    private async Task AskEverything(string term, List<QuickOpenItem> shown)
    {
        var search = new CancellationTokenSource();
        _search = search;
        try
        {
            await Task.Delay(120, search.Token);
            var query = QuickOpenSearch.BuildQuery(term, _options.IncludeFiles, _options.ExcludedList);
            var found = await Everything.SearchAsync(query, QuickOpenSearch.MatchPath(term), QuickOpenSearch.Fetch, TimeSpan.FromSeconds(3), search.Token);
            if (found == null || search.IsCancellationRequested) return;
            var more = QuickOpenSearch.Rank(term, found).Take(Math.Max(1, _options.MaxResults))
                .Select(i => Item(i.Path, "Everything", !i.IsFolder));
            var selected = Results.SelectedItem;
            Show(shown.Concat(more).DistinctBy(i => i.Path, PathRules.Comparer).ToList(), keep: selected as QuickOpenItem);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is TimeoutException or IOException or System.ComponentModel.Win32Exception)
        {
            EverythingStatus.Text = "Everything didn't answer";
        }
    }

    private void Show(List<QuickOpenItem> items, QuickOpenItem? keep = null)
    {
        Results.ItemsSource = items;
        var index = keep == null ? 0 : Math.Max(0, items.IndexOf(keep));
        Results.SelectedIndex = items.Count == 0 ? -1 : index;
        EmptyMessage.IsVisible = items.Count == 0;
        if (items.Count > 0) Results.ScrollIntoView(items[index]);
    }

    private void OpenSelected(bool otherPanel)
    {
        if (Results.SelectedItem is QuickOpenItem item) Close(new Choice(item.Path, item.IsFile, otherPanel));
    }

    // Only open when an item was clicked, not the scrollbar or empty space.
    private void Results_Tapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null) OpenSelected(e.KeyModifiers.HasFlag(KeyModifiers.Control));
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        else if (e.Key == Key.Enter) { e.Handled = true; OpenSelected(e.KeyModifiers.HasFlag(KeyModifiers.Control)); }
        else if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown)
        {
            e.Handled = true;
            if (Results.ItemCount == 0) return;
            var step = e.Key switch { Key.Up => -1, Key.Down => 1, Key.PageUp => -10, _ => 10 };
            Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + step, 0, Results.ItemCount - 1);
            Results.ScrollIntoView(Results.SelectedItem!);
        }
    }
}
