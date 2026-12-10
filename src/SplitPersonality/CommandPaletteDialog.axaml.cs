using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace SplitPersonality;

// One thing the palette can do. Hint is its key, or "Your command".
public sealed record PaletteItem(string Name, string Hint)
{
    internal Func<Task> Run { get; init; } = () => Task.CompletedTask;
}

// Ctrl+P: every command by name, so nobody has to remember the keys. Closes with the one picked.
public partial class CommandPaletteDialog : Window
{
    private readonly IReadOnlyList<PaletteItem> _all = [];

    public CommandPaletteDialog()
    {
        InitializeComponent();
        Opened += (_, _) => Query.Focus();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    internal CommandPaletteDialog(IReadOnlyList<PaletteItem> items) : this()
    {
        _all = items;
        Filter();
    }

    private void Query_Changed(object? sender, TextChangedEventArgs e) => Filter();

    // Every word typed has to be in the name. An exact name comes first, then names that start with what's typed.
    private void Filter()
    {
        if (Results == null) return;
        var term = (Query.Text ?? "").Trim();
        var words = term.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var items = _all.Where(i => words.All(w => i.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(i => i.Name.Equals(term, StringComparison.OrdinalIgnoreCase) ? 0 : i.Name.StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 1 : 2).ToList();
        Results.ItemsSource = items;
        Results.SelectedIndex = items.Count == 0 ? -1 : 0;
        EmptyMessage.IsVisible = items.Count == 0;
    }

    private void RunSelected()
    {
        if (Results.SelectedItem is PaletteItem item) Close(item);
    }

    private void Results_Tapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null) RunSelected();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Close(); }
        else if (e.Key == Key.Enter) { e.Handled = true; RunSelected(); }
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
