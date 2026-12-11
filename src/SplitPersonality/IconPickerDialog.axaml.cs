using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace SplitPersonality;

// Shows the icons in an exe or dll to pick one, or browses to another file. Closes with the file and the icon's
// number, or nothing when cancelled. A picture or .ico closes it straight away: there's only the one icon.
public partial class IconPickerDialog : Window
{
    private string? _file;

    public IconPickerDialog()
    {
        InitializeComponent();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        List.SelectionChanged += (_, _) => OkButton.IsEnabled = List.SelectedItem != null;
        List.DoubleTapped += (_, _) => { if (List.SelectedItem != null) Ok(); };
    }

    internal IconPickerDialog(string? file, int index) : this() => Fill(file, index);

    private void Fill(string? file, int index)
    {
        _file = file;
        FileText.Text = file ?? "Browse to a program, a dll, an .ico or a picture";
        List.Items.Clear();
        var count = file == null ? 0 : Math.Min(ShellIcons.CountResources(file), 1000);
        for (var i = 0; i < count; i++)
        {
            var icon = ShellIcons.FromResource(file!, i, 32);
            if (icon == null) continue;
            List.Items.Add(new ListBoxItem
            {
                Tag = i, Padding = new Avalonia.Thickness(6),
                Content = new Image { Source = icon, Width = 32, Height = 32 }
            });
        }
        EmptyText.IsVisible = file != null && List.ItemCount == 0;
        List.SelectedItem = List.Items.OfType<ListBoxItem>().FirstOrDefault(i => (int)i.Tag! == index)
            ?? List.Items.OfType<ListBoxItem>().FirstOrDefault();
        OkButton.IsEnabled = List.SelectedItem != null;
    }

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose an icon file",
            FileTypeFilter =
            [
                new FilePickerFileType("Icons and pictures")
                    { Patterns = [.. CommandIcons.Resources.Concat(CommandIcons.Pictures).Select(e => "*" + e)] },
                new FilePickerFileType("All files") { Patterns = ["*"] }
            ]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        if (CommandIcons.IsCopyable(path)) Close((path, 0));
        else Fill(path, 0);
    }

    private void Ok_Click(object? sender, RoutedEventArgs e) => Ok();

    private void Ok()
    {
        if (_file != null && List.SelectedItem is ListBoxItem { Tag: int index }) Close((_file, index));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
