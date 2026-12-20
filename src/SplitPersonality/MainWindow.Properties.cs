using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using SplitPersonality.Core;

namespace SplitPersonality;

// SP's own Properties: dates, attributes, a shortcut's details and a program's version and run-as-admin,
// with a button for Windows' own window when you need the rest.
public partial class MainWindow
{
    private const string DateFormat = "yyyy-MM-dd HH:mm:ss";

    // What Properties is about: the picked items, the folder on blank space, or the archive you're in.
    private List<string> PropertiesPaths(FilePanel panel)
    {
        if (panel.Location.Kind == LocationKind.Device) return [];
        if (panel.Location.Kind == LocationKind.Archive)
            return panel.Current == null && panel.Location.ArchivePath is { } archive ? [archive] : [];
        var picked = panel.SelectedEntries.Where(e => !Devices.IsDevicePath(e.Path)).Select(e => e.Path).ToList();
        if (picked.Count == 0 && panel.Location.Kind == LocationKind.Folder) picked.Add(panel.Location.Path);
        return picked.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
    }

    private async Task ShowProperties()
    {
        var panel = _active;
        var paths = PropertiesPaths(panel);
        if (paths.Count == 0) return;
        if (await ShowPropertiesDialog(paths))
        {
            foreach (var folder in paths.Select(Path.GetDirectoryName).OfType<string>().Distinct(PathRules.Comparer)) await RefreshShowing(folder);
            if (panel.Location.Kind == LocationKind.Search) await panel.Refresh();
        }
    }

    private void ShowWindowsProperties()
    {
        var paths = PropertiesPaths(_active);
        if (paths.Count > 0) ShowWindowsProperties(paths[0]);
    }

    private void ShowWindowsProperties(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        var info = new ShellExecuteInfo
        {
            Size = System.Runtime.InteropServices.Marshal.SizeOf<ShellExecuteInfo>(), Mask = 0x0000000C /* SEE_MASK_INVOKEIDLIST */,
            Verb = "properties", File = path, Show = 1
        };
        if (!ShellExecuteExW(ref info)) ShowNotice($"Can't show the properties of {Path.GetFileName(path)}.");
    }

    // True when something was changed.
    internal async Task<bool> ShowPropertiesDialog(IReadOnlyList<string> paths)
    {
        var single = paths.Count == 1 ? paths[0] : null;
        if (single != null && IsDriveRoot(single)) return await ShowDrivePropertiesDialog(single);
        var name = single != null ? (Path.GetFileName(Path.TrimEndingDirectorySeparator(single)) is { Length: > 0 } n ? n : single) : $"{paths.Count} items";
        var dialog = Dialog(name + " properties");
        dialog.Width = 540;
        using var counting = new CancellationTokenSource();
        dialog.Closed += (_, _) => counting.Cancel();

        var rows = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowSpacing = 8, ColumnSpacing = 12 };
        void Row(string label, Control value)
        {
            var row = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var text = new TextBlock { Text = label, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(text, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            rows.Children.Add(text);
            rows.Children.Add(value);
        }
        static TextBlock Plain(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        static Control Section(string title, Control body) => new StackPanel { Spacing = 10, Children =
        {
            new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) }, body
        }};

        // Header: icon, name, what it is.
        var folders = paths.Count(Directory.Exists);
        var kind = single == null ? (folders == 0 ? $"{paths.Count} files" : folders == paths.Count ? $"{paths.Count} folders" : $"{paths.Count - folders} files, {folders} folders")
            : Directory.Exists(single) ? (Path.GetPathRoot(single) == single ? "Drive" : "Folder")
            : Path.GetExtension(single) is { Length: > 1 } ext ? ext[1..].ToUpperInvariant() + " file" : "File";
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        if (ShellIcons.Get(paths[0], 48) is { } icon) header.Children.Add(new Image { Source = icon, Width = 48, Height = 48 });
        header.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children =
        {
            new TextBlock { Text = name, FontSize = 20, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 },
            new TextBlock { Text = kind, Opacity = 0.65 }
        }});

        // General.
        var places = paths.Select(p => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)) ?? "").Distinct(PathRules.Comparer).ToList();
        if (places is [{ Length: > 0 } place]) Row("Location", Plain(place) );
        var size = Plain("");
        Row("Size", size);
        var fileBytes = paths.Where(File.Exists).Sum(p => { try { return new FileInfo(p).Length; } catch (IOException) { return 0L; } });
        void ShowSize(long bytes, bool done) => size.Text = (done ? "" : "Counting… ") + $"{SizeText.Short(bytes)} ({SizeText.Exact(bytes)} bytes)";
        var folderPaths = paths.Where(Directory.Exists).ToList();
        ShowSize(fileBytes, folderPaths.Count == 0);
        if (folderPaths.Count > 0)
        {
            var token = counting.Token;
            _ = Task.Run(() =>
            {
                long done = 0;
                foreach (var folder in folderPaths)
                {
                    var before = done;
                    var measured = FolderSize.Measure(folder, token, now => Dispatcher.UIThread.Post(() => { if (!token.IsCancellationRequested) ShowSize(fileBytes + before + now, false); }));
                    if (measured == null) return;
                    done += measured.Value;
                }
                Dispatcher.UIThread.Post(() => { if (!token.IsCancellationRequested) ShowSize(fileBytes + done, true); });
            }, token);
        }

        // Dates: one box each, blank when the items differ. Only boxes you change are applied.
        static DateTime Get(string path, int which) => Directory.Exists(path)
            ? which switch { 0 => Directory.GetCreationTime(path), 1 => Directory.GetLastWriteTime(path), _ => Directory.GetLastAccessTime(path) }
            : which switch { 0 => File.GetCreationTime(path), 1 => File.GetLastWriteTime(path), _ => File.GetLastAccessTime(path) };
        var dateBoxes = new TextBox[3];
        var dateStart = new string[3];
        string[] dateNames = ["Created", "Modified", "Accessed"];
        for (var which = 0; which < 3; which++)
        {
            var values = paths.Select(p => Get(p, which).ToString(DateFormat, CultureInfo.InvariantCulture)).Distinct().ToList();
            dateStart[which] = values.Count == 1 ? values[0] : "";
            var box = new TextBox { Text = dateStart[which], PlaceholderText = values.Count == 1 ? DateFormat : "Different on each" };
            var now = new Button { Content = "Now", Classes = { "action", "quiet" }, VerticalAlignment = VerticalAlignment.Center };
            now.Click += (_, _) => box.Text = DateTime.Now.ToString(DateFormat, CultureInfo.InvariantCulture);
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            Grid.SetColumn(now, 1);
            line.Children.Add(box);
            line.Children.Add(now);
            dateBoxes[which] = box;
            Row(dateNames[which], line);
        }

        // Attributes: three-state when the items disagree.
        (string Label, FileAttributes Flag)[] flags = [("Read-only", FileAttributes.ReadOnly), ("Hidden", FileAttributes.Hidden), ("System", FileAttributes.System), ("Archive", FileAttributes.Archive)];
        var attributes = paths.Select(p => { try { return File.GetAttributes(p); } catch (IOException) { return (FileAttributes)0; } }).ToList();
        var flagBoxes = new List<(CheckBox Box, FileAttributes Flag, bool? Start)>();
        var flagRow = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (label, flag) in flags)
        {
            var set = attributes.Count(a => a.HasFlag(flag));
            bool? start = set == 0 ? false : set == attributes.Count ? true : null;
            var box = new CheckBox { Content = label, IsThreeState = start == null, IsChecked = start, Margin = new Thickness(0, 0, 16, 0) };
            flagBoxes.Add((box, flag, start));
            flagRow.Children.Add(box);
        }
        Row("Attributes", flagRow);

        var body = new StackPanel { Spacing = 12, Children = { header, rows } };

        // A shortcut: everything it holds.
        Shortcuts.Info? link = null;
        TextBox? target = null, arguments = null, startIn = null, comment = null;
        ComboBox? show = null;
        CheckBox? linkAdmin = null;
        (string File, int Index) linkIcon = ("", 0);
        if (single != null && File.Exists(single) && single.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            try { link = Shortcuts.Read(single); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                body.Children.Add(Section("Shortcut", Plain("Couldn't read this shortcut: " + e.Message)));
            }
            if (link != null)
            {
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowSpacing = 8, ColumnSpacing = 12 };
                void LinkRow(string label, Control value)
                {
                    var row = grid.RowDefinitions.Count;
                    grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    var text = new TextBlock { Text = label, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetRow(text, row);
                    Grid.SetRow(value, row);
                    Grid.SetColumn(value, 1);
                    grid.Children.Add(text);
                    grid.Children.Add(value);
                }
                target = new TextBox { Text = link.Target };
                arguments = new TextBox { Text = link.Arguments, PlaceholderText = "Switches passed to the target" };
                startIn = new TextBox { Text = link.StartIn };
                show = new ComboBox { ItemsSource = new[] { "Normal window", "Minimized", "Maximized" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                    SelectedIndex = link.Show switch { 7 => 1, 3 => 2, _ => 0 } };
                comment = new TextBox { Text = link.Comment };
                linkAdmin = new CheckBox { Content = "Run as administrator", IsChecked = link.RunAsAdmin };
                linkIcon = (link.IconFile, link.IconIndex);
                var iconImage = new Image { Width = 32, Height = 32 };
                void ShowIcon() => iconImage.Source = linkIcon.File.Length > 0 ? ShellIcons.FromResource(Environment.ExpandEnvironmentVariables(linkIcon.File), linkIcon.Index, 32)
                    : ShellIcons.Get(single, 32);
                ShowIcon();
                var change = new Button { Content = "Change…", Classes = { "action", "quiet" }, VerticalAlignment = VerticalAlignment.Center };
                change.Click += async (_, _) =>
                {
                    var start = linkIcon.File.Length > 0 ? Environment.ExpandEnvironmentVariables(linkIcon.File)
                        : File.Exists(target.Text) ? target.Text! : Path.Combine(Environment.SystemDirectory, "shell32.dll");
                    if (await new IconPickerDialog(start, linkIcon.File.Length > 0 ? linkIcon.Index : 0).ShowDialog<(string File, int Index)?>(dialog) is { } picked)
                    {
                        linkIcon = picked;
                        ShowIcon();
                    }
                };
                LinkRow("Target", target);
                LinkRow("Arguments", arguments);
                LinkRow("Start in", startIn);
                LinkRow("Run", show);
                LinkRow("Comment", comment);
                LinkRow("Icon", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { iconImage, change } });
                LinkRow("", linkAdmin);
                body.Children.Add(Section("Shortcut", grid));
            }
        }

        // A program: what it says about itself, and Explorer's run-as-admin setting.
        CheckBox? programAdmin = null;
        if (single != null && File.Exists(single) && Path.GetExtension(single).ToLowerInvariant() is ".exe" or ".dll")
        {
            var version = FileVersionInfo.GetVersionInfo(single);
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowSpacing = 8, ColumnSpacing = 12 };
            void Fact(string label, string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var row = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var text = new TextBlock { Text = label, Opacity = 0.65 };
                var shown = new SelectableTextBlock { Text = value.Trim(), TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(text, row);
                Grid.SetRow(shown, row);
                Grid.SetColumn(shown, 1);
                grid.Children.Add(text);
                grid.Children.Add(shown);
            }
            Fact("Description", version.FileDescription);
            Fact("Company", version.CompanyName);
            Fact("Product", version.ProductName);
            Fact("File version", version.FileVersion);
            Fact("Product version", version.ProductVersion);
            Fact("Copyright", version.LegalCopyright);
            var section = new StackPanel { Spacing = 8 };
            if (grid.RowDefinitions.Count > 0) section.Children.Add(grid);
            else section.Children.Add(Plain("It doesn't say anything about itself."));
            if (single.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                programAdmin = new CheckBox { Content = "Always run this program as administrator (for you)", IsChecked = RunAsAdmin.Get(single) };
                section.Children.Add(programAdmin);
            }
            body.Children.Add(Section("Program", section));
        }

        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        error.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("AppErrorBrush"));
        body.Children.Add(error);

        var windows = new Button { Content = "Windows properties…", Classes = { "action", "quiet" } };
        windows.Click += (_, _) => ShowWindowsProperties(paths[0]);
        var ok = new Button { Content = "OK", Classes = { "action", "primary" } };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "action", "quiet" } };
        var changed = false;
        cancel.Click += (_, _) => dialog.Close(changed);
        ok.Click += (_, _) =>
        {
            var problems = new List<string>();
            // Read every changed date first, so a typo changes nothing.
            var dates = new DateTime?[3];
            for (var which = 0; which < 3; which++)
            {
                var text = (dateBoxes[which].Text ?? "").Trim();
                if (text == dateStart[which] || text.Length == 0) continue;
                if (DateTime.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var exact)
                    || DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out exact)) dates[which] = exact;
                else problems.Add($"{dateNames[which]} isn't a date. Use {DateFormat}.");
            }
            if (problems.Count > 0) { error.Text = string.Join("\n", problems); error.IsVisible = true; return; }

            if (link != null && single != null)
            {
                var (newTarget, newArguments) = SplitTarget(target!.Text ?? "", arguments!.Text ?? "");
                var edited = link with
                {
                    Target = newTarget, Arguments = newArguments, StartIn = startIn!.Text ?? "", Comment = comment!.Text ?? "",
                    Show = show!.SelectedIndex switch { 1 => 7, 2 => 3, _ => 1 }, IconFile = linkIcon.File, IconIndex = linkIcon.Index,
                    RunAsAdmin = linkAdmin!.IsChecked == true
                };
                if (edited != link)
                {
                    // Saved first: saving changes its dates, and Read-only would stop it.
                    try
                    {
                        var attributesWere = File.GetAttributes(single);
                        if (attributesWere.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(single, attributesWere & ~FileAttributes.ReadOnly);
                        try { Shortcuts.Write(single, edited); }
                        finally { File.SetAttributes(single, attributesWere); }
                        link = edited;
                        changed = true;
                    }
                    // Windows turns down a target it can't make sense of with ArgumentException.
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
                    {
                        problems.Add("Couldn't save the shortcut: " + (e is ArgumentException ? "Windows won't take that target." : e.Message));
                    }
                }
            }

            var timesBefore = new List<(string Path, DateTime Time, UndoTime Which)>();
            foreach (var path in paths)
            {
                var folder = Directory.Exists(path);
                try
                {
                    // Read-only would stop the dates changing, so attributes go last.
                    var was = File.GetAttributes(path);
                    if (was.HasFlag(FileAttributes.ReadOnly) && dates.Any(d => d != null)) File.SetAttributes(path, was & ~FileAttributes.ReadOnly);
                    try
                    {
                        // Accessed last, since setting the others can count as an access.
                        foreach (var which in new[] { 0, 1, 2 })
                        {
                            if (dates[which] is not { } date) continue;
                            var before = Get(path, which);
                            switch (which)
                            {
                                case 0: if (folder) Directory.SetCreationTime(path, date); else File.SetCreationTime(path, date); break;
                                case 1: if (folder) Directory.SetLastWriteTime(path, date); else File.SetLastWriteTime(path, date); break;
                                default: if (folder) Directory.SetLastAccessTime(path, date); else File.SetLastAccessTime(path, date); break;
                            }
                            timesBefore.Add((path, before, (UndoTime)which));
                        }
                    }
                    finally { if (File.GetAttributes(path) != was) File.SetAttributes(path, was); }
                    var now = was;
                    foreach (var (box, flag, start) in flagBoxes)
                    {
                        if (box.IsChecked == start || box.IsChecked == null) continue;
                        now = box.IsChecked == true ? now | flag : now & ~flag;
                    }
                    if (now != was) File.SetAttributes(path, now);
                    changed |= now != was || dates.Any(d => d != null);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    problems.Add($"{Path.GetFileName(path)}: {e.Message}");
                }
            }
            var dated = timesBefore.Select(t => t.Path).Distinct(PathRules.Comparer).ToList();
            if (dated.Count > 0)
                RememberUndo(new UndoStep(dated.Count == 1 ? $"Change the dates of {Path.GetFileName(dated[0])}" : $"Change the dates of {dated.Count} items", Times: timesBefore));

            if (programAdmin != null && single != null && programAdmin.IsChecked != RunAsAdmin.Get(single))
            {
                try { RunAsAdmin.Set(single, programAdmin.IsChecked == true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    problems.Add("Couldn't change run as administrator: " + e.Message);
                }
            }

            if (problems.Count > 0) { error.Text = string.Join("\n", problems); error.IsVisible = true; return; }
            dialog.Close(changed);
        };

        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancel, ok } };
        Grid.SetColumn(right, 2);
        buttons.Children.Add(windows);
        buttons.Children.Add(right);
        body.Children.Add(buttons);

        dialog.Content = new ScrollViewer
        {
            MaxHeight = 760, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new Border { [!MarginProperty] = new DynamicResourceExtension("AppDialogMargin"), Child = body }
        };
        dialog.Opened += (_, _) => ok.Focus();
        return await ShowOwnedDialogAsync<bool>(dialog);
    }

    // Explorer takes a whole command line in Target, so this does too: the program stays,
    // the rest goes in front of the arguments. A bare name like cmd.exe is found on PATH.
    internal static (string Target, string Arguments) SplitTarget(string target, string arguments)
    {
        static bool There(string path)
        {
            var full = Environment.ExpandEnvironmentVariables(path);
            return File.Exists(full) || Directory.Exists(full);
        }
        var text = target.Trim();
        if (text.Length == 0 || There(text)) return (target, arguments);
        string program, rest;
        if (text.StartsWith('"') && text.IndexOf('"', 1) is var close and > 0)
            (program, rest) = (text[1..close], text[(close + 1)..]);
        else
        {
            // Longest start that names something, so C:\Program Files\x.exe -a splits after x.exe.
            var cut = -1;
            for (var i = text.LastIndexOf(' '); i > 0 && cut < 0; i = text.LastIndexOf(' ', i - 1))
                if (There(text[..i])) cut = i;
            if (cut < 0) cut = text.IndexOf(' ') is var space and >= 0 ? space : text.Length;
            (program, rest) = (text[..cut], text[cut..]);
        }
        if (!There(program) && Path.GetFileName(program) == program)
            program = FindOnPath(program) ?? (Path.HasExtension(program) ? null : FindOnPath(program + ".exe")) ?? program;
        rest = rest.Trim();
        return (program, rest.Length == 0 ? arguments : arguments.Length == 0 ? rest : rest + " " + arguments);
    }
}
