using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace SplitPersonality;

// The panel toolbar's buttons or the right-click menu's items: what shows, in what order.
// Closes with the new list of keys, or nothing when cancelled.
public partial class CustomizeDialog : Window
{
    private const string Separator = MenuItems.Separator;

    private readonly bool _menu;
    private readonly IReadOnlyList<CustomCommand> _commands = [];

    public CustomizeDialog()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        };
        Shown.SelectionChanged += (_, _) => UpdateButtons();
        Hidden.SelectionChanged += (_, _) => UpdateButtons();
        Shown.DoubleTapped += (_, _) => Remove();
        Hidden.DoubleTapped += (_, _) => Add();
    }

    internal CustomizeDialog(bool menu, IReadOnlyList<string> keys, IReadOnlyList<CustomCommand> commands) : this()
    {
        _menu = menu;
        _commands = commands;
        Title = Heading.Text = menu ? "Right-click menu" : "Panel toolbar";
        About.Text = menu
            ? "Items only show when they make sense for what's picked. Ctrl-click a few and Group as buttons to put them on one line. Double-click a name to move it across."
            : "The buttons above each panel; both panels share them. Double-click a name to move it across.";
        ShownHeading.Text = menu ? "SHOWN, TOP TO BOTTOM" : "SHOWN, LEFT TO RIGHT";
        Footnote.Text = menu
            ? "Your own commands are made in Settings > Commands, and wait in Available until added."
            : "The folder box stretches to fill the space, so it can move but not go. Your own commands are made in Settings > Commands.";
        Shown.SelectionMode = menu ? SelectionMode.Multiple : SelectionMode.Single;
        GroupButton.IsVisible = UngroupButton.IsVisible = menu;
        Fill(keys);
    }

    internal string[] Keys => Shown.Items.OfType<ListBoxItem>().Select(TagOf).ToArray();

    // Each name is a ListBoxItem tagged with its key, so moving one between the lists keeps it whole.
    // Its icon goes in front, as in the menu; a line of buttons and the folder box have none, and keep the room.
    private ListBoxItem Entry(string key)
    {
        var command = CustomCommands.Find(key, _commands);
        Control icon = command != null && CommandIcons.View(command) is { } view ? view
            : MainWindow.FindCommand(key) is { Icon.Length: > 0 } builtIn ? MainWindow.Glyph(builtIn.Icon)
            : new Border { Width = 16, Height = 16 };
        var text = command != null ? $"{command.Name}  (your command)" : Label(key);
        return new ListBoxItem
        {
            Tag = key,
            Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { icon, new TextBlock { Text = text } } }
        };
    }

    // The words of a row, without its icon.
    internal static string TextOf(ListBoxItem item) => item.Content is StackPanel { Children: [.., TextBlock text] } ? text.Text ?? "" : "";

    // A line of buttons reads as its buttons: [ Copy | Move | Rename ].
    private string Label(string key) =>
        !_menu ? ToolbarItems.Label(key)
        : MenuItems.IsGroup(key) ? "[ " + string.Join(" | ", MenuItems.Members(key).Select(ButtonText)) + " ]"
        : MenuItems.Label(key);

    private string ButtonText(string key) => CustomCommands.Find(key, _commands) is { } command
        ? command.Label is { Length: > 0 } label ? label : command.Name
        : MenuItems.ButtonLabel(key);

    private static string TagOf(ListBoxItem item) => (string)item.Tag!;

    // The menu always offers a separator; adding it adds a copy.
    private IEnumerable<string> All =>
        (_menu ? MenuItems.All : ToolbarItems.All)
        .Concat(_commands.Select(CustomCommands.Key));

    private void Fill(IReadOnlyList<string> keys)
    {
        Shown.Items.Clear();
        Hidden.Items.Clear();
        foreach (var key in keys) Shown.Items.Add(Entry(key));
        var used = keys.SelectMany(MenuItems.Members).ToHashSet();
        foreach (var key in All.Where(k => k == Separator || !used.Contains(k))) Hidden.Items.Add(Entry(key));
        SortAvailable();
        UpdateButtons();
    }

    // Available is kept in A to Z order, with the separator on top.
    private void SortAvailable()
    {
        var selected = Hidden.SelectedItem;
        var items = Hidden.Items.OfType<ListBoxItem>()
            .OrderBy(i => TagOf(i) == Separator ? 0 : 1).ThenBy(TextOf, StringComparer.CurrentCultureIgnoreCase).ToList();
        Hidden.Items.Clear();
        foreach (var item in items) Hidden.Items.Add(item);
        Hidden.SelectedItem = selected;
    }

    private List<ListBoxItem> Picked() =>
        Shown.SelectedItems?.OfType<ListBoxItem>().OrderBy(i => Shown.Items.IndexOf(i)).ToList() ?? [];

    // The keys a group would hold, or null when the picked rows can't make one.
    private static List<string>? GroupOf(List<ListBoxItem> picked)
    {
        if (picked.Count < 2 || picked.Any(i => TagOf(i) == Separator)) return null;
        var keys = picked.SelectMany(i => MenuItems.Members(TagOf(i))).ToList();
        return keys.Count <= MenuItems.MaxButtons ? keys : null;
    }

    private void UpdateButtons()
    {
        var picked = Picked();
        AddButton.IsEnabled = Hidden.SelectedItem != null;
        RemoveButton.IsEnabled = picked.Any(i => TagOf(i) != ToolbarItems.Path);
        UpButton.IsEnabled = picked.Count == 1 && Shown.SelectedIndex > 0;
        DownButton.IsEnabled = picked.Count == 1 && Shown.SelectedIndex < Shown.ItemCount - 1;
        GroupButton.IsEnabled = GroupOf(picked) != null;
        UngroupButton.IsEnabled = picked.Count == 1 && MenuItems.IsGroup(TagOf(picked[0]));
    }

    private void Add()
    {
        if (Hidden.SelectedItem is not ListBoxItem item) return;
        if (TagOf(item) == Separator) item = Entry(Separator);
        else Hidden.Items.Remove(item);
        // Below what's picked on the left, or at the end when nothing is.
        var below = Picked().LastOrDefault();
        Shown.Items.Insert(below == null ? Shown.Items.Count : Shown.Items.IndexOf(below) + 1, item);
        Shown.SelectedItem = item;
        UpdateButtons();
    }

    // Everything picked goes back to Available. A line of buttons goes back as its separate items.
    private void Remove()
    {
        foreach (var item in Picked().Where(i => TagOf(i) != ToolbarItems.Path))
        {
            Shown.Items.Remove(item);
            if (MenuItems.IsGroup(TagOf(item)))
                foreach (var key in MenuItems.Members(TagOf(item))) Hidden.Items.Add(Entry(key));
            else if (TagOf(item) != Separator) Hidden.Items.Add(item);
        }
        SortAvailable();
        UpdateButtons();
    }

    private void Shift(int by)
    {
        if (Picked() is not [var item]) return;
        var index = Shown.SelectedIndex + by;
        if (index < 0 || index >= Shown.ItemCount) return;
        Shown.Items.Remove(item);
        Shown.Items.Insert(index, item);
        Shown.SelectedItem = item;
        UpdateButtons();
    }

    // The picked rows become one line of buttons where the first of them was.
    private void GroupPicked()
    {
        var picked = Picked();
        if (GroupOf(picked) is not { } keys) return;
        var index = Shown.Items.IndexOf(picked[0]);
        foreach (var item in picked) Shown.Items.Remove(item);
        var group = Entry(MenuItems.Group(keys));
        Shown.Items.Insert(index, group);
        Shown.SelectedItem = group;
        UpdateButtons();
    }

    private void Ungroup()
    {
        if (Picked() is not [var group] || !MenuItems.IsGroup(TagOf(group))) return;
        var index = Shown.Items.IndexOf(group);
        Shown.Items.Remove(group);
        foreach (var key in MenuItems.Members(TagOf(group)).Reverse()) Shown.Items.Insert(index, Entry(key));
        Shown.SelectedIndex = index;
        UpdateButtons();
    }

    private void Add_Click(object? sender, RoutedEventArgs e) => Add();
    private void Remove_Click(object? sender, RoutedEventArgs e) => Remove();
    private void Up_Click(object? sender, RoutedEventArgs e) => Shift(-1);
    private void Down_Click(object? sender, RoutedEventArgs e) => Shift(1);
    private void Group_Click(object? sender, RoutedEventArgs e) => GroupPicked();
    private void Ungroup_Click(object? sender, RoutedEventArgs e) => Ungroup();
    private void Reset_Click(object? sender, RoutedEventArgs e) => Fill(_menu ? MenuItems.DefaultKeys : ToolbarItems.DefaultKeys);
    private void Save_Click(object? sender, RoutedEventArgs e) => Close(Keys);
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
