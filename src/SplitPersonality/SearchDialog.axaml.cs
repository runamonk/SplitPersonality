using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SplitPersonality.Core;

namespace SplitPersonality;

// Ctrl+F: what to look for and where. Closes with the search to run, or nothing when cancelled.
public partial class SearchDialog : Window
{
    private readonly SearchSettings _options = new();

    public SearchDialog()
    {
        InitializeComponent();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        When.SelectionChanged += (_, _) => Between.IsVisible = When.SelectedIndex == 5;
        Opened += (_, _) => { NameBox.Focus(); };
    }

    // Starts from the last search when there is one (a results tab), else from the folder the panel is in.
    internal SearchDialog(AppSettings settings, string root, SearchQuery? last = null) : this()
    {
        _options = settings.Search ?? new();
        NameBox.ItemsSource = settings.RecentNames ?? [];
        TextQuery.ItemsSource = settings.RecentTexts ?? [];
        RootBox.Text = root;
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

    // Null, with the reason shown, when something can't be searched for.
    internal SearchQuery? Build()
    {
        string? Fail(string why)
        {
            Problem.Text = why;
            Problem.IsVisible = true;
            return null;
        }
        Problem.IsVisible = false;
        var root = PathRules.Normalize(RootBox.Text ?? "");
        if (!Directory.Exists(root)) { Fail("That folder isn't there."); return null; }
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
            _options.ExcludedList, (long)Math.Max(1, _options.MaxTextMB) << 20, _options.UseEverything);
        if (query.MinSize > query.MaxSize) { Fail("The smallest size is bigger than the largest."); return null; }
        if (query.After > query.Before) { Fail("The first date is after the second."); return null; }
        try { query.TextMatcher(); }
        catch (ArgumentException e) { Fail("That regular expression doesn't work: " + e.Message); return null; }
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
        if (Build() is { } query) Close(query);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
