using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SplitPersonality.Core;

namespace SplitPersonality;

// Ctrl+F: what to look for and where. It searches here, and closes with the search once something turns up,
// so nothing found leaves the boxes as they were to fix and try again. Nothing when cancelled.
public partial class SearchDialog : Window
{
    private readonly SearchSettings _options = new();
    private IReadOnlyList<string> _defaultSkip = SearchRun.DefaultExcluded;
    private SearchRun? _run;
    private bool _handedOver;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(150) };

    // What was last searched for, or typed in when it closed, for the tab to start from next time.
    internal SearchQuery? Criteria { get; private set; }

    public SearchDialog()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (_run is { Done: false }) _run.Stop();
            else Close();
        };
        _watch.Tick += (_, _) => Watch();
        Closing += (_, _) => { if (!_handedOver) Criteria = Build() ?? Criteria; };
        // A search that found nothing yet stops with the dialog; one that's handed over carries on in its tab.
        Closed += (_, _) =>
        {
            _watch.Stop();
            if (!_handedOver) _run?.Stop();
        };
        When.SelectionChanged += (_, _) => Between.IsVisible = When.SelectedIndex == 5;
        SkipBox.TextChanged += (_, _) => ShowSkip();
        Opened += (_, _) => { NameBox.Focus(); };
    }

    // Starts from the last search when there is one (a results tab), else from the folder the panel is in.
    internal SearchDialog(AppSettings settings, string root, SearchQuery? last = null) : this()
    {
        _options = settings.Search ?? new();
        NameBox.ItemsSource = settings.RecentNames ?? [];
        TextQuery.ItemsSource = settings.RecentTexts ?? [];
        RootBox.ItemsSource = settings.RecentSearchFolders ?? [];
        RootBox.Text = root;
        _defaultSkip = _options.ExcludedList;
        // A results tab's own choice carries over to the next search from it.
        SkipBox.Text = string.Join(Environment.NewLine, last?.Excluded ?? _defaultSkip);
        EverythingNote.Text = !_options.UseEverything ? "" : Everything.IsRunning
            ? "Name searches use Everything." : "Everything isn't running, so folders are searched one by one.";
        if (last == null) return;
        NameBox.Text = last.Name;
        TextQuery.Text = last.Text;
        MatchCase.IsChecked = last.MatchCase;
        WholeWord.IsChecked = last.WholeWord;
        UseRegex.IsChecked = last.UseRegex;
        Subfolders.IsChecked = last.Subfolders;
        IncludeFolders.IsChecked = last.IncludeFolders;
        MinSize.Value = last.MinSize is { } min ? min / (decimal)(1 << 20) : null;
        MaxSize.Value = last.MaxSize is { } max ? max / (decimal)(1 << 20) : null;
        if (last.After != null || last.Before != null)
        {
            When.SelectedIndex = 5;
            From.SelectedDate = last.After;
            To.SelectedDate = last.Before;
        }
    }

    private IReadOnlyList<string> Skip => (SkipBox.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void ShowSkip()
    {
        var skip = Skip;
        SkipSummary.Text = skip.Count == 0 ? "Skipping no folders."
            : $"Skipping {skip.Count} folder{(skip.Count == 1 ? "" : "s")}{(skip.SequenceEqual(_defaultSkip) ? "" : " (just this search)")}: {string.Join(", ", skip)}";
    }

    private void SkipChange_Click(object? sender, RoutedEventArgs e)
    {
        SkipEditor.IsVisible = !SkipEditor.IsVisible;
        SkipChange.Content = SkipEditor.IsVisible ? "Hide" : "Change";
        if (SkipEditor.IsVisible) SkipBox.Focus();
    }

    private void SkipNothing_Click(object? sender, RoutedEventArgs e) => SkipBox.Text = "";

    private void SkipDefaults_Click(object? sender, RoutedEventArgs e) => SkipBox.Text = string.Join(Environment.NewLine, _defaultSkip);

    // Null, with the reason shown, when something can't be searched for.
    internal SearchQuery? Build()
    {
        SearchQuery? Fail(string why)
        {
            Problem.Text = why;
            Problem.IsVisible = true;
            return null;
        }
        Problem.IsVisible = false;
        if (string.IsNullOrWhiteSpace(RootBox.Text)) return Fail("Choose a folder to search.");
        string root;
        try { root = PathRules.Normalize(RootBox.Text); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Fail("That folder path isn't valid.");
        }
        if (!Directory.Exists(root)) return Fail("That folder isn't there.");
        const decimal maxMb = long.MaxValue / (decimal)(1 << 20);
        if (MinSize.Value > maxMb || MaxSize.Value > maxMb) return Fail("That file size is too large.");
        long? Bytes(decimal? mb) => mb is { } value ? (long)(value * (1 << 20)) : null;
        var today = DateTime.Today;
        var (after, before) = When.SelectedIndex switch
        {
            1 => (today, (DateTime?)null),
            2 => (today.AddDays(-6), null),
            3 => (today.AddDays(-29), null),
            4 => (today.AddYears(-1), null),
            5 => (From.SelectedDate, To.SelectedDate),
            _ => ((DateTime?)null, (DateTime?)null)
        };
        var query = new SearchQuery(root, NameBox.Text?.Trim() ?? "", TextQuery.Text is { Length: > 0 } text ? text : null,
            MatchCase.IsChecked == true, WholeWord.IsChecked == true, UseRegex.IsChecked == true, Subfolders.IsChecked == true,
            IncludeFolders.IsChecked == true, Bytes(MinSize.Value), Bytes(MaxSize.Value), after, before,
            Skip, (long)Math.Max(1, _options.MaxTextMB) << 20, _options.UseEverything);
        if (query.MinSize > query.MaxSize) return Fail("The smallest size is bigger than the largest.");
        if (query.After > query.Before) return Fail("The first date is after the second.");
        try { query.TextMatcher(); }
        catch (ArgumentException e) { return Fail("That regular expression doesn't work: " + e.Message); }
        return query;
    }

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        var start = Directory.Exists(RootBox.Text) ? await StorageProvider.TryGetFolderFromPathAsync(RootBox.Text!) : null;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Look in", SuggestedStartLocation = start });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) RootBox.Text = path;
    }

    private void Search_Click(object? sender, RoutedEventArgs e)
    {
        if (_run is { Done: false } || Build() is not { } query) return;
        Criteria = query;
        _run = new SearchRun(query);
        _run.Start();
        SearchButton.IsEnabled = false;
        CancelButton.Content = "Stop";
        Status.Text = "Searching…";
        Status.IsVisible = true;
        _watch.Start();
    }

    // The first thing found opens the results; a search that ends with nothing says so and leaves the boxes be.
    private void Watch()
    {
        if (_run == null) return;
        // Done is read before the count, so a last find just before the end isn't missed.
        var done = _run.Done;
        if (_run.Count > 0)
        {
            _watch.Stop();
            _handedOver = true;
            Close(_run);
            return;
        }
        if (!done)
        {
            Status.Text = _run.Looking is { } folder ? $"Searching {folder}…" : "Searching…";
            return;
        }
        _watch.Stop();
        SearchButton.IsEnabled = true;
        CancelButton.Content = "Cancel";
        Status.Text = _run.Error is { } error ? $"Stopped: {error}" : _run.Stopped ? "Stopped. Nothing found." : "Nothing found.";
        NameBox.Focus();
    }

    // While searching, it stops the search; otherwise it closes.
    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        if (_run is { Done: false }) _run.Stop();
        else Close();
    }
}
