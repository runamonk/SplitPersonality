using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using SplitPersonality.Core;
using Location = SplitPersonality.Core.Location;

namespace SplitPersonality;

public partial class SettingsDialog : Window
{
    // Tabs other windows open straight to.
    internal const int CommandsTab = 2, QuickOpenTab = 5;

    private readonly AppSettings _settings = new();
    private readonly List<CustomCommand> _commands = [];
    private bool _loadingCommand;
    private readonly Action<AppSettings>? _apply;

    // Avalonia's runtime XAML loader needs a public parameterless constructor.
    public SettingsDialog()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        }, RoutingStrategies.Tunnel);
    }

    internal SettingsDialog(AppSettings settings, int tab = 0, string? commandId = null, Action<AppSettings>? apply = null) : this()
    {
        _settings = settings;
        _apply = apply;
        Tabs.SelectedIndex = tab;
        var startup = settings.Startup ?? new();
        RememberFolders.IsChecked = startup.RememberFolders;
        FixedFolders.IsChecked = !startup.RememberFolders;
        LeftFolder.Text = startup.LeftFolder;
        RightFolder.Text = startup.RightFolder;
        AllowMultipleCopies.IsChecked = settings.AllowMultipleCopies;
        RunAsAdministrator.IsChecked = settings.RunAsAdministrator;
        var updates = settings.Updates ?? new();
        CheckOnStartup.IsChecked = updates.CheckOnStartup;
        EveryDays.Value = updates.EveryDays;

        var display = settings.Display ?? new();
        ShowHidden.IsChecked = display.ShowHidden;
        ShowSystem.IsChecked = display.ShowSystem;
        ShowIcons.IsChecked = display.ShowIcons;
        ExactSizes.IsChecked = display.ExactSizes;
        _commands.AddRange(settings.Commands ?? []);
        _toolbar = ToolbarItems.Parse(display.Toolbar, _commands);
        _menu = MenuItems.Parse(display.Menu, _commands);
        foreach (var command in _commands) CommandList.Items.Add(new ListBoxItem { Content = command.Name, Tag = command.Id });
        CommandList.SelectionChanged += (_, _) => LoadCommand();
        CommandList.SelectedIndex = Math.Max(_commands.FindIndex(c => c.Id == commandId), _commands.Count > 0 ? 0 : -1);
        foreach (var box in new[] { CommandName, CommandLabel, CommandDescription, CommandLine }) box.TextChanged += (_, _) => StoreCommand();
        CommandHelp.Text = CustomCommands.Help;
        CommandLine.ContextFlyout = CodeMenu();
        LoadCommand();
        FoldersFirst.IsChecked = display.FoldersFirst;
        ClearFilter.IsChecked = display.ClearFilterOnFolderChange;
        AutoRefresh.IsChecked = display.AutoRefresh;
        TabsWhere.SelectedIndex = (int)display.Tabs;

        var operations = settings.Operations ?? new();
        ConfirmCopyMove.IsChecked = operations.ConfirmCopyMove;
        Conflicts.SelectedIndex = (int)operations.Conflicts;
        UseRecycleBin.IsChecked = operations.UseRecycleBin;
        ConfirmDelete.IsChecked = operations.ConfirmDelete;

        var archives = settings.Archives ?? new();
        OpenAsFolders.IsChecked = archives.OpenAsFolders;
        RememberPasswords.IsChecked = archives.RememberPasswords;
        ArchiveFormat.SelectedIndex = (int)archives.Format;
        ArchiveLevel.SelectedIndex = archives.Level switch { <= 0 => 0, <= 3 => 1, <= 6 => 2, _ => 3 };
        ArchiveEncryption.SelectedIndex = (int)archives.Encryption;

        var quick = settings.QuickOpen ?? new();
        UseEverything.IsChecked = quick.UseEverything;
        IncludeFiles.IsChecked = quick.IncludeFiles;
        MaxResults.Value = quick.MaxResults;
        Excluded.Text = string.Join(Environment.NewLine, quick.ExcludedList);
        EverythingState.Text = Everything.IsRunning
            ? "Everything is running, so this works now."
            : "Everything isn't running. It's a free download from voidtools.com; without it, quick open lists favorites, recent folders and drives.";

        var programs = settings.Programs ?? new();
        Editor.Text = programs.Editor;
        Terminal.Text = programs.Terminal;

        RememberFolders.IsCheckedChanged += (_, _) => Fade();
        CheckOnStartup.IsCheckedChanged += (_, _) => Fade();
        ShowHidden.IsCheckedChanged += (_, _) => Fade();
        Fade();
    }

    // Fade whole rows; a disabled box alone turns into a grey block next to bright labels.
    private void Fade()
    {
        void Set(Control control, bool on)
        {
            control.IsEnabled = on;
            control.Opacity = on ? 1 : 0.4;
        }
        Set(FixedRows, FixedFolders.IsChecked == true);
        Set(EveryDaysRow, CheckOnStartup.IsChecked == true);
        Set(ShowSystem, ShowHidden.IsChecked == true);
    }

    // The toolbar and menu as last customized here; saved with everything else.
    private List<string> _toolbar = [], _menu = [];

    private async void CustomizeToolbar_Click(object? sender, RoutedEventArgs e)
    {
        if (await new CustomizeDialog(false, ToolbarItems.Parse([.. _toolbar], _commands), _commands).ShowDialog<string[]?>(this) is { } keys) _toolbar = [.. keys];
    }

    private async void CustomizeMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (await new CustomizeDialog(true, MenuItems.Parse([.. _menu], _commands), _commands).ShowDialog<string[]?>(this) is { } keys) _menu = [.. keys];
    }

    private CustomCommand? Chosen =>
        CommandList.SelectedItem is ListBoxItem { Tag: string id } ? _commands.FirstOrDefault(c => c.Id == id) : null;

    private void LoadCommand()
    {
        var command = Chosen;
        _loadingCommand = true;
        CommandEditor.IsEnabled = command != null;
        CommandEditor.Opacity = command != null ? 1 : 0.4;
        CommandDelete.IsEnabled = command != null;
        CommandName.Text = command?.Name;
        CommandLabel.Text = command?.Label;
        CommandDescription.Text = command?.Description;
        CommandLine.Text = command?.Command;
        _loadingCommand = false;
    }

    // Edits go straight into the list.
    private void StoreCommand()
    {
        if (_loadingCommand || Chosen is not { } command) return;
        var changed = command with
        {
            Name = CommandName.Text?.Trim() ?? "", Label = Blank(CommandLabel.Text), Description = Blank(CommandDescription.Text),
            Command = CommandLine.Text?.Trim() ?? ""
        };
        _commands[_commands.IndexOf(command)] = changed;
        ((ListBoxItem)CommandList.SelectedItem!).Content = changed.Name;
    }

    private void CommandNew_Click(object? sender, RoutedEventArgs e)
    {
        var command = new CustomCommand(CustomCommands.NewId(), "New command", "");
        _commands.Add(command);
        var item = new ListBoxItem { Content = command.Name, Tag = command.Id };
        CommandList.Items.Add(item);
        CommandList.SelectedItem = item;
        CommandName.Focus();
        CommandName.SelectAll();
    }

    private void CommandDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (Chosen is not { } command) return;
        _commands.Remove(command);
        var index = CommandList.SelectedIndex;
        CommandList.Items.RemoveAt(index);
        CommandList.SelectedIndex = Math.Min(index, CommandList.ItemCount - 1);
    }

    // The usual Cut, Copy and Paste, then every code by group. Picking one types it in at the cursor.
    private MenuFlyout CodeMenu()
    {
        var menu = new MenuFlyout();
        MenuItem Edit(string header, string gesture, Action action, Func<bool> can)
        {
            var item = new MenuItem { Header = header, InputGesture = KeyGesture.Parse(gesture) };
            item.Click += (_, _) => action();
            menu.Opening += (_, _) => item.IsEnabled = can();
            return item;
        }
        menu.Items.Add(Edit("Cut", "Ctrl+X", CommandLine.Cut, () => CommandLine.CanCut));
        menu.Items.Add(Edit("Copy", "Ctrl+C", CommandLine.Copy, () => CommandLine.CanCopy));
        menu.Items.Add(Edit("Paste", "Ctrl+V", CommandLine.Paste, () => CommandLine.CanPaste));
        menu.Items.Add(new Separator());
        foreach (var (group, codes) in CustomCommands.Codes)
        {
            var sub = new MenuItem { Header = group };
            foreach (var (code, about) in codes)
            {
                var item = new MenuItem
                {
                    Header = new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12, Children =
                        {
                            new TextBlock { Text = code, FontFamily = CommandLine.FontFamily, MinWidth = 120 },
                            new TextBlock { Text = about, Opacity = 0.65 }
                        }
                    }
                };
                item.Click += (_, _) => InsertCode(code);
                sub.Items.Add(item);
            }
            menu.Items.Add(sub);
        }
        return menu;
    }

    private void InsertCode(string code)
    {
        var text = CommandLine.Text ?? "";
        var start = Math.Clamp(Math.Min(CommandLine.SelectionStart, CommandLine.SelectionEnd), 0, text.Length);
        var length = Math.Clamp(Math.Abs(CommandLine.SelectionEnd - CommandLine.SelectionStart), 0, text.Length - start);
        CommandLine.Text = text.Remove(start, length).Insert(start, code);
        CommandLine.CaretIndex = start + code.Length;
        CommandLine.Focus();
    }

    // Swaps the program and keeps the rest of the line.
    private async void BrowseCommand_Click(object? sender, RoutedEventArgs e)
    {
        if (Chosen is not { } command) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a program",
            FileTypeFilter = [new FilePickerFileType("Programs") { Patterns = ["*.exe", "*.cmd", "*.bat", "*.ps1"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        var (_, arguments) = MainWindow.SplitCommand(CommandLine.Text ?? "");
        CommandLine.Text = $"\"{path}\"" + (arguments.Length > 0 ? " " + arguments : "");
        if (command.Name == "New command") CommandName.Text = Path.GetFileNameWithoutExtension(path);
    }

    private async void BrowseLeft_Click(object? sender, RoutedEventArgs e) => LeftFolder.Text = await PickFolder() ?? LeftFolder.Text;
    private async void BrowseRight_Click(object? sender, RoutedEventArgs e) => RightFolder.Text = await PickFolder() ?? RightFolder.Text;

    private async Task<string?> PickFolder()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a folder" });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    private async void BrowseEditor_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose an editor",
            FileTypeFilter = [new FilePickerFileType("Programs") { Patterns = ["*.exe", "*.cmd", "*.bat"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) Editor.Text = path;
    }

    private static string[] Lines(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (Collect() is { } settings) Close(settings);
    }

    private void Apply_Click(object? sender, RoutedEventArgs e)
    {
        if (Collect() is not { } settings) return;
        ErrorText.IsVisible = false;
        _apply?.Invoke(settings);
    }

    // Everything the dialog shows, as settings. Null, with the reason shown, when something needs fixing first.
    private AppSettings? Collect()
    {
        var fixedFolders = FixedFolders.IsChecked == true;
        foreach (var folder in new[] { LeftFolder.Text, RightFolder.Text }.Select(Blank).OfType<string>())
        {
            if (!fixedFolders || Location.Parse(folder) != null) continue;
            ErrorText.Text = $"Can't find the start folder {folder}.";
            ErrorText.IsVisible = true;
            Tabs.SelectedIndex = 0;
            return null;
        }
        foreach (var command in _commands)
        {
            var problem = command.Name.Length == 0 ? "One of your commands has no name."
                : command.Command.Length == 0 ? $"The command {command.Name} has nothing to run." : null;
            if (problem == null) continue;
            ErrorText.Text = problem;
            ErrorText.IsVisible = true;
            Tabs.SelectedIndex = CommandsTab;
            CommandList.SelectedIndex = _commands.IndexOf(command);
            return null;
        }
        // Store null for the default list, so better defaults in later versions still reach everyone.
        var excluded = Lines(Excluded.Text);
        var level = ArchiveLevel.SelectedItem is ComboBoxItem { Tag: string tag } ? int.Parse(tag) : 6;
        // Null for the standard toolbar, so a better standard in a later version reaches everyone who never changed it.
        // Deleted commands drop out here.
        var toolbar = ToolbarItems.Parse([.. _toolbar], _commands).ToArray();
        var menu = MenuItems.Parse([.. _menu], _commands).ToArray();
        return _settings with
        {
            Startup = new StartupSettings(!fixedFolders, Blank(LeftFolder.Text), Blank(RightFolder.Text)),
            AllowMultipleCopies = AllowMultipleCopies.IsChecked == true,
            RunAsAdministrator = RunAsAdministrator.IsChecked == true,
            Updates = (_settings.Updates ?? new()) with { CheckOnStartup = CheckOnStartup.IsChecked == true, EveryDays = (int)(EveryDays.Value ?? 0) },
            Display = new DisplaySettings(ShowHidden.IsChecked == true, ShowSystem.IsChecked == true, FoldersFirst.IsChecked == true,
                ShowIcons.IsChecked == true, ExactSizes.IsChecked == true, ClearFilter.IsChecked == true,
                AutoRefresh.IsChecked == true, toolbar.SequenceEqual(ToolbarItems.DefaultKeys) ? null : toolbar,
                menu.SequenceEqual(MenuItems.DefaultKeys) ? null : menu, (TabPlacement)Math.Max(0, TabsWhere.SelectedIndex)),
            Operations = new OperationSettings(ConfirmDelete.IsChecked == true, UseRecycleBin.IsChecked == true, ConfirmCopyMove.IsChecked == true,
                (ConflictMode)Math.Max(0, Conflicts.SelectedIndex)),
            Archives = new ArchiveSettings(OpenAsFolders.IsChecked == true, (Core.ArchiveFormat)Math.Max(0, ArchiveFormat.SelectedIndex), level,
                (ZipEncryption)Math.Max(0, ArchiveEncryption.SelectedIndex), RememberPasswords.IsChecked == true),
            QuickOpen = new QuickOpenSettings(UseEverything.IsChecked == true, IncludeFiles.IsChecked == true, (int)(MaxResults.Value ?? 50),
                excluded.SequenceEqual(QuickOpenSearch.DefaultExcluded) ? null : excluded),
            Programs = new ProgramSettings(Blank(Editor.Text), Blank(Terminal.Text)),
            Commands = _commands.Count == 0 ? null : _commands.ToArray()
        };
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
