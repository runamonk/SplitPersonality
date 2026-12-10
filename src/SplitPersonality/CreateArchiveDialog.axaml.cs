using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SplitPersonality.Core;

namespace SplitPersonality;

public partial class CreateArchiveDialog : Window
{
    public sealed record Result(string Path, ArchiveOptions Options);

    private readonly string _here = "";
    private readonly string? _other;

    public CreateArchiveDialog()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter) { e.Handled = true; Create(); }
        }, RoutingStrategies.Tunnel);
        Opened += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    internal CreateArchiveDialog(ArchiveSettings defaults, string name, string here, string? other, int count) : this()
    {
        _here = here;
        _other = other;
        WhatText.Text = count == 0 ? "An empty archive, to drop or paste files into later."
            : count == 1 ? "One item goes in." : $"{count} items go in.";
        // Files added later get the archive's password, and an empty one has none to give.
        if (count == 0)
        {
            PasswordRows.IsVisible = false;
            WhatText.Text += " It can't have a password: for a protected archive, pick the files first and use Add to archive (Alt+F5).";
        }
        NameBox.Text = name;
        FormatChoice.SelectedIndex = (int)defaults.Format;
        LevelChoice.SelectedIndex = defaults.Level switch { <= 0 => 0, <= 3 => 1, <= 6 => 2, _ => 3 };
        EncryptionChoice.SelectedIndex = (int)defaults.Encryption;
        // Full paths don't fit; show the folder name and keep the path in the tooltip.
        HereOption.Content = "This panel's folder: " + FolderName(here);
        ToolTip.SetTip(HereOption, here);
        OtherOption.Content = other == null ? "The other panel (open a folder there first)" : "The other panel's folder: " + FolderName(other);
        if (other != null)
            ToolTip.SetTip(OtherOption, other);
        OtherOption.IsEnabled = other != null;
        FormatChoice.SelectionChanged += (_, _) => Update();
        UsePassword.IsCheckedChanged += (_, _) => Update();
        Update();
    }

    private static string FolderName(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private ArchiveFormat Format =>(ArchiveFormat)Math.Max(0, FormatChoice.SelectedIndex);

    // Passwords are a zip thing; the rows fade rather than vanish so the dialog doesn't jump.
    private void Update()
    {
        ExtensionText.Text = ArchiveFormats.Extension(Format);
        var zip = Format == ArchiveFormat.Zip;
        PasswordRows.IsEnabled = zip;
        PasswordRows.Opacity = zip ? 1 : 0.4;
        PasswordFields.IsEnabled = zip && UsePassword.IsChecked == true;
        PasswordFields.Opacity = PasswordFields.IsEnabled ? 1 : 0.5;
        LevelChoice.IsEnabled = Format != ArchiveFormat.Tar;
    }

    private void Create_Click(object? sender, RoutedEventArgs e) => Create();

    private void Create()
    {
        string name;
        try { name = FolderListing.ValidateName(NameBox.Text ?? ""); }
        catch (IOException error) { Show(error.Message); return; }
        string? password = null;
        if (Format == ArchiveFormat.Zip && UsePassword.IsChecked == true)
        {
            password = PasswordBox.Text ?? "";
            if (password.Length == 0) { Show("Type a password, or untick the box."); return; }
            if (password != ConfirmBox.Text) { Show("The two passwords don't match."); return; }
        }
        var extension = ArchiveFormats.Extension(Format);
        if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name += extension;
        var folder = OtherOption.IsChecked == true && _other != null ? _other : _here;
        var level = LevelChoice.SelectedItem is ComboBoxItem { Tag: string tag } ? int.Parse(tag) : 6;
        Close(new Result(Path.Combine(folder, name), new ArchiveOptions(Format, password, (ZipEncryption)Math.Max(0, EncryptionChoice.SelectedIndex), level)));
    }

    private void Show(string error)
    {
        ErrorText.Text = error;
        ErrorText.IsVisible = true;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
