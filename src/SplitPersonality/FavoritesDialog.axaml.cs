using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using SplitPersonality.Core;

namespace SplitPersonality;

// Closes with the new list, or nothing when cancelled.
public partial class FavoritesDialog : Window
{
    public FavoritesDialog()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.Delete && List.SelectedItems?.Count > 0) { e.Handled = true; Remove(); }
        };
        List.SelectionChanged += (_, _) => UpdateButtons();
        List.DoubleTapped += async (_, _) => await EditPicked();
    }

    internal MenuFlyout KnownMenu => (MenuFlyout)AddButton.Flyout!;

    // Windows' folders, by Explorer's name so they follow the folder to another PC. One already in the list,
    // or one this PC doesn't have, can't be picked.
    internal void FillKnownMenu()
    {
        KnownMenu.Items.Clear();
        foreach (var name in Core.KnownFolders.Offered)
        {
            var path = "shell:" + name;
            var folder = Core.KnownFolders.Resolve(path);
            if (folder == path || !Directory.Exists(folder)) continue;
            var item = new MenuItem { Header = name, IsEnabled = !Has(path) };
            ToolTip.SetTip(item, folder);
            item.Click += (_, _) => Add(path);
            KnownMenu.Items.Add(item);
        }
    }

    // Typed rather than picked: Windows' folder picker won't take a server, and may not see shares only Explorer
    // has logged in to. It starts on the active panel's folder. One that can't be found is warned about once;
    // Add again takes it anyway (a share may need a login first, a drive may be unplugged).
    internal async Task AddTyped()
    {
        if (Owner is not MainWindow main) return;
        var start = main.Active.Location is { Kind: Core.LocationKind.Folder } here ? here.Path : "";
        if (await AskPath("Add a favorite", start, "Add") is { } path) Add(path);
    }

    // The picked favorite, changed in place; double-clicking one does the same.
    internal async Task EditPicked()
    {
        if (Picked() is not [var index] || List.Items[index] is not ListBoxItem { Tag: string path } || path == AppSettings.FavoriteSeparator) return;
        if (await AskPath("Edit favorite", path, "Save", path) is not { } changed) return;
        List.Items[index] = Row(changed);
        ((ListBoxItem)List.Items[index]!).IsSelected = true;
        UpdateButtons();
    }

    // Asks for a path, cleaned up; null when cancelled. Editing is the favorite being changed, which may keep its path.
    private async Task<string?> AskPath(string title, string start, string action, string? editing = null)
    {
        if (Owner is not MainWindow main) return null;
        string? warned = null;
        var text = await main.Prompt(title, @"A folder, a network share (\\server\share) or a server (\\server).", start, action, Check, owner: this);
        return text == null ? null : Clean(text);

        string? Check(string text)
        {
            var trimmed = text.Trim();
            if (trimmed.Length == 0) return "Type a path.";
            string clean;
            try { clean = Clean(trimmed); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return "That isn't a path."; }
            if (Has(clean) && !(editing != null && PathRules.AreEqual(Core.KnownFolders.Resolve(clean), Core.KnownFolders.Resolve(editing))))
                return "That's already a favorite.";
            if (Core.Location.Parse(trimmed) is { Kind: not (Core.LocationKind.Computer or Core.LocationKind.Network) } || trimmed == warned) return null;
            warned = trimmed;
            return $"Can't find that folder from here. {action} again to {action.ToLowerInvariant()} it anyway.";
        }
        static string Clean(string text) =>
            text.Trim().StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? text.Trim() : PathRules.Normalize(text);
    }

    // Compared by where they lead, so shell:Downloads and the Downloads folder count as the same.
    internal bool Has(string path) => path != AppSettings.FavoriteSeparator &&
        Paths.Any(p => PathRules.Comparer.Equals(Core.KnownFolders.Resolve(p), Core.KnownFolders.Resolve(path)));

    internal void Add(string path)
    {
        if (!Has(path)) List.Items.Add(Row(path));
        UpdateButtons();
    }

    internal FavoritesDialog(IEnumerable<string> favorites) : this()
    {
        foreach (var path in favorites) List.Items.Add(Row(path));
        UpdateButtons();
    }

    internal string[] Paths => List.Items.OfType<ListBoxItem>().Select(i => (string)i.Tag!).ToArray();

    // The folder's name, then its full path, on one line. One that isn't there any more is dimmed and says so.
    internal static ListBoxItem Row(string path)
    {
        if (path == AppSettings.FavoriteSeparator)
            return new ListBoxItem
            {
                Tag = path, MinHeight = 0, Padding = new Avalonia.Thickness(10, 6),
                Content = new Separator { Margin = new Avalonia.Thickness(0) }
            };
        // A shell:Downloads favorite is named for the folder it stands for.
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Core.KnownFolders.Resolve(path)));
        // Network places can't always be checked (no login yet), so they're never marked missing.
        var missing = !path.StartsWith(@"\\", StringComparison.Ordinal) && !Directory.Exists(Core.KnownFolders.Resolve(path)) && Core.Location.Parse(path) == null;
        var text = new DockPanel();
        var title = new TextBlock { Text = (name.Length > 0 ? name : path) + (missing ? "  (not found)" : ""), FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new Avalonia.Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(title, Dock.Left);
        text.Children.Add(title);
        text.Children.Add(new TextBlock { Text = path, FontSize = 11, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        return new ListBoxItem { Content = text, Tag = path, Opacity = missing ? 0.55 : 1 };
    }

    private void UpdateButtons()
    {
        var picked = Picked();
        UpButton.IsEnabled = picked.Count > 0 && picked[0] > 0;
        DownButton.IsEnabled = picked.Count > 0 && picked[^1] < List.Items.Count - 1;
        RemoveButton.IsEnabled = picked.Count > 0;
        EditButton.IsEnabled = picked is [var one] && List.Items[one] is ListBoxItem { Tag: string path } && path != AppSettings.FavoriteSeparator;
        EmptyText.IsVisible = List.Items.Count == 0;
        // Filled ahead, not as it opens: a menu filled while opening showed up empty.
        FillKnownMenu();
    }

    private List<int> Picked() =>
        List.Items.OfType<ListBoxItem>().Select((item, i) => (item, i)).Where(x => x.item.IsSelected).Select(x => x.i).ToList();

    private async void Add_Click(object? sender, RoutedEventArgs e) => await AddTyped();
    private async void Edit_Click(object? sender, RoutedEventArgs e) => await EditPicked();

    // After the last picked row, or at the end.
    private void AddSeparator_Click(object? sender, RoutedEventArgs e)
    {
        var picked = Picked();
        List.Items.Insert(picked.Count > 0 ? picked[^1] + 1 : List.Items.Count, Row(AppSettings.FavoriteSeparator));
        UpdateButtons();
    }

    // Moves the picked rows one place, keeping them picked.
    private void Shift(int by)
    {
        var picked = Picked();
        var items = List.Items.OfType<ListBoxItem>().ToList();
        foreach (var i in by < 0 ? picked : Enumerable.Reverse(picked))
        {
            var item = items[i];
            items.RemoveAt(i);
            items.Insert(i + by, item);
        }
        List.Items.Clear();
        foreach (var item in items) List.Items.Add(item);
        foreach (var i in picked) items[i + by].IsSelected = true;
        UpdateButtons();
    }

    private void Up_Click(object? sender, RoutedEventArgs e) => Shift(-1);
    private void Down_Click(object? sender, RoutedEventArgs e) => Shift(1);
    private void Remove_Click(object? sender, RoutedEventArgs e) => Remove();

    private void Remove()
    {
        foreach (var item in List.Items.OfType<ListBoxItem>().Where(i => i.IsSelected).ToList()) List.Items.Remove(item);
        UpdateButtons();
    }

    private void Save_Click(object? sender, RoutedEventArgs e) => Close(Paths);
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
