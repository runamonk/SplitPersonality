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
    // What a group without a look of its own shows.
    private readonly ButtonLook _standardLook = ButtonLook.Both;

    public CustomizeDialog()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        };
        Shown.SelectionChanged += (_, _) => UpdateButtons();
        Hidden.SelectionChanged += (_, _) => UpdateButtons();
        Filter.TextChanged += (_, _) => ApplyFilter();
        Shown.DoubleTapped += (_, _) => Remove();
        Hidden.DoubleTapped += (_, _) => Add();
    }

    internal CustomizeDialog(bool menu, IReadOnlyList<string> keys, IReadOnlyList<CustomCommand> commands, ButtonLook standardLook = ButtonLook.Both) : this()
    {
        _menu = menu;
        _commands = commands;
        _standardLook = standardLook;
        Title = Heading.Text = menu ? "Right-click menu" : "Panel toolbar";
        About.Text = menu
            ? "Items only show when they make sense for what's picked. Ctrl-click a few and Group as buttons to put them on one line, or Combine as dropdown for one button with the rest under an arrow. Double-click a name to move it across."
            : "The buttons above each panel; both panels share them. Ctrl-click a few and Combine as dropdown for one button with the rest under an arrow. Double-click a name to move it across.";
        ShownHeading.Text = menu ? "SHOWN, TOP TO BOTTOM" : "SHOWN, LEFT TO RIGHT";
        Footnote.Text = menu
            ? "Your own commands are made in Settings > Commands, and wait in Available until added."
            : "The folder box stretches to fill the space, so it can move but not go. Your own commands are made in Settings > Commands.";
        Shown.SelectionMode = SelectionMode.Multiple;
        GroupButton.IsVisible = menu;
        Fill(keys);
    }

    internal string[] Keys => Shown.Items.OfType<ListBoxItem>().Select(TagOf).ToArray();

    // Each name is a ListBoxItem tagged with its key, so moving one between the lists keeps it whole.
    // Its icon goes in front, as in the menu; a line of buttons and the folder box have none, and keep the room.
    private ListBoxItem Entry(string key)
    {
        var command = CustomCommands.Find(MenuItems.Choices(key)[0], _commands);
        Control icon = command != null && CommandIcons.View(command) is { } view ? view
            : MainWindow.FindCommand(MenuItems.Choices(key)[0]) is { Icon.Length: > 0 } builtIn ? MainWindow.Glyph(builtIn.Icon)
            : new Border { Width = 16, Height = 16 };
        var text = MenuItems.IsSplit(key) ? Label(key) : command != null ? $"{command.Name}  (your command)" : Label(key);
        return new ListBoxItem
        {
            Tag = key,
            Content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { icon, new TextBlock { Text = text } } }
        };
    }

    // The words of a row, without its icon.
    internal static string TextOf(ListBoxItem item) => item.Content is StackPanel { Children: [.., TextBlock text] } ? text.Text ?? "" : "";

    // A line of buttons reads as its buttons, and its look when it isn't both: [ Copy | Move | Rename ]  icons only.
    private string Label(string key) =>
        MenuItems.IsSplit(key) ? MenuItems.SplitLabel(MenuItems.Choices(key).Select(k => ToolbarItems.Name(k, _commands)).ToList())
        : !_menu ? ToolbarItems.Label(key)
        : MenuItems.IsGroup(key) ? "[ " + string.Join(" | ", MenuItems.Members(key).Select(ButtonText)) + " ]" + MenuItems.LookOf(key) switch
        {
            ButtonLook.Icons => "  icons only",
            ButtonLook.Labels => "  labels only",
            _ => ""
        }
        : MenuItems.Label(key);

    private string ButtonText(string key) => MenuItems.IsSplit(key) ? ButtonText(MenuItems.Choices(key)[0]) + " ▾"
        : CustomCommands.Find(key, _commands) is { } command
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
        RefreshAvailable();
    }

    // Everything not shown yet. A ready-made dropdown waits here only while none of its choices are used.
    private void RefreshAvailable()
    {
        var selected = Hidden.SelectedItem is ListBoxItem item ? TagOf(item) : null;
        Hidden.Items.Clear();
        // A command waits here until it's used on its own, even while it's in a dropdown;
        // a ready-made dropdown waits while no dropdown has any of its choices.
        var members = Keys.SelectMany(MenuItems.Members).ToList();
        var singles = members.Where(k => !MenuItems.IsSplit(k)).ToHashSet();
        var inDropdowns = members.Where(MenuItems.IsSplit).SelectMany(MenuItems.Choices).ToHashSet();
        foreach (var key in All.Where(k => k == Separator || (MenuItems.IsSplit(k) ? !MenuItems.Choices(k).Any(inDropdowns.Contains) : !singles.Contains(k))))
        {
            var entry = Entry(key);
            Hidden.Items.Add(entry);
            if (key == selected) Hidden.SelectedItem = entry;
        }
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
        ApplyFilter();
    }

    // The box above Available narrows it to names containing what's typed.
    private void ApplyFilter()
    {
        var text = Filter.Text?.Trim() ?? "";
        foreach (var item in Hidden.Items.OfType<ListBoxItem>())
            item.IsVisible = text.Length == 0 || TextOf(item).Contains(text, StringComparison.CurrentCultureIgnoreCase);
        if (Hidden.SelectedItem is ListBoxItem { IsVisible: false }) Hidden.SelectedItem = null;
    }

    private List<ListBoxItem> Picked() =>
        Shown.SelectedItems?.OfType<ListBoxItem>().OrderBy(i => Shown.Items.IndexOf(i)).ToList() ?? [];

    // The keys a group would hold, or null when the picked rows can't make one. Merging keeps the first group's look.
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
        SplitButton.IsEnabled = SplitOf(picked) != null;
        UngroupButton.IsEnabled = EditGroupButton.IsEnabled = picked.Count == 1 && (MenuItems.IsGroup(TagOf(picked[0])) || MenuItems.IsSplit(TagOf(picked[0])));
    }

    private void Add()
    {
        if (Hidden.SelectedItem is not ListBoxItem picked) return;
        var item = Entry(TagOf(picked));
        // Below what's picked on the left, or at the end when nothing is.
        var below = Picked().LastOrDefault();
        Shown.Items.Insert(below == null ? Shown.Items.Count : Shown.Items.IndexOf(below) + 1, item);
        Shown.SelectedItems?.Clear();
        Shown.SelectedItem = item;
        RefreshAvailable();
    }

    // Everything picked goes back to Available. A line of buttons or a dropdown goes back as its separate items.
    private void Remove()
    {
        foreach (var item in Picked().Where(i => TagOf(i) != ToolbarItems.Path)) Shown.Items.Remove(item);
        RefreshAvailable();
    }

    // The keys a dropdown would hold: two or more commands, not the folder box, a separator or a line of buttons.
    private static List<string>? SplitOf(List<ListBoxItem> picked)
    {
        if (picked.Count < 2 || picked.Any(i => TagOf(i) == Separator || TagOf(i) == ToolbarItems.Path || MenuItems.IsGroup(TagOf(i)))) return null;
        return picked.SelectMany(i => MenuItems.Choices(TagOf(i))).ToList();
    }

    // The picked rows become one dropdown where the first of them was; the first is what its button does.
    private void SplitPicked()
    {
        var picked = Picked();
        if (SplitOf(picked) is not { } keys) return;
        var index = Shown.Items.IndexOf(picked[0]);
        foreach (var item in picked) Shown.Items.Remove(item);
        var split = Entry(MenuItems.Split(keys));
        Shown.Items.Insert(index, split);
        Shown.SelectedItems?.Clear();
        Shown.SelectedItem = split;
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
        var look = picked.Select(TagOf).FirstOrDefault(MenuItems.IsGroup) is { } first ? MenuItems.LookOf(first) : null;
        var group = Entry(MenuItems.Group(keys, look));
        Shown.Items.Insert(index, group);
        Shown.SelectedItem = group;
        UpdateButtons();
    }

    private void Ungroup()
    {
        if (Picked() is not [var group] || !MenuItems.IsGroup(TagOf(group)) && !MenuItems.IsSplit(TagOf(group))) return;
        var index = Shown.Items.IndexOf(group);
        Shown.Items.Remove(group);
        var parts = MenuItems.IsSplit(TagOf(group)) ? MenuItems.Choices(TagOf(group)) : MenuItems.Members(TagOf(group));
        Shown.SelectedItems?.Clear();
        foreach (var key in parts.Reverse()) Shown.Items.Insert(index, Entry(key));
        Shown.SelectedIndex = index;
        UpdateButtons();
    }

    // A group's buttons in a new order, some taken out (back to Available), and its look. One left becomes a plain item.
    internal void EditGroup(ListBoxItem group, IReadOnlyList<string> members, ButtonLook? look)
    {
        var index = Shown.Items.IndexOf(group);
        if (index < 0) return;
        var split = MenuItems.IsSplit(TagOf(group));
        Shown.Items.Remove(group);
        if (members.Count > 0)
        {
            var edited = Entry(members.Count == 1 ? members[0] : split ? MenuItems.Split(members) : MenuItems.Group(members, look));
            Shown.Items.Insert(index, edited);
            Shown.SelectedItems?.Clear();
            Shown.SelectedItem = edited;
        }
        RefreshAvailable();
    }

    // A small window over this one: the buttons left to right, with Move and Remove, and what they show.
    private async Task OpenGroupEditor()
    {
        if (Picked() is not [var group] || !MenuItems.IsGroup(TagOf(group)) && !MenuItems.IsSplit(TagOf(group))) return;
        var split = MenuItems.IsSplit(TagOf(group));
        var buttons = new ListBox { Height = 200, SelectionMode = SelectionMode.Single };
        foreach (var key in split ? MenuItems.Choices(TagOf(group)) : MenuItems.Members(TagOf(group))) buttons.Items.Add(Entry(key));
        buttons.SelectedIndex = 0;
        var looks = new ComboBox { Width = 220, ItemsSource = new[] { "Icons and labels", "Icons only", "Labels only" } };
        looks.SelectedIndex = (MenuItems.LookOf(TagOf(group)) ?? _standardLook) switch { ButtonLook.Icons => 1, ButtonLook.Labels => 2, _ => 0 };
        Button Make(string text, Action act)
        {
            var button = new Button { Content = text, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
            button.Click += (_, _) => act();
            return button;
        }
        void Shift(int by)
        {
            if (buttons.SelectedItem is not ListBoxItem item || buttons.SelectedIndex + by is var to && (to < 0 || to >= buttons.ItemCount)) return;
            // A fresh row: the same one put back isn't drawn again in this list.
            var moved = Entry(TagOf(item));
            buttons.Items.Remove(item);
            buttons.Items.Insert(to, moved);
            buttons.SelectedItem = moved;
        }
        var editor = new Window
        {
            Title = split ? "Edit dropdown" : "Edit group", Width = 460, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background
        };
        var save = new Button { Content = "Save", Classes = { "action", "primary" } };
        var cancel = new Button { Content = "Cancel", Classes = { "action", "quiet" }, IsCancel = true };
        save.Click += (_, _) => editor.Close(true);
        cancel.Click += (_, _) => editor.Close(false);
        var side = new StackPanel { Spacing = 6, Width = 120 };
        side.Children.Add(Make("Move up", () => Shift(-1)));
        side.Children.Add(Make("Move down", () => Shift(1)));
        side.Children.Add(Make("Remove", () => { if (buttons.SelectedItem is ListBoxItem item) buttons.Items.Remove(item); }));
        var lists = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        lists.Children.Add(buttons);
        Grid.SetColumn(side, 1);
        lists.Children.Add(side);
        editor.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20), Spacing = 12, Children =
            {
                new TextBlock { Text = split ? "CHOICES; THE FIRST IS WHAT THE BUTTON DOES" : "BUTTONS, LEFT TO RIGHT", FontSize = 12, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                lists,
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, IsVisible = !split, Children =
                    { new TextBlock { Text = "Show", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, looks } },
                new TextBlock { Text = split ? "Removed choices go back to Available. To add one, pick the dropdown and the item, then Combine as dropdown."
                        : "Removed buttons go back to Available. To add one, pick the group and the item, then Group as buttons.",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.65 },
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { cancel, save } }
            }
        };
        if (!await editor.ShowDialog<bool>(this)) return;
        // Saved even when it's both, so it holds whatever the menu's standard look is.
        var look = looks.SelectedIndex switch { 1 => ButtonLook.Icons, 2 => ButtonLook.Labels, _ => ButtonLook.Both };
        EditGroup(group, buttons.Items.OfType<ListBoxItem>().Select(TagOf).ToList(), look);
    }

    private async void EditGroup_Click(object? sender, RoutedEventArgs e) => await OpenGroupEditor();
    private void Add_Click(object? sender, RoutedEventArgs e) => Add();
    private void Remove_Click(object? sender, RoutedEventArgs e) => Remove();
    private void Up_Click(object? sender, RoutedEventArgs e) => Shift(-1);
    private void Down_Click(object? sender, RoutedEventArgs e) => Shift(1);
    private void Group_Click(object? sender, RoutedEventArgs e) => GroupPicked();
    private void Ungroup_Click(object? sender, RoutedEventArgs e) => Ungroup();
    private void Split_Click(object? sender, RoutedEventArgs e) => SplitPicked();
    private void Reset_Click(object? sender, RoutedEventArgs e) => Fill(_menu ? MenuItems.DefaultKeys : ToolbarItems.DefaultKeys);
    private void Save_Click(object? sender, RoutedEventArgs e) => Close(Keys);
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
