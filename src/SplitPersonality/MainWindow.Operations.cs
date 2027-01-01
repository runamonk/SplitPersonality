using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SplitPersonality.Core;
using Location = SplitPersonality.Core.Location;

namespace SplitPersonality;

public partial class MainWindow
{
    // A job's strip above the bottom bar, with its own Cancel button.
    private sealed class Job(CancellationTokenSource cancel)
    {
        public void Cancel() => cancel.Cancel();
    }

    private readonly List<Job> _jobs = [];
    // Archive passwords for this run only; never written anywhere.
    private readonly Dictionary<string, string> _passwords = new(PathRules.Comparer);
    // Each archive read so far, with the password that opened it.
    private readonly Dictionary<string, (DateTime Modified, long Length, ArchiveIndex Index, string? Password)> _archives = new(PathRules.Comparer);
    private static readonly string OpenedFolder = Path.Combine(Path.GetTempPath(), "SplitPersonality", "opened", Environment.ProcessId.ToString());
    // Files copied out of an archive with Ctrl+C. Kept after SP closes, so they can still be pasted; the next copy replaces them.
    private static readonly string ClipboardFolder = Path.Combine(Path.GetTempPath(), "SplitPersonality", "clipboard");
    private static readonly DataFormat<byte[]> DropEffect = DataFormat.CreateBytesPlatformFormat("Preferred DropEffect");

    private OperationSettings Operations => _settings.Operations ?? new();

    // Runs work on a worker thread with a progress strip. False when it was cancelled or failed.
    private async Task<bool> RunJob(string title, Action<Operation> work)
    {
        var cancel = new CancellationTokenSource();
        var job = new Job(cancel);
        // Each part has its own slot, so a number changing width doesn't shove the rest of the line about.
        TextBlock Part(string text = "") => new() { Text = text, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var label = Part(title + "…");
        label.MaxWidth = 360;
        var count = Part();
        count.TextAlignment = TextAlignment.Right;
        var speed = Part();
        var current = Part();
        current.Opacity = 0.6;
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*"), ColumnSpacing = 14, Children = { label, count, speed, current } };
        Grid.SetColumn(count, 1);
        Grid.SetColumn(speed, 2);
        Grid.SetColumn(current, 3);
        // Even-width digits, so the numbers don't wiggle as they tick over.
        Avalonia.Controls.Documents.TextElement.SetFontFeatures(line, new FontFeatureCollection { FontFeature.Parse("tnum") });
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 4, MinHeight = 4, IsIndeterminate = true };
        bar.Bind(ProgressBar.ForegroundProperty, new DynamicResourceExtension("AppAccentBrush"));
        var stop = new Button { Content = "Cancel", Classes = { "quiet" }, FontSize = 12, Padding = new Thickness(10, 3) };
        stop.Click += (_, _) => cancel.Cancel();
        var pause = new Button { Content = "Pause", Classes = { "quiet" }, FontSize = 12, Padding = new Thickness(10, 3) };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 12, Margin = new Thickness(0, 2) };
        row.Children.Add(line);
        Grid.SetColumn(pause, 1);
        row.Children.Add(pause);
        Grid.SetColumn(stop, 2);
        row.Children.Add(stop);
        var strip = new Border { Padding = new Thickness(14, 0), BorderThickness = new Thickness(0, 1, 0, 0), Child = new StackPanel { Children = { row, bar } } };
        strip.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("AppLineBrush"));
        Jobs.Children.Add(strip);
        _jobs.Add(job);

        var rate = new TransferRate();
        long rateShown = 0;
        double? speedNow = null;
        OperationProgress? latest = null;
        var paused = false;
        // A slot only grows during a job, so what's after it stays put.
        void Show(TextBlock part, string text)
        {
            part.Text = text;
            part.Measure(Size.Infinity);
            part.MinWidth = Math.Max(part.MinWidth, part.DesiredSize.Width);
        }
        var progress = new Progress<OperationProgress>(p =>
        {
            speedNow = rate.Add(Environment.TickCount64, p.Copied);
            latest = p;
        });
        // Small files come by the hundred a second; the newest is shown a few times a second, which is all anyone can read.
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        refresh.Tick += (_, _) =>
        {
            if (latest is not { } p || paused) return;
            latest = null;
            var now = Environment.TickCount64;
            label.Text = title;
            if (count.MinWidth == 0 && p.FilesTotal > 0) Show(count, $"{p.FilesTotal} of {p.FilesTotal}"); // room for the widest it gets
            if (speed.MinWidth == 0 && p.BytesTotal > 0) { Show(speed, "888 MB/s  ·  88 s left"); speed.Text = ""; } // and for the speed to come
            Show(count, p.FilesTotal > 0 ? $"{Math.Min(p.FilesDone + 1, p.FilesTotal)} of {p.FilesTotal}" : "");
            if (now - rateShown >= 1000)
            {
                rateShown = now;
                Show(speed, speedNow is { } r ? TransferRate.Text(r, p.BytesDone, p.BytesTotal) : "");
            }
            current.Text = p.Current;
            var fraction = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.FilesTotal > 0 ? (double)p.FilesDone / p.FilesTotal : -1;
            bar.IsIndeterminate = fraction < 0;
            if (fraction >= 0) bar.Value = fraction * 100;
        };
        refresh.Start();
        var op = new Operation(Operations.Conflicts, AskConflict, progress, cancel.Token) { CollectFailures = true };
        // Holds the job at its next piece; the strip says so, since no progress comes while it waits.
        pause.Click += (_, _) =>
        {
            if (op.IsPaused)
            {
                op.Resume();
                paused = false;
                pause.Content = "Pause";
                speed.Text = "";
            }
            else
            {
                op.Pause();
                paused = true;
                pause.Content = "Resume";
                speed.Text = "paused";
            }
        };
        List<FailedItem> failed;
        try
        {
            await Task.Run(() => work(op), CancellationToken.None);
            StatusText.Text = title + ": done" + (op.Skipped > 0 ? $", {op.Skipped} skipped" : "")
                + (op.Failures.Count > 0 ? $", {op.Failures.Count} couldn't be done" : "");
            if (op.Failures.Count == 0) return true;
            failed = op.Failures.ToList();
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = title + ": cancelled";
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ShowNotice($"{title} stopped: {e.Message}");
            return false;
        }
        finally
        {
            refresh.Stop();
            Jobs.Children.Remove(strip);
            _jobs.Remove(job);
        }
        // A job that couldn't do some of it lists just those, to try again the ones still checked.
        if (!_closed && await ShowFailures(title, failed) is { Count: > 0 } chosen)
            await RunJob($"Trying again: {Describe(chosen.Select(f => f.Source).ToList())}", again => FileOperations.Retry(chosen, again));
        return true;
    }

    // What a job couldn't do, one line each with why, checked to be tried again. The ones still checked, or null.
    private async Task<List<FailedItem>?> ShowFailures(string title, IReadOnlyList<FailedItem> failed)
    {
        var dialog = Dialog("Some couldn't be done");
        dialog.Width = 640;
        dialog.Height = Math.Min(560, 230 + failed.Count * 30);
        dialog.MinWidth = 420;
        dialog.MinHeight = 260;
        dialog.CanResize = true;
        var retry = new Button { Classes = { "action", "primary" } };
        var boxes = new List<CheckBox>();
        var rows = new StackPanel { Spacing = 2 };
        var all = new CheckBox { Content = "All", IsChecked = true };
        void Count()
        {
            var n = boxes.Count(b => b.IsChecked == true);
            retry.Content = n == failed.Count ? "Retry all" : $"Retry {n}";
            retry.IsEnabled = n > 0;
            all.IsChecked = n == failed.Count ? true : n == 0 ? false : null;
        }
        foreach (var item in failed)
        {
            var why = item.Step == FailedStep.RemoveOriginal ? $"Copied, original left ({item.Why})" : item.Why;
            var box = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
            box.IsCheckedChanged += (_, _) => Count();
            boxes.Add(box);
            var line = new Grid { ColumnDefinitions = new("Auto,2*,3*"), Background = Brushes.Transparent };
            line.Children.Add(box);
            var name = new TextBlock { Text = Path.GetFileName(item.Source), FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            Grid.SetColumn(name, 1);
            line.Children.Add(name);
            var reason = new TextBlock { Text = why, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(reason, 2);
            line.Children.Add(reason);
            ToolTip.SetTip(line, $"{item.Source}\n{why}");
            // A click anywhere on the line ticks it.
            line.PointerReleased += (_, e) => { if (e.Source is not CheckBox) box.IsChecked = box.IsChecked != true; };
            rows.Children.Add(line);
        }
        all.IsCheckedChanged += (_, _) =>
        {
            if (all.IsChecked == null) return;
            foreach (var box in boxes) box.IsChecked = all.IsChecked;
        };
        Count();
        retry.Click += (_, _) => dialog.Close(true);
        var close = new Button { Content = "Close", Classes = { "action", "quiet" }, IsCancel = true };
        close.Click += (_, _) => dialog.Close(false);
        var top = new StackPanel { Spacing = 10, Children =
        {
            new TextBlock { Text = "Some couldn't be done", FontSize = 23, FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = $"{title}: {(failed.Count == 1 ? "1 didn't go" : $"{failed.Count} didn't go")}. Uncheck any to leave alone.", TextWrapping = TextWrapping.Wrap },
            all
        }};
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0), Children = { close, retry } };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        dialog.Content = new DockPanel { [!MarginProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppDialogMargin"), Children =
        {
            top, buttons, new ScrollViewer { Margin = new Thickness(0, 6, 0, 0), Content = rows }
        }};
        dialog.Opened += (_, _) => retry.Focus();
        if (await ShowOwnedDialogAsync<bool?>(dialog) != true) return null;
        return failed.Where((_, i) => boxes[i].IsChecked == true).ToList();
    }

    // Called on the worker thread; waits there while the window asks.
    private ConflictAnswer AskConflict(ConflictInfo conflict)
    {
        if (_closed) return new ConflictAnswer(ConflictChoice.Cancel);
        return Dispatcher.UIThread.InvokeAsync(() => ShowConflict(conflict)).GetAwaiter().GetResult();
    }

    private async Task<ConflictAnswer> ShowConflict(ConflictInfo conflict)
    {
        var dialog = Dialog("Already there");
        dialog.Width = 520;
        string Describe(long? size, DateTime? modified, DateTime? other)
        {
            var parts = new List<string>();
            if (size is { } s) parts.Add(SizeText.Short(s));
            if (modified is { } m) parts.Add(m.ToString("g") + (other is { } o && m > o ? " (newer)" : other is { } o2 && m < o2 ? " (older)" : ""));
            return string.Join(", ", parts);
        }
        var forAll = new CheckBox { Content = "Do the same for the rest" };
        ConflictAnswer Answer(ConflictChoice choice) => new(choice, forAll.IsChecked == true);
        Button Choice(string text, ConflictChoice choice, bool primary = false)
        {
            var button = new Button { Content = text, Classes = { "action" } };
            if (primary) button.Classes.Add("primary");
            button.Click += (_, _) => dialog.Close(Answer(choice));
            return button;
        }
        var replace = Choice("Replace", ConflictChoice.Overwrite, primary: true);
        dialog.Content = new StackPanel { [!MarginProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppDialogMargin"), Spacing = 14, Children =
        {
            new TextBlock { Text = "Already there", FontSize = 23, FontWeight = FontWeight.SemiBold },
            new TextBlock { Text = $"{Path.GetFileName(conflict.Target)} is already in {Path.GetDirectoryName(conflict.Target)}.", TextWrapping = TextWrapping.Wrap },
            new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnSpacing = 12, RowSpacing = 6,
                Children =
                {
                    new TextBlock { Text = "New one", Opacity = 0.65 },
                    Cell(new TextBlock { Text = Describe(conflict.SourceSize, conflict.SourceModified, conflict.TargetModified) }, 0, 1),
                    Cell(new TextBlock { Text = "One there now", Opacity = 0.65 }, 1, 0),
                    Cell(new TextBlock { Text = Describe(conflict.TargetSize, conflict.TargetModified, conflict.SourceModified) }, 1, 1),
                }
            },
            forAll,
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children =
            {
                Choice("Stop", ConflictChoice.Cancel), Choice("Skip", ConflictChoice.Skip), Choice("Keep both", ConflictChoice.KeepBoth), replace
            }}
        }};
        dialog.Opened += (_, _) => replace.Focus();
        // Escape stops the job, the same as Stop.
        return await ShowOwnedDialogAsync<ConflictAnswer?>(dialog) ?? new ConflictAnswer(ConflictChoice.Cancel);
    }

    private static Control Cell(Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        return control;
    }

    private static string Describe(IReadOnlyCollection<string> paths) =>
        paths.Count == 1 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(paths.First())) : $"{paths.Count} items";

    // Copy or move on disk, from anywhere (the other panel, a drop, the clipboard) into a folder.
    // MadeFolder is a folder made just for this, which Undo takes away again once it's empty.
    internal async Task Transfer(IReadOnlyList<string> sources, string destination, bool move, bool confirm = true, string? newName = null, string? madeFolder = null)
    {
        var verb = move ? "Move" : "Copy";
        if (confirm && Operations.ConfirmCopyMove)
        {
            var chosen = await Prompt($"{verb} {Describe(sources)}", "To this folder:", destination, verb,
                text => Directory.Exists(text.Trim().Trim('"')) ? null : "That folder isn't there. Pick a folder that exists.");
            if (chosen == null) return;
            destination = PathRules.Normalize(chosen);
        }
        var denied = false;
        var links = false;
        // Where each one lands, and whether something was there already: only what's new can be undone.
        var targets = sources.Select(s => Path.Combine(destination, newName ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(s)))).ToList();
        var already = await Task.Run(() => targets.Select(t => File.Exists(t) || Directory.Exists(t)).ToList());
        var done = await RunJob($"{(move ? "Moving" : "Copying")} {Describe(sources)}", op =>
        {
            // Caught here, not left to the job, so a debugger doesn't stop on it.
            try
            {
                if (move) FileOperations.Move(sources, destination, op, newName);
                else FileOperations.Copy(sources, destination, op, newName);
            }
            catch (UnauthorizedAccessException)
            {
                denied = true;
                links = op.HasLinks;
            }
        });
        // Somewhere like C:\ needs admin rights. Windows' own copy engine asks for them, the way Explorer does;
        // anything already moved is left out, and anything already copied it asks about. It can't rename on the way,
        // and isn't trusted with links, which it may copy as what they lead to. HasLinks is also set when the
        // selection couldn't all be looked through first, so what wasn't seen isn't handed over either.
        if (denied && newName != null)
        {
            ShowNotice($"Windows needs admin rights to write to {destination}. {(move ? "Move" : "Copy")} it there without a new name, then rename it.");
            done = false;
        }
        else if (denied && links)
        {
            ShowNotice($"Windows needs admin rights to write to {destination}. What's left includes links, or couldn't all be looked through to tell, and Windows' own copy engine might not keep links as links, so it wasn't handed over.");
            done = false;
        }
        else if (denied)
        {
            var left = await Task.Run(() => sources.Where(s => File.Exists(s) || Directory.Exists(s)).ToList());
            done = left.Count > 0 && await RunDevice($"{(move ? "Moving" : "Copying")} {Describe(left)} with admin rights", left, destination, move);
        }
        if (!denied)
        {
            // Two items with one name may have landed under other names, so neither is guessed at.
            var landed = await Task.Run(() =>
            {
                var once = targets.GroupBy(t => t, PathRules.Comparer).Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet(PathRules.Comparer);
                return Enumerable.Range(0, sources.Count)
                    .Where(i => !already[i] && once.Contains(targets[i]) && !PathRules.AreEqual(sources[i], targets[i])
                        && (File.Exists(targets[i]) || Directory.Exists(targets[i]))
                        && (!move || !File.Exists(sources[i]) && !Directory.Exists(sources[i])))
                    .ToList();
            });
            // Recorded even when none of it can be traced, so Ctrl+Z says so instead of undoing something older.
            if (landed.Count > 0 || madeFolder != null || done)
                RememberUndo(new UndoStep($"{(move ? "Move" : "Copy")} {Describe(landed.Select(i => sources[i]).ToList())}",
                    Created: move ? null : landed.Select(i => targets[i]).ToList(),
                    Moved: move ? landed.Select(i => (sources[i], targets[i])).ToList() : null,
                    MadeFolders: madeFolder == null ? null : [madeFolder]));
        }
        await RefreshShowing(destination, select: done && sources.Count == 1 ? newName ?? Path.GetFileName(sources[0]) : null);
        if (move) foreach (var folder in sources.Select(Path.GetDirectoryName).OfType<string>().Distinct(PathRules.Comparer)) await RefreshShowing(folder);
    }

    // Panels showing this folder refresh straight away, instead of waiting for the folder watcher.
    private async Task RefreshShowing(string folder, string? select = null)
    {
        foreach (var panel in new[] { LeftPanel, RightPanel })
        {
            panel.ForgetSizes(folder);
            // Results lose what was moved or deleted, wherever it was.
            if (panel.Location.Kind == LocationKind.Search) panel.PruneResults();
            if (panel.Location.Kind != LocationKind.Folder || !PathRules.AreEqual(panel.Location.Path, folder)) continue;
            if (select != null) await panel.Navigate(panel.Location, select, record: false);
            else await panel.Refresh();
        }
    }

    private async Task CopyOrMove(bool move)
    {
        // With one panel there's nowhere opposite, so it asks where to.
        if (_single) { await CopyOrMoveAs(move); return; }
        var source = _active;
        var target = Other(source);
        var selected = source.SelectedEntries;
        if (selected.Count == 0) return;
        if (source.Location.Kind == LocationKind.Device || target.Location.Kind == LocationKind.Device)
        {
            if (source.Location.Kind is LocationKind.Folder or LocationKind.Device && target.Location.Kind is LocationKind.Folder or LocationKind.Device)
                await DeviceTransfer(source, target, selected, move);
            else ShowNotice("Devices copy to and from folders on disk. Open a folder in the other panel first.");
            return;
        }
        if (target.Location.Kind == LocationKind.Archive)
        {
            if (source.Location.Kind is not (LocationKind.Folder or LocationKind.Search)) { ShowNotice("Files go into an archive from a folder on disk. Extract them to a folder first."); return; }
            await AddToArchive(target.Location, selected.Select(e => e.Path).ToList(), move, confirm: true);
            return;
        }
        if (target.Location.Kind != LocationKind.Folder) { ShowNotice("Open a folder in the other panel first."); return; }
        if (source.Location.Kind == LocationKind.Archive)
        {
            if (!move)
            {
                await ExtractFromPanel(source, selected, target.Location.Path, confirm: true, verb: "Copy");
                return;
            }
            // A move out takes the files out, then deletes them from the archive, unless some were skipped.
            if (source.Archive is not { } index || !await PrepareEdit(index.ArchivePath)) return;
            if (!await ExtractFromPanel(source, selected, target.Location.Path, confirm: true, verb: "Move")) return;
            await RunJob($"Removing from {Path.GetFileName(index.ArchivePath)}", op => Archives.Delete(index.ArchivePath, selected.Select(e => e.Key!).ToList(), op));
            await RefreshArchive(index.ArchivePath);
            return;
        }
        if (source.Location.Kind is not (LocationKind.Folder or LocationKind.Search)) return;
        await Transfer(selected.Select(e => e.Path).ToList(), target.Location.Path, move);
    }

    // One item copied into the folder it's already in: ask what the copy should be called.
    internal async Task CopyBeside(string source)
    {
        var folder = Path.GetDirectoryName(source)!;
        var name = Path.GetFileName(source);
        var stem = Directory.Exists(source) ? name.Length : Path.GetFileNameWithoutExtension(name).Length;
        var chosen = await Prompt($"Copy {name}", $"In {folder}, as:", name, "Copy", CheckName(folder, null), selectLength: stem);
        if (chosen == null) return;
        await Transfer([source], folder, move: false, confirm: false, newName: FolderListing.ValidateName(chosen));
    }

    // Copy or move on disk, always asking where to. One item can get a new name on the way;
    // it starts in the other panel's folder, or this one when that isn't a folder.
    private async Task CopyOrMoveAs(bool move)
    {
        var source = _active;
        var selected = source.SelectedEntries;
        if (selected.Count == 0) return;
        if (source.Location.Kind is not (LocationKind.Folder or LocationKind.Search) || selected.Any(e => e.IsDrive)) { ShowNotice("Copy as and Move as work on files and folders on disk."); return; }
        // From search results with no folder opposite, the first one's own folder.
        var folder = !_single && Other(source).Location.Kind == LocationKind.Folder ? Other(source).Location.Path
            : source.Location.Kind == LocationKind.Search ? Path.GetDirectoryName(selected[0].Path)! : source.Location.Path;
        var verb = move ? "Move" : "Copy";
        var sources = selected.Select(e => e.Path).ToList();
        if (selected.Count > 1)
        {
            var chosen = await Prompt($"{verb} {Describe(sources)} as", "To this folder:", folder, verb,
                text => Directory.Exists(text.Trim().Trim('"')) ? null : "That folder isn't there. Pick a folder that exists.");
            if (chosen != null) await Transfer(sources, PathRules.Normalize(chosen), move, confirm: false);
            return;
        }
        var entry = selected[0];
        var initial = Path.Combine(folder, entry.Name);
        var stem = entry.IsFolder ? entry.Name.Length : Path.GetFileNameWithoutExtension(entry.Name).Length;
        var target = await Prompt($"{verb} {entry.Name} as", "To this path, with the name it should have:", initial, verb, text =>
        {
            var path = text.Trim().Trim('"');
            if (!Directory.Exists(Path.GetDirectoryName(path))) return "That folder isn't there. Pick a folder that exists.";
            try { FolderListing.ValidateName(Path.GetFileName(path)); return null; }
            catch (IOException e) { return e.Message; }
        }, selectStart: initial.Length - entry.Name.Length, selectLength: stem);
        if (target == null) return;
        target = target.Trim().Trim('"');
        await Transfer(sources, PathRules.Normalize(Path.GetDirectoryName(target)!), move, confirm: false, newName: FolderListing.ValidateName(Path.GetFileName(target)));
    }

    // A password-protected archive stays shut until its password is given, even where the names could be
    // listed without it. Without remembered passwords, a password lasts while the archive is open in a panel.
    internal async Task<ArchiveIndex?> ReadArchive(string path)
    {
        var info = new FileInfo(path);
        // Through a link, it's the archive's own date and size that say whether it changed.
        try { if (info.Exists && info.LinkTarget != null && info.ResolveLinkTarget(true) is FileInfo { Exists: true } real) info = real; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var password = PasswordFor(path);
        if (_archives.TryGetValue(path, out var cached) && cached.Modified == info.LastWriteTimeUtc && cached.Length == info.Length
            && (!cached.Index.HasEncrypted || password != null))
            return cached.Index;
        while (true)
        {
            try
            {
                var index = await Task.Run(() =>
                {
                    var read = Archives.Read(path, password);
                    Archives.CheckPassword(path, password, read.Items);
                    return read;
                });
                _archives[path] = (info.LastWriteTimeUtc, info.Length, index, password);
                if (password != null) RememberPassword(path, password);
                return index;
            }
            catch (ArchivePasswordException e)
            {
                password = await AskPassword(path, e.WrongPassword);
                if (password == null) return null;
            }
        }
    }

    private string? PasswordFor(string archive)
    {
        if (_passwords.TryGetValue(archive, out var remembered)) return remembered;
        var open = new[] { LeftPanel, RightPanel }.Any(p => p.Location.Kind == LocationKind.Archive && PathRules.AreEqual(p.Location.ArchivePath!, archive));
        return open && _archives.TryGetValue(archive, out var cached) ? cached.Password : null;
    }

    // The password these items need, asking until it works. Ok is false when the person gave up.
    private async Task<(bool Ok, string? Password)> EnsurePassword(string archive, IReadOnlyList<ArchiveItem> items)
    {
        var password = PasswordFor(archive);
        if (!items.Any(i => i.IsEncrypted)) return (true, password);
        while (true)
        {
            try
            {
                await Task.Run(() => Archives.CheckPassword(archive, password, items));
                if (password != null) RememberPassword(archive, password);
                return (true, password);
            }
            catch (ArchivePasswordException e)
            {
                password = await AskPassword(archive, e.WrongPassword);
                if (password == null) return (false, null);
            }
        }
    }

    private void RememberPassword(string archive, string password)
    {
        if ((_settings.Archives ?? new()).RememberPasswords) _passwords[archive] = password;
    }

    private async Task<string?> AskPassword(string archive, bool wrong)
    {
        var name = Path.GetFileName(archive);
        var text = await Prompt("Password", wrong ? $"That password doesn't open {name}. Try again." : $"{name} is protected by a password.",
            "", "Open", text => text.Length == 0 ? "Type the password." : null, password: true);
        return string.IsNullOrEmpty(text) ? null : text;
    }

    // From an archive panel: the chosen rows (folders bring everything in them) into a folder on disk.
    // True when everything came out, with nothing skipped.
    // Copying and moving out read as just that: the files, not the archive they're in.
    private async Task<bool> ExtractFromPanel(FilePanel panel, IReadOnlyList<FileEntry> entries, string destination, bool confirm, string verb = "Extract")
    {
        if (panel.Archive is not { } index) return false;
        var name = Path.GetFileName(index.ArchivePath);
        if (confirm && Operations.ConfirmCopyMove)
        {
            var chosen = await Prompt($"{verb} {Describe(entries.Select(e => e.Name).ToList())}", verb == "Extract" ? $"From {name} to this folder:" : "To this folder:", destination, verb,
                text => string.IsNullOrWhiteSpace(text) ? "Type a folder." : null);
            if (chosen == null) return false;
            destination = PathRules.Normalize(chosen);
        }
        var items = index.Select(entries.Select(e => e.Key!));
        var (ok, password) = await EnsurePassword(index.ArchivePath, items);
        if (!ok) return false;
        var skipped = 0;
        var doing = verb switch { "Copy" => "Copying", "Move" => "Moving", _ => "Extracting" };
        var done = await RunJob(verb == "Extract" ? $"Extracting from {name}" : $"{doing} {Describe(entries.Select(e => e.Name).ToList())}", op =>
        {
            Archives.Extract(index.ArchivePath, password, items, panel.Location.Inner, destination, op);
            skipped = op.Skipped;
        });
        await RefreshShowing(destination, entries.Count == 1 ? entries[0].Name : null);
        if (done && skipped > 0) ShowNotice("Some files were skipped, so the archive was left as it was.");
        return done && skipped == 0;
    }

    // Before changing an archive: it has to be a kind that can be written, and its password has to be known.
    private async Task<bool> PrepareEdit(string archive)
    {
        if (archive.StartsWith(NestedFolder + "\\", StringComparison.OrdinalIgnoreCase))
        {
            ShowNotice($"{Path.GetFileName(archive)} is inside another archive, so it can be read but not changed. Extract it to change it.");
            return false;
        }
        if (Archives.WritableFormat(archive) == null)
        {
            ShowNotice($"{Path.GetFileName(archive)} can be opened but not changed. Split Personality can change zip and tar archives (.zip, .tar, .tar.gz).");
            return false;
        }
        if (await ReadArchive(archive) is not { } index) return false;
        return (await EnsurePassword(archive, index.Items)).Ok;
    }

    // Panels inside this archive list it again, and so do panels showing the folder it is in.
    private async Task RefreshArchive(string archive)
    {
        foreach (var panel in new[] { LeftPanel, RightPanel })
            if (panel.Location.Kind == LocationKind.Archive && PathRules.AreEqual(panel.Location.ArchivePath!, archive)) await panel.Refresh();
        await RefreshShowing(Path.GetDirectoryName(archive)!);
    }

    // Files from disk into a folder inside an archive. A move deletes the originals once they are all in.
    internal async Task AddToArchive(Location target, IReadOnlyList<string> sources, bool move, bool confirm)
    {
        var archive = target.ArchivePath!;
        var name = Path.GetFileName(archive);
        var where = target.Inner.Length == 0 ? name : $"{name}\\{target.Inner.Replace('/', '\\')}";
        if (confirm && Operations.ConfirmCopyMove
            && !await Confirm(move ? "Move into the archive?" : "Copy into the archive?", $"{(move ? "Move" : "Copy")} {Describe(sources)} into {where}?", move ? "Move" : "Copy"))
            return;
        if (!await PrepareEdit(archive)) return;
        var password = PasswordFor(archive);
        var skipped = 0;
        var done = await RunJob($"Adding {Describe(sources)} to {name}", op =>
        {
            Archives.Add(archive, password, target.Inner, sources, op);
            skipped = op.Skipped;
            if (move && skipped == 0) FileOperations.Delete(sources, recycle: false, op);
        });
        if (done && move && skipped > 0) ShowNotice("Some files were skipped, so the originals were left where they were.");
        await RefreshArchive(archive);
        if (move) foreach (var folder in sources.Select(Path.GetDirectoryName).OfType<string>().Distinct(PathRules.Comparer)) await RefreshShowing(folder);
    }

    // Whole archives chosen in a folder panel, each into a folder named after it: in the other panel or beside it.
    private enum ExtractTo { OtherPanel, Here }

    private async Task ExtractSelected(bool toOther) => await ExtractArchives(toOther ? ExtractTo.OtherPanel : ExtractTo.Here);

    private async Task ExtractArchives(ExtractTo where)
    {
        var panel = _active;
        if (panel.Location.Kind == LocationKind.Archive)
        {
            if (_single || Other(panel).Location.Kind != LocationKind.Folder) { ShowNotice(_single ? "Single pane has no other panel; Extract here works." : "Open a folder in the other panel first."); return; }
            var entries = panel.SelectedEntries;
            if (entries.Count == 0 && panel.Archive != null) entries = panel.Archive.List(panel.Location.Inner);
            await ExtractFromPanel(panel, entries, Other(panel).Location.Path, confirm: true);
            return;
        }
        var archives = panel.SelectedEntries.Where(e => !e.IsFolder && ArchiveFormats.IsArchive(e.Path)).ToList();
        if (archives.Count == 0) { ShowNotice("Pick one or more archives to extract."); return; }
        if (where == ExtractTo.OtherPanel)
        {
            if (_single || Other(panel).Location.Kind != LocationKind.Folder) { ShowNotice(_single ? "Single pane has no other panel; Extract here works." : "Open a folder in the other panel first."); return; }
            await ExtractArchiveFiles(archives.Select(a => a.Path).ToList(), Other(panel).Location.Path, ownFolder: true);
            return;
        }
        // Next to each archive: search results can come from several folders.
        foreach (var beside in archives.GroupBy(a => Path.GetDirectoryName(a.Path)!, StringComparer.OrdinalIgnoreCase))
            if (!await ExtractArchiveFiles(beside.Select(a => a.Path).ToList(), beside.Key, ownFolder: true)) return;
    }

    // Archives on disk into a folder, or each into a new folder there named after it. Also used by a drop.
    // False when it was stopped part way.
    // A shortcut in the folder for each, named the way Explorer names them.
    internal async Task CreateShortcuts(IReadOnlyList<string> sources, string folder, bool taskbar = false)
    {
        string? last = null;
        var made = new List<string>();
        foreach (var source in sources)
        {
            try { made.Add(last = Shortcuts.Create(source, folder, taskbar)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException)
            {
                ShowNotice($"Couldn't make a shortcut to {Path.GetFileName(source)}: {e.Message}");
                break;
            }
        }
        if (made.Count > 0) RememberUndo(new UndoStep(made.Count == 1 ? $"Create shortcut {Path.GetFileName(made[0])}" : $"Create {made.Count} shortcuts", Created: made));
        if (last != null) await RefreshShowing(folder, Path.GetFileName(last));
    }

    // A shortcut to each picked item, in the folder it's in, the way Explorer's Create shortcut does.
    internal async Task CreateShortcutsBeside(FilePanel panel, bool taskbar = false)
    {
        if (panel.Location.Kind is not (LocationKind.Folder or LocationKind.Search)) { ShowNotice("Shortcuts are made in a folder on disk."); return; }
        var picked = panel.SelectedEntries.Select(e => e.Path).ToList();
        if (picked.Count == 0) { ShowNotice("Pick something to make a shortcut to."); return; }
        // Results come from many folders; each gets its shortcut beside it.
        foreach (var group in picked.GroupBy(p => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)) ?? "", StringComparer.OrdinalIgnoreCase))
            if (group.Key.Length > 0) await CreateShortcuts(group.ToList(), group.Key, taskbar);
    }

    internal async Task<bool> ExtractArchiveFiles(IReadOnlyList<string> archives, string folder, bool ownFolder)
    {
        foreach (var archive in archives)
        {
            var index = await ReadArchive(archive);
            if (index == null) continue;
            var name = Path.GetFileName(archive);
            var destination = ownFolder ? PathRules.FreeName(folder, StripArchiveExtension(name)) : folder;
            var (ok, password) = await EnsurePassword(archive, index.Items);
            if (!ok) return false;
            if (!await RunJob($"Extracting {name}", op => Archives.Extract(archive, password, index.Items, "", destination, op))) return false;
            await RefreshShowing(Path.GetDirectoryName(destination.TrimEnd('\\')) ?? destination, Path.GetFileName(destination));
            await RefreshShowing(destination);
        }
        return true;
    }

    // "photos.tar.gz" → "photos".
    internal static string StripArchiveExtension(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        return stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ? stem[..^4] : stem;
    }

    private async Task CreateArchive()
    {
        var panel = _active;
        var selected = panel.SelectedEntries;
        if (panel.Location.Kind != LocationKind.Folder || selected.Count == 0) { ShowNotice("Pick files or folders to put in an archive."); return; }
        var other = !_single && Other(panel).Location.Kind == LocationKind.Folder ? Other(panel).Location.Path : null;
        var suggested = selected.Count == 1 ? StripArchiveExtension(selected[0].Name) : new DirectoryInfo(panel.Location.Path).Name is { Length: > 0 } folder ? folder : "Archive";
        var choice = await ShowOwnedDialogAsync<CreateArchiveDialog.Result?>(new CreateArchiveDialog(_settings.Archives ?? new(), suggested, panel.Location.Path, other, selected.Count));
        if (choice == null) return;
        if (File.Exists(choice.Path) && !await Confirm("Replace it?", $"{Path.GetFileName(choice.Path)} is already there. Replace it with the new archive?", "Replace")) return;
        var sources = selected.Select(e => e.Path).ToList();
        if (await RunJob($"Making {Path.GetFileName(choice.Path)}", op => Archives.Create(choice.Path, sources, choice.Options, op)))
            await RefreshShowing(Path.GetDirectoryName(choice.Path)!, Path.GetFileName(choice.Path));
        // Remember the choices for next time, but never the password.
        Remember(s => s with { Archives = (s.Archives ?? new()) with { Format = choice.Options.Format, Level = choice.Options.Level, Encryption = choice.Options.Encryption } });
    }

    // An archive with nothing in it yet, in this panel's folder or the other's.
    internal async Task NewArchive()
    {
        var panel = _active;
        if (panel.Location.Kind != LocationKind.Folder) { ShowNotice("New archives go in a folder on disk."); return; }
        var here = panel.Location.Path;
        var other = !_single && Other(panel).Location.Kind == LocationKind.Folder ? Other(panel).Location.Path : null;
        var defaults = _settings.Archives ?? new();
        var extension = ArchiveFormats.Extension(defaults.Format);
        var name = "New archive";
        for (var i = 2; File.Exists(Path.Combine(here, name + extension)); i++) name = $"New archive ({i})";
        var choice = await ShowOwnedDialogAsync<CreateArchiveDialog.Result?>(new CreateArchiveDialog(defaults, name, here, other, 0));
        if (choice == null) return;
        if (File.Exists(choice.Path) && !await Confirm("Replace it?", $"{Path.GetFileName(choice.Path)} is already there. Replace it with an empty archive?", "Replace")) return;
        if (await RunJob($"Making {Path.GetFileName(choice.Path)}", op => Archives.Create(choice.Path, [], choice.Options, op)))
            await RefreshShowing(Path.GetDirectoryName(choice.Path)!, Path.GetFileName(choice.Path));
        Remember(s => s with { Archives = (s.Archives ?? new()) with { Format = choice.Options.Format, Level = choice.Options.Level } });
    }

    internal async Task NewFolder()
    {
        var panel = _active;
        if (panel.Location.Kind == LocationKind.Device) { await NewFolderOnDevice(panel); return; }
        if (panel.Location.Kind == LocationKind.Archive && panel.Archive is { } index)
        {
            var archive = index.ArchivePath;
            if (!await PrepareEdit(archive)) return;
            var taken = index.List(panel.Location.Inner).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var folderName = await Prompt("New folder", $"In {Path.GetFileName(archive)}", "New folder", "Create", text =>
            {
                try { return taken.Contains(FolderListing.ValidateName(text)) ? $"There is already something called {text.Trim()} here." : null; }
                catch (IOException e) { return e.Message; }
            });
            if (folderName == null) return;
            var key = (panel.Location.Inner.Length == 0 ? "" : panel.Location.Inner + "/") + FolderListing.ValidateName(folderName);
            if (!await RunJob($"Adding a folder to {Path.GetFileName(archive)}", op => Archives.AddFolder(archive, key, op))) return;
            await RefreshArchive(archive);
            panel.Select(FolderListing.ValidateName(folderName));
            panel.FocusList();
            return;
        }
        if (panel.Location.Kind != LocationKind.Folder) { ShowNotice("New folders go in a folder on disk."); return; }
        var parent = panel.Location.Path;
        var name = await Prompt("New folder", $"In {parent}", Path.GetFileName(PathRules.FreeName(parent, "New folder")), "Create", CheckName(parent, null));
        if (name == null) return;
        var path = FileOperations.CreateFolder(parent, name);
        RememberUndo(new UndoStep($"New folder {Path.GetFileName(path)}", MadeFolders: [path]));
        await panel.Navigate(panel.Location, Path.GetFileName(path), record: false);
        panel.FocusList();
    }

    internal async Task NewFile()
    {
        var panel = _active;
        if (panel.Location.Kind != LocationKind.Folder) { ShowNotice("New files go in a folder on disk."); return; }
        var parent = panel.Location.Path;
        var suggested = Path.GetFileName(PathRules.FreeName(parent, "New file.txt"));
        var name = await Prompt("New file", $"In {parent}", suggested, "Create", CheckName(parent, null),
            selectLength: Path.GetFileNameWithoutExtension(suggested).Length);
        if (name == null) return;
        var path = Path.Combine(parent, FolderListing.ValidateName(name));
        try { using var _ = new FileStream(path, FileMode.CreateNew); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowNotice($"Couldn't make {Path.GetFileName(path)}: {e.Message}"); return; }
        RememberUndo(new UndoStep($"New file {Path.GetFileName(path)}", Created: [path]));
        await panel.Navigate(panel.Location, Path.GetFileName(path), record: false);
        panel.FocusList();
    }

    // The picked items go into a new folder beside them.
    internal async Task MoveIntoNewFolder()
    {
        var panel = _active;
        var selected = panel.SelectedEntries;
        if (panel.Location.Kind != LocationKind.Folder || selected.Count == 0 || selected.Any(e => e.IsDrive))
        { ShowNotice("Pick files or folders in a folder on disk."); return; }
        var parent = panel.Location.Path;
        var name = await Prompt($"Move {Describe(selected.Select(e => e.Path).ToList())} into a new folder", $"In {parent}",
            Path.GetFileName(PathRules.FreeName(parent, "New folder")), "Move", CheckName(parent, null));
        if (name == null) return;
        string folder;
        try { folder = FileOperations.CreateFolder(parent, name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowNotice(e.Message); return; }
        await Transfer(selected.Select(e => e.Path).ToList(), folder, move: true, confirm: false, madeFolder: folder);
        await panel.Navigate(panel.Location, Path.GetFileName(folder), record: false);
    }

    // The picked items' modified time becomes now.
    internal async Task Touch()
    {
        var panel = _active;
        var paths = panel.SelectedEntries.Where(e => !e.IsDrive).Select(e => e.Path).ToList();
        if (panel.Location.Kind is not (LocationKind.Folder or LocationKind.Search) || paths.Count == 0) return;
        var now = DateTime.Now;
        var before = new List<(string Path, DateTime Time, UndoTime Which)>();
        foreach (var path in paths)
        {
            try
            {
                var was = Directory.Exists(path) ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path);
                if (Directory.Exists(path)) Directory.SetLastWriteTime(path, now);
                else File.SetLastWriteTime(path, now);
                before.Add((path, was, UndoTime.Modified));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ShowNotice($"Couldn't change {Path.GetFileName(path)}: {e.Message}");
                break;
            }
        }
        if (before.Count > 0) RememberUndo(new UndoStep(before.Count == 1 ? $"Touch {Path.GetFileName(before[0].Path)}" : $"Touch {before.Count} items", Times: before));
        StatusText.Text = before.Count == 1 ? $"{Path.GetFileName(before[0].Path)} is modified now" : $"{before.Count} items are modified now";
        foreach (var folder in paths.Select(Path.GetDirectoryName).OfType<string>().Distinct(PathRules.Comparer)) await RefreshShowing(folder);
        if (panel.Location.Kind == LocationKind.Search) await panel.Refresh();
    }

    // The kinds Windows offers Run as administrator for; a shortcut goes by what it points at, so it's offered too.
    private static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".com", ".bat", ".cmd", ".msi", ".msc", ".lnk", ".ps1" };

    internal static bool CanRunAsAdmin(string path) => Runnable.Contains(Path.GetExtension(path));

    private void RunElevated()
    {
        if (_active.Current is not { IsFolder: false, IsDrive: false } entry || !CanRunAsAdmin(entry.Path)) return;
        if (_active.Location.Kind is not (LocationKind.Folder or LocationKind.Search)) return;
        // A script's "program" is PowerShell; opening it as administrator would only edit it elevated.
        if (IsPowerShellScript(entry.Path))
        {
            RunPowerShell(entry, elevate: true);
            return;
        }
        try { Process.Start(new ProcessStartInfo(entry.Path) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(entry.Path) ?? "" })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == Cancelled) { StatusText.Text = $"{entry.Name} wasn't run"; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { ShowNotice($"Can't run {entry.Name}: {e.Message}"); }
    }

    internal static bool IsPowerShellScript(string path) => path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);

    // Shift held runs it as administrator, as for the user's own commands.
    private void RunWithPowerShell()
    {
        if (_active.Current is not { IsFolder: false, IsDrive: false } entry || !IsPowerShellScript(entry.Path)) return;
        if (_active.Location.Kind is not (LocationKind.Folder or LocationKind.Search)) return;
        RunPowerShell(entry, ShiftHeld());
    }

    // In its own folder, with the window left open to read what it said. The execution policy is set aside for this
    // run only, as Explorer's Run with PowerShell does; a policy set by Group Policy still wins.
    private void RunPowerShell(FileEntry script, bool elevate)
    {
        var start = new ProcessStartInfo(PowerShellExe())
        {
            UseShellExecute = true, Verb = elevate ? "runas" : "",
            WorkingDirectory = Path.GetDirectoryName(script.Path) ?? "",
            ArgumentList = { "-NoExit", "-NoLogo", "-ExecutionPolicy", "Bypass", "-File", script.Path }
        };
        try { Process.Start(start)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == Cancelled) { StatusText.Text = $"{script.Name} wasn't run"; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { ShowNotice($"Can't run {script.Name}: {e.Message}"); }
    }

    // PowerShell 7 when it's installed, else the Windows PowerShell every Windows has.
    private static string PowerShellExe()
    {
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { if (File.Exists(Path.Combine(folder.Trim('"'), "pwsh.exe"))) return Path.Combine(folder.Trim('"'), "pwsh.exe"); }
            catch (ArgumentException) { }
        }
        return "powershell.exe";
    }

    // Windows' own Open with, to pick the program.
    private void OpenWith()
    {
        if (!OperatingSystem.IsWindows() || _active.Current is not { IsFolder: false, IsDrive: false } entry) return;
        if (_active.Location.Kind is not (LocationKind.Folder or LocationKind.Search)) return;
        var info = new OpenAsInfo { File = entry.Path, Flags = 0x4 | 0x1 /* open it, and offer "always use this app" */ };
        var result = SHOpenWithDialog(OwnerHandle, ref info);
        // Closing it without choosing is fine.
        if (result != 0 && result != unchecked((int)0x800704C7)) ShowNotice($"Windows couldn't show Open with for {entry.Name}.");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string File;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Class;
        public int Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHOpenWithDialog(IntPtr owner, ref OpenAsInfo info);

    private async Task Rename()
    {
        var panel = _active;
        if (panel.Location.Kind == LocationKind.Device && panel.Current is { } onDevice) { await RenameOnDevice(panel, onDevice); return; }
        if (panel.Location.Kind == LocationKind.Folder && panel.SelectedEntries is { Count: > 1 } several && !several.Any(e => e.IsDrive))
        {
            await RenameMany(panel, several);
            return;
        }
        if (panel.Current is not { } entry || panel.Location.Kind != LocationKind.Folder || entry.IsDrive) return;
        var stem = entry.IsFolder ? entry.Name.Length : Path.GetFileNameWithoutExtension(entry.Name).Length;
        var name = await Prompt("Rename", $"In {panel.Location.Path}", entry.Name, "Rename", CheckName(panel.Location.Path, entry.Name), selectLength: stem);
        if (name == null || name.Trim() == entry.Name) return;
        var renamed = FileOperations.Rename(entry.Path, name);
        RememberUndo(new UndoStep($"Rename {entry.Name}", Moved: [(entry.Path, renamed)]));
        await panel.Navigate(panel.Location, Path.GetFileName(renamed), record: false);
        panel.FocusList();
    }

    // Several picked: the rename window with patterns and a preview, then the renames as a job.
    private async Task RenameMany(FilePanel panel, List<FileEntry> selected)
    {
        // Numbers follow the list's order, not the order things were picked in.
        var order = (panel.List.ItemsSource as IEnumerable<FileRow>)?.Select((r, i) => (r.Entry.Path, i))
            .ToDictionary(x => x.Path, x => x.i, StringComparer.OrdinalIgnoreCase) ?? [];
        selected = selected.OrderBy(e => order.GetValueOrDefault(e.Path, int.MaxValue)).ToList();
        var plans = await ShowOwnedDialogAsync<List<RenamePlan>?>(new RenameDialog(selected));
        if (plans is not { Count: > 0 }) return;
        IReadOnlyList<string> renamed = [];
        await RunJob(plans.Count == 1 ? $"Renaming {plans[0].OldName}" : $"Renaming {plans.Count} items", op => renamed = BatchRename.Apply(plans, op));
        var moves = plans.Where(p => p.Changes).Select(p => (From: p.Source.Path, To: Path.Combine(Path.GetDirectoryName(p.Source.Path)!, p.NewName))).ToList();
        // Chains and swaps (a→b, b→c) can't be told apart afterwards, so those batches aren't undoable.
        var chained = moves.Any(m => moves.Any(o => !PathRules.AreEqual(o.From, m.From) && PathRules.AreEqual(o.From, m.To)));
        var undone = chained ? [] : moves
            .Where(m => !File.Exists(m.From) && !Directory.Exists(m.From) || PathRules.AreEqual(m.From, m.To))
            .Where(m => File.Exists(m.To) || Directory.Exists(m.To)).ToList();
        if (undone.Count > 0) RememberUndo(new UndoStep(undone.Count == 1 ? $"Rename {Path.GetFileName(undone[0].From)}" : $"Rename {undone.Count} items", Moved: undone));
        var names = renamed.Count > 0 ? renamed.Select(Path.GetFileName).OfType<string>().ToList()
            : selected.Select(e => e.Name).ToList();
        await panel.Navigate(panel.Location, names.FirstOrDefault(), record: false, keepSelected: names);
        panel.FocusList();
    }

    // A name that Windows takes and that isn't already used here (the old name itself is fine, for changing case).
    private static Func<string, string?> CheckName(string folder, string? current) => text =>
    {
        try
        {
            var name = FolderListing.ValidateName(text);
            if (current != null && string.Equals(name, current, StringComparison.OrdinalIgnoreCase)) return null;
            var path = Path.Combine(folder, name);
            return File.Exists(path) || Directory.Exists(path) ? $"There is already something called {name} here." : null;
        }
        catch (IOException e) { return e.Message; }
    };

    private async Task Delete(bool permanently)
    {
        var panel = _active;
        var selected = panel.SelectedEntries;
        if (selected.Count == 0) return;
        if (panel.Location.Kind == LocationKind.Device) { await DeleteOnDevice(panel, selected); return; }
        var archive = panel.Location.Kind == LocationKind.Archive ? panel.Location.ArchivePath : null;
        if (archive == null && panel.Location.Kind is not (LocationKind.Folder or LocationKind.Search)) return;
        if (archive != null && !await PrepareEdit(archive)) return;
        var recycle = archive == null && Operations.UseRecycleBin && !permanently;
        var what = selected.Count == 1 ? selected[0].Name : $"these {selected.Count} items";
        // Network and removable drives have no Recycle Bin, so those go for good and that always asks.
        var stuck = recycle ? await Task.Run(() =>
        {
            // Asked once per drive.
            var bins = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            return selected.Count(e =>
            {
                var root = Path.GetPathRoot(e.Path) ?? "";
                if (!bins.TryGetValue(root, out var has)) bins[root] = has = FileOperations.CanRecycle(e.Path);
                return !has;
            });
        }) : 0;
        // Nothing comes back from inside an archive, so that always asks.
        var question = archive != null ? $"Delete {what} from {Path.GetFileName(archive)}? This can't be undone."
            : stuck == selected.Count ? $"Delete {what} for good? This drive has no Recycle Bin."
            : stuck > 0 ? $"Delete {what}? {stuck} of them are on a drive with no Recycle Bin and will be gone for good."
            : recycle ? $"Send {what} to the Recycle Bin?" : $"Delete {what} for good? The Recycle Bin won't have them.";
        var forGood = !recycle || stuck > 0;
        if ((Operations.ConfirmDelete || forGood) && !await Confirm(forGood ? "Delete for good?" : "Delete?", question, "Delete"))
            return;
        // The cursor goes to the row after the last one deleted, so a run of deletes keeps moving down.
        var names = selected.Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = panel.List.ItemsSource as IList<FileRow> ?? [];
        var last = rows.Select((r, i) => (r, i)).LastOrDefault(x => names.Contains(x.r.Name)).i;
        var next = rows.Skip(last + 1).FirstOrDefault(r => !names.Contains(r.Name))?.Name
            ?? rows.Take(last).LastOrDefault(r => !names.Contains(r.Name))?.Name;
        var paths = selected.Select(e => e.Path).ToList();
        if (archive != null)
        {
            var keys = selected.Select(e => e.Key!).ToList();
            await RunJob($"Deleting {Describe(paths)} from {Path.GetFileName(archive)}", op => Archives.Delete(archive, keys, op));
            await RefreshArchive(archive);
            if (next != null) panel.Select(next);
            return;
        }
        var since = DateTime.UtcNow;
        await RunJob(recycle && stuck == 0 ? $"Recycling {Describe(paths)}" : $"Deleting {Describe(paths)}", op => FileOperations.Delete(paths, recycle, op));
        // Only what went to the Recycle Bin can come back. Each one's own bin entry, so Undo can't bring back
        // something else deleted from the same place later. Off the window's thread: thousands of files take a while.
        var entries = !recycle ? [] : await Task.Run(() =>
        {
            var binned = paths.Where(p => !File.Exists(p) && !Directory.Exists(p) && FileOperations.CanRecycle(p)).ToList();
            var found = RecycleBin.FindAll(binned, since.AddSeconds(-2));
            return binned.Where(found.ContainsKey).Select(p => (Path: p, Entry: found[p])).ToList();
        });
        if (entries.Count > 0) RememberUndo(new UndoStep($"Delete {Describe(entries.Select(e => e.Path).ToList())}", Recycled: entries) { WhenUtc = since });
        foreach (var folder in paths.Select(Path.GetDirectoryName).OfType<string>().Distinct(PathRules.Comparer))
        {
            LeftPanel.ForgetSizes(folder);
            RightPanel.ForgetSizes(folder);
        }
        if (panel.Location.Kind == LocationKind.Search) panel.PruneResults();
        else await panel.Navigate(panel.Location, next, record: false);
        await RefreshShowing(Other(panel).Location.Path);
    }

    // Enter on a file inside an archive: a copy goes to a temporary folder and opens from there.
    internal async Task OpenArchiveEntry(FilePanel panel, FileEntry entry, bool edit = false)
    {
        if (await ExtractForOpening(panel, entry) is not { } copy) return;
        if (edit) OpenInEditor(copy);
        else ShellOpen(copy);
    }

    // Archives inside archives are browsed from copies, kept while SP runs so going back in is quick.
    private static readonly string NestedFolder = Path.Combine(OpenedFolder, "nested");
    private readonly Dictionary<string, string> _nested = new(StringComparer.OrdinalIgnoreCase);

    internal async Task<Location?> OpenNestedArchive(FilePanel panel, FileEntry entry)
    {
        if (panel.Archive is not { } index || entry.Key is not { } key) return null;
        var id = $"{index.ArchivePath}|{File.GetLastWriteTimeUtc(index.ArchivePath).Ticks}|{key}";
        if (!_nested.TryGetValue(id, out var copy) || !File.Exists(copy))
        {
            var items = index.Select([key]);
            var (ok, password) = await EnsurePassword(index.ArchivePath, items);
            if (!ok) return null;
            var folder = Path.Combine(NestedFolder, Guid.NewGuid().ToString("N")[..8]);
            var inner = key.Contains('/') ? key[..key.LastIndexOf('/')] : "";
            if (!await RunJob($"Opening {entry.Name}", op => Archives.Extract(index.ArchivePath, password, items, inner, folder, op))) return null;
            copy = Path.Combine(folder, entry.Name);
            if (!File.Exists(copy)) return null;
            _nested[id] = copy;
        }
        return Location.InArchive(copy) with { Name = entry.Name, Parent = panel.Location };
    }

    private async Task<string?> ExtractForOpening(FilePanel panel, FileEntry entry)
    {
        if (panel.Archive is not { } index || entry.Key is not { } key) return null;
        var items = index.Select([key]);
        var (ok, password) = await EnsurePassword(index.ArchivePath, items);
        if (!ok) return null;
        var folder = Path.Combine(OpenedFolder, Guid.NewGuid().ToString("N")[..8]);
        var inner = key.Contains('/') ? key[..key.LastIndexOf('/')] : "";
        if (!await RunJob($"Opening {entry.Name}", op => Archives.Extract(index.ArchivePath, password, items, inner, folder, op))) return null;
        StatusText.Text = $"Opened a copy of {entry.Name}; changes to it stay out of the archive.";
        return Path.Combine(folder, entry.Name);
    }

    // Best effort: an app may still have a copy open.
    private static void CleanOpenedCopies()
    {
        try { if (Directory.Exists(OpenedFolder)) Directory.Delete(OpenedFolder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal void ShellOpen(string path)
    {
        // Folders go to Explorer itself: opened the usual way, they'd come back here when this stands in for Explorer.
        var start = Directory.Exists(path) ? new ProcessStartInfo("explorer.exe") { ArgumentList = { path } }
            : new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" };
        try { Process.Start(start); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { ShowNotice($"Can't open {Path.GetFileName(path)}: {e.Message}"); }
    }

    // F3: the file in its own app, a folder in Explorer, an archive with whatever Windows uses for it.
    private async Task OpenWithWindows()
    {
        var panel = _active;
        if (panel.Current is not { } entry) return;
        if (panel.Location.Kind == LocationKind.Archive)
        {
            if (!entry.IsFolder) await OpenArchiveEntry(panel, entry);
            return;
        }
        if (Devices.IsDevicePath(entry.Path))
        {
            if (!entry.IsFolder) await OpenDeviceFile(entry);
            return;
        }
        ShellOpen(entry.Path);
    }

    private async Task EditCurrent()
    {
        var panel = _active;
        if (panel.Current is not { IsFolder: false } entry) return;
        if (panel.Location.Kind == LocationKind.Archive) await OpenArchiveEntry(panel, entry, edit: true);
        else if (panel.Location.Kind == LocationKind.Device) await OpenDeviceFile(entry, edit: true);
        else OpenInEditor(entry.Path);
    }

    private void OpenInEditor(string path)
    {
        // Another editor is a command of the user's with F4 as its shortcut.
        const string editor = "notepad.exe";
        try { Process.Start(new ProcessStartInfo(editor) { ArgumentList = { path }, UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { ShowNotice($"Can't start {editor}: {e.Message}"); }
    }

    // Windows Terminal when it's there, otherwise Command Prompt. Another terminal is a command of the user's.
    internal void OpenTerminal(string folder)
    {
        var command = FindOnPath("wt.exe") is { } terminal ? $"\"{terminal}\" -d \"{folder}\"" : "cmd.exe";
        var (file, arguments) = SplitCommand(command);
        try { Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true, WorkingDirectory = folder }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { ShowNotice($"Can't start {file}: {e.Message}"); }
    }

    // Fills in the codes from the panel and starts it in the panel's folder. Called for a folder (a click on
    // blank space, or a tab's menu with that tab's place), the file codes stand for the folder itself.
    // Elevate asks Windows to run it as administrator this once.
    internal void RunCommand(CustomCommand command, FilePanel panel, bool forFolder = false, Location? place = null, bool elevate = false)
    {
        SetActive(panel);
        elevate |= command.RunAsAdmin;
        // Search results are real files too, each with its full path.
        static bool OnDisk(FilePanel p) => p.Location.Kind is LocationKind.Folder or LocationKind.Computer or LocationKind.Search;
        // In results, the folder is the one the result under the cursor is in.
        static string? FolderOf(FilePanel p) => p.Location.Kind == LocationKind.Search ? Path.GetDirectoryName(p.Current?.Path) : p.Location.DiskFolder;
        // In single pane the hidden panel isn't "the other one" for {other} and the like.
        var other = Other(panel);
        var otherFile = !_single && OnDisk(other) ? other.Current?.Path : null;
        var otherFolder = _single ? null : FolderOf(other);
        CommandContext context;
        List<FileEntry>? results = null;
        if (forFolder || place != null)
        {
            // Results search a folder too; it's where the search started. Inside an archive there's no real
            // folder for the file codes to stand for, though {folder} still is the archive's.
            var at = place ?? panel.Location;
            var itself = at.Kind == LocationKind.Folder || at.Kind == LocationKind.Search && Directory.Exists(at.Path) ? at.Path : null;
            context = new CommandContext(itself ?? at.DiskFolder, otherFolder, itself, itself == null ? [] : [itself], otherFile);
        }
        else
        {
            var selected = OnDisk(panel) ? panel.SelectedEntries : [];
            if (panel.Location.Kind == LocationKind.Search) results = selected;
            context = new CommandContext(FolderOf(panel), otherFolder,
                OnDisk(panel) ? panel.Current?.Path : null, selected.Select(e => e.Path).ToList(), otherFile, panel.CurrentMatch);
        }
        if (CustomCommands.RunsForEach(command.Command))
        {
            _ = RunForEach(command, results, context, elevate);
            return;
        }
        var (line, missing) = CustomCommands.Expand(command.Command, context);
        if (line == null) { ShowNotice($"{command.Name} needs {missing}."); return; }
        var (file, arguments) = SplitCommand(line);
        if (file.Length == 0) { ShowNotice($"{command.Name} has no command to run."); return; }
        try
        {
            var started = StartCommand(file, arguments, context.Folder, elevate);
            StatusText.Text = $"Started {command.Name}{(elevate ? " as administrator" : "")}";
            if (started != null) _ = WatchStart(started, command.Name);
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == Cancelled) { StatusText.Text = $"{command.Name} wasn't run"; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { ShowNotice($"Can't start {command.Name}: {e.Message}"); }
    }

    // Windows' answer when the administrator prompt is turned down.
    private const int Cancelled = 1223;

    private Process? StartCommand(string file, string arguments, string? folder, bool elevate)
    {
        // Headless tests use their own settings file. Don't open a console for each command.
        var noConsole = _settingsPath != null && !elevate;
        return Process.Start(new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = !noConsole, CreateNoWindow = noConsole, Verb = elevate ? "runas" : "",
            WorkingDirectory = folder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        });
    }

    // Between a button's icon and its text: the same as a menu item's, so a line of buttons reads like the items around it.
    private const double MenuIconGap = 12;

    // Where the mouse really is: while a dropdown's list is open it has the mouse, so the menu can't tell it's over it.
    private static bool CursorOver(Control control)
    {
        // A menu already taken down is asked again on the way out; it's nowhere on screen by then.
        if (!OperatingSystem.IsWindows() || !Avalonia.VisualTree.VisualExtensions.IsAttachedToVisualTree(control) || !GetCursorPos(out var at)) return false;
        var from = control.PointToScreen(new Point(0, 0));
        var to = control.PointToScreen(new Point(control.Bounds.Width, control.Bounds.Height));
        return at.X >= from.X && at.X < to.X && at.Y >= from.Y && at.Y < to.Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PixelPoint at);

    // Shift held while clicking a command runs it as administrator.
    internal static bool ShiftHeld() => (GetKeyState(0x10) & 0x8000) != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetKeyState(int key);

    // Runs the command once per picked item, one after another so they don't trip over each other.
    // In each run the item is the file under the cursor too, so {name}, {ext} and the rest follow it.
    private async Task RunForEach(CustomCommand command, List<FileEntry>? results, CommandContext context, bool elevate)
    {
        if (context.Files.Count == 0) { ShowNotice($"{command.Name} needs something picked."); return; }
        var failed = new List<string>();
        for (var i = 0; i < context.Files.Count; i++)
        {
            var item = context.Files[i];
            var one = context with { File = item, Files = [item], Hit = item == context.File ? context.Hit : results?[i].Hit,
                Folder = results != null ? Path.GetDirectoryName(item) : context.Folder };
            var (line, missing) = CustomCommands.Expand(command.Command, one);
            if (line == null) { ShowNotice($"{command.Name} needs {missing}."); return; }
            var (file, arguments) = SplitCommand(line);
            if (file.Length == 0) { ShowNotice($"{command.Name} has no command to run."); return; }
            StatusText.Text = $"{command.Name}: {Path.GetFileName(item)} ({i + 1} of {context.Files.Count})";
            try
            {
                using var started = StartCommand(file, arguments, one.Folder, elevate);
                if (started == null) continue;
                await started.WaitForExitAsync();
                if (started.ExitCode != 0) failed.Add($"{Path.GetFileName(item)} (exit code {started.ExitCode})");
            }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == Cancelled)
            {
                StatusText.Text = $"{command.Name} stopped: the administrator prompt was turned down";
                return;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                ShowNotice($"Can't start {command.Name}: {e.Message}");
                return;
            }
        }
        if (failed.Count == 0) StatusText.Text = $"{command.Name} ran for {context.Files.Count} item{(context.Files.Count == 1 ? "" : "s")}";
        else ShowNotice($"{command.Name} failed for {string.Join(", ", failed.Take(5))}{(failed.Count > 5 ? $" and {failed.Count - 5} more" : "")}.");
    }

    // A program that quits at once with an error usually means a wrong command line. Say so, rather than nothing.
    // Quitting cleanly at once is normal: many editors hand the file to a copy that's already open.
    private async Task WatchStart(Process started, string name)
    {
        using (started)
        {
            try
            {
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await started.WaitForExitAsync(wait.Token);
                if (started.ExitCode != 0)
                    ShowNotice($"{name} stopped straight away (exit code {started.ExitCode}). Check its command in Settings > Commands.");
            }
            catch (Exception e) when (e is OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    }

    internal static (string File, string Arguments) SplitCommand(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            return end < 0 ? (command.Trim('"'), "") : (command[1..end], command[(end + 1)..].Trim());
        }
        var space = command.IndexOf(' ');
        return space < 0 ? (command, "") : (command[..space], command[(space + 1)..].Trim());
    }

    internal static string? FindOnPath(string exe)
    {
        var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", exe);
        if (File.Exists(apps)) return apps;
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { if (File.Exists(Path.Combine(folder, exe))) return Path.Combine(folder, exe); }
            catch (ArgumentException) { }
        }
        return null;
    }

    private async Task PinItem(FilePanel panel, bool taskbar)
    {
        if (panel.Location.Kind is not (LocationKind.Folder or LocationKind.Search) ||
            panel.SelectedEntries is not [var item] || Devices.IsDevicePath(item.Path))
        {
            ShowNotice("Select one shortcut, program or folder to pin.");
            return;
        }
        var destination = taskbar ? "the taskbar" : "Start";
        switch (ShellMenu.Pin(OwnerHandle, item.Path, taskbar))
        {
            case ShellMenu.MenuResult.Handled:
                StatusText.Text = $"Asked Windows to pin {item.Name} to {destination}";
                break;
            case ShellMenu.MenuResult.AlreadyPinned:
                StatusText.Text = $"{item.Name} is already pinned to {destination}";
                break;
            default:
                if (!taskbar)
                {
                    ShowNotice("Windows doesn't offer Pin to Start for this item. Try Create taskbar shortcut first.");
                    break;
                }
#if WINDOWS
                StatusText.Text = $"Preparing a taskbar shortcut for {item.Name}…";
                try
                {
                    StatusText.Text = await TaskbarPin.Request(item.Path, OwnerHandle, text => StatusText.Text = text)
                        ? $"{item.Name} is pinned to the taskbar" : $"Pinning {item.Name} was cancelled";
                }
                catch (Exception e)
                {
                    StatusText.Text = $"Couldn't pin {item.Name}";
                    ShowNotice($"{e.Message} You can also drag the shortcut onto the taskbar.");
                }
#else
                ShowNotice("Taskbar pinning requires Windows.");
#endif
                break;
        }
    }

    private void ShowInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + path }, UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception e) { ShowNotice("Can't start Explorer: " + e.Message); }
    }

    // The Windows Properties window for the row with the cursor, or this folder.
    private async Task ClipboardCopy(bool cut)
    {
        var panel = _active;
        var selected = panel.SelectedEntries;
        if (selected.Count == 0 || Clipboard == null) return;
        var paths = selected.Select(e => e.Path).ToList();
        if (panel.Location.Kind == LocationKind.Archive)
        {
            if (cut) { ShowNotice("Cut doesn't work inside an archive. Copy (Ctrl+C), paste, then delete them here."); return; }
            // Taken out to a temporary folder first, so anything that pastes files can have them.
            var folder = Path.Combine(ClipboardFolder, Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(folder);
            if (!await ExtractFromPanel(panel, selected, folder, confirm: false, verb: "Copy")) return;
            paths = selected.Select(e => Path.Combine(folder, e.Name)).Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
            if (paths.Count == 0) return;
        }
        else if (panel.Location.Kind is not (LocationKind.Folder or LocationKind.Search)) { ShowNotice("Copy and cut work on files on disk and in archives."); return; }
        var data = new DataTransfer();
        foreach (var path in paths)
        {
            IStorageItem? item = Directory.Exists(path) ? await StorageProvider.TryGetFolderFromPathAsync(path) : await StorageProvider.TryGetFileFromPathAsync(path);
            if (item != null) data.Add(DataTransferItem.CreateFile(item));
        }
        // Explorer reads this to tell a cut (2, move) from a copy (5, copy or link).
        data.Add(DataTransferItem.Create(DropEffect, cut ? new byte[] { 2, 0, 0, 0 } : new byte[] { 5, 0, 0, 0 }));
        await Clipboard.SetDataAsync(data);
        if (panel.Location.Kind == LocationKind.Archive) ClearOldClipboardCopies();
        StatusText.Text = (cut ? "Cut " : "Copied ") + Describe(selected.Select(e => e.Path).ToList()) + ". Ctrl+V pastes.";
    }

    // Earlier copies out of archives, once the clipboard has moved on and any paste of them is long done.
    private static void ClearOldClipboardCopies()
    {
        try
        {
            foreach (var old in Directory.EnumerateDirectories(ClipboardFolder))
                if (DateTime.UtcNow - Directory.GetCreationTimeUtc(old) > TimeSpan.FromHours(1))
                    try { Directory.Delete(old, true); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Still in use.
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    private async Task ClipboardPaste()
    {
        var panel = _active;
        if (Clipboard == null) return;
        if (panel.Location.Kind is LocationKind.Computer or LocationKind.Search) { ShowNotice("Paste into a folder or an archive."); return; }
        var sequence = OperatingSystem.IsWindows() ? GetClipboardSequenceNumber() : 0;
        var files = await Clipboard.TryGetFilesAsync() ?? [];
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        // Files copied over Remote Desktop (or from Outlook) come as names and contents, not paths: SP reads them itself.
        if (paths.Count == 0 && ShellPaste.HasVirtualFiles())
        {
            if (panel.Location.Kind != LocationKind.Folder) { ShowNotice("Those files come as contents, not paths. Paste them into a folder first."); return; }
            var folder = panel.Location.Path;
            await RunJob("Pasting from the clipboard", op => ShellPaste.PasteInto(folder, op).GetAwaiter().GetResult());
            await RefreshShowing(folder);
            return;
        }
        if (paths.Count == 0) { StatusText.Text = "Nothing to paste"; return; }
        var effect = await Clipboard.TryGetValueAsync(DropEffect);
        var move = effect is { Length: > 0 } && (effect[0] & 2) != 0 && (effect[0] & 1) == 0;
        if (panel.Location.Kind == LocationKind.Archive) await AddToArchive(panel.Location, paths, move, confirm: false);
        else if (panel.Location.Kind == LocationKind.Device) await SendToDevice(panel, paths, move);
        else await Transfer(paths, panel.Location.Path, move, confirm: false);
        // A cancelled or partial move leaves sources behind. Don't clear a newer clipboard either.
        if (move && paths.Count == files.Count() && await Task.Run(() => FileOperations.AllSourcesGone(paths))
            && (!OperatingSystem.IsWindows() || sequence != 0 && sequence == GetClipboardSequenceNumber()))
            await Clipboard.ClearAsync();
    }

    // Windows' own right-click menu for what's picked, or the folder itself on blank space. Search results from
    // several folders get the menu for those in the first one's folder. False when there's no menu for it here.
    internal bool ShowWindowsMenu(FilePanel panel, bool blank, bool extended)
    {
        if (!OperatingSystem.IsWindows() || panel.Location.Kind is not (LocationKind.Folder or LocationKind.Search or LocationKind.Computer)) return false;
        var picked = blank ? [] : panel.SelectedEntries.Where(e => !Devices.IsDevicePath(e.Path)).Select(e => e.Path).ToList();
        if (picked.Count == 0 && panel.Location.Kind == LocationKind.Folder) picked.Add(panel.Location.Path);
        if (picked.Count == 0) return false;
        var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(picked[0]));
        picked = picked.Where(p => PathRules.AreEqual(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p)), folder)).ToList();
        SetActive(panel);
        if (ShellMenu.Show(OwnerHandle, picked, extended)) return true;
        ShowNotice("Windows has no menu for that.");
        return false;
    }

    internal async Task CopyNames(Location? tab = null)
    {
        var location = tab ?? _active.Location;
        var names = tab == null ? _active.SelectedEntries.Select(e => e.Name).ToList() : [];
        // Nothing picked: the folder's own name, as Copy path gives the folder's path.
        if (names.Count == 0 && location.Kind is LocationKind.Folder or LocationKind.Archive) names.Add(FilePanel.TabTitle(location));
        if (names.Count == 0 || Clipboard == null) return;
        await Clipboard.SetTextAsync(string.Join(Environment.NewLine, names));
        StatusText.Text = names.Count == 1 ? "Copied the name" : $"Copied {names.Count} names";
    }

    internal async Task CopyPaths(Location? tab = null)
    {
        var location = tab ?? _active.Location;
        var paths = tab == null ? _active.SelectedEntries.Select(e => e.Path).ToList() : [];
        if (paths.Count == 0 && location.Kind != LocationKind.Computer) paths.Add(location.Path);
        if (paths.Count == 0 || Clipboard == null) return;
        await Clipboard.SetTextAsync(string.Join(Environment.NewLine, paths));
        StatusText.Text = paths.Count == 1 ? "Copied the path" : $"Copied {paths.Count} paths";
    }

    // The right-click menu, for the rows picked in a panel (or the panel itself when none are). Returned for the tests.
    // Blank is a right-click on no row: it's about the folder itself, so Calculate sizes does every folder.
    internal ContextMenu ShowContextMenu(FilePanel panel, Control target, bool blank = false)
    {
        SetActive(panel);
        var menu = new ContextMenu();
        // A click back on the menu that only dismisses a dropdown's list shouldn't take the menu with it.
        var dropdownsOpen = 0;
        var dropdownShut = DateTime.MinValue;
        var chosen = false;
        menu.AddHandler(MenuItem.ClickEvent, (_, _) => chosen = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        menu.Closing += (_, e) =>
        {
            if (chosen || dropdownsOpen == 0 && DateTime.UtcNow - dropdownShut >= TimeSpan.FromMilliseconds(500) || !CursorOver(menu)) return;
            e.Cancel = true;
            // Avalonia has already marked its popup closed; without this the menu stays up and nothing closes it.
            if (menu.Parent is Avalonia.Controls.Primitives.Popup popup)
                Dispatcher.UIThread.Post(() => popup.SetCurrentValue(Avalonia.Controls.Primitives.Popup.IsOpenProperty, true));
        };
        var selected = panel.SelectedEntries;
        var current = panel.Current;
        var kind = panel.Location.Kind;
        // While a line of buttons is being built, Add only notes what the item would be.
        List<(string Header, Func<Task> Action, string? Gesture, bool Enabled)>? capture = null;
        // The built-in command being added, for its icon.
        AppCommand? adding = null;
        // Groups without a look of their own; this was once one setting for them all, and defaults to icons and labels.
        var standardLook = (_settings.Display ?? new()).MenuButtons;
        void Add(string header, Func<Task> action, string? gesture = null, bool enabled = true)
        {
            if (capture != null)
            {
                capture.Add((header, action, gesture, enabled));
                return;
            }
            // Only what can be used now is shown.
            if (!enabled) return;
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            if (adding is { Icon.Length: > 0 } command) item.Icon = Glyph(command.Icon, enabled);
            // Some shortcuts, like \ and *, aren't gestures Avalonia can show.
            item.InputGesture = CustomCommands.ParseKeys(gesture);
            item.Click += async (_, _) => await Run(action);
            menu.Items.Add(item);
        }
        void Line()
        {
            if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
        }
        Task Sync(Action action) { action(); return Task.CompletedTask; }
        void EditOnRightClick(Control control, CustomCommand command) => control.AddHandler(PointerPressedEvent, async (_, e) =>
        {
            if (!e.GetCurrentPoint(control).Properties.IsRightButtonPressed) return;
            e.Handled = true;
            chosen = true;
            menu.Close();
            await Run(() => OpenSettings(SettingsDialog.CommandsTab, command.Id));
        }, RoutingStrategies.Tunnel);
        string CommandTip(CustomCommand command) => (command.Description is { Length: > 0 } about ? about + "\n" : "") + "Right-click to edit it";
        void AddCommand(CustomCommand command)
        {
            var item = new MenuItem { Header = command.Name, InputGesture = CustomCommands.Gesture(command) };
            if (CommandIcons.View(command) is { } icon) item.Icon = icon;
            ToolTip.SetTip(item, CommandTip(command));
            item.Click += (_, _) => RunCommand(command, panel, blank, elevate: ShiftHeld());
            EditOnRightClick(item, command);
            menu.Items.Add(item);
        }
        // A line of buttons. Each closes the menu and does its job; the line itself does nothing.
        // Ones that can't be used now are left out, and a line with none left isn't shown.
        void AddButtons(IEnumerable<string> keys, ButtonLook look)
        {
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
            Button Make(object content, string tip, bool enabled, Func<Task> action, Panel? into = null)
            {
                var button = new Button { Content = content, IsEnabled = enabled, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
                if (look == ButtonLook.Icons) button.MinWidth = 36; // a label's width would leave the icon floating
                ToolTip.SetTip(button, tip);
                button.Click += async (_, _) =>
                {
                    chosen = true;
                    menu.Close();
                    await Run(action);
                };
                (into ?? row).Children.Add(button);
                return button;
            }
            // What a button for this key shows and does, or null when it can't be used now.
            (object Face, string Name, string Tip, Func<Task> Action, Control? Icon, CustomCommand? Command)? Choice(string key)
            {
                if (CustomCommands.Find(key, _settings.Commands) is { } command)
                {
                    var content = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = MenuIconGap };
                    if (look != ButtonLook.Labels && CommandIcons.View(command) is { } icon) content.Children.Add(icon);
                    if (look != ButtonLook.Icons || content.Children.Count == 0)
                        content.Children.Add(new TextBlock { Text = command.Label is { Length: > 0 } label ? label : command.Name, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                    return (content, command.Name, $"{command.Name}\n{CommandTip(command)}", () => Sync(() => RunCommand(command, panel, blank, elevate: ShiftHeld())),
                        CommandIcons.View(command), command);
                }
                if (FindCommand(key) is not { } builtIn) return null;
                capture = [];
                var shown = Emit(builtIn);
                var found = capture.FirstOrDefault();
                capture = null;
                if (found.Header == null || !found.Enabled) return null;
                var text = shown?.Button ?? MenuItems.ButtonLabel(key);
                var tip = found.Header + (found.Gesture != null ? $" ({found.Gesture})" : "");
                object face = look == ButtonLook.Labels || builtIn.Icon.Length == 0 ? text
                    : look == ButtonLook.Icons ? Glyph(builtIn.Icon)
                    : new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = MenuIconGap, Children =
                        { Glyph(builtIn.Icon), new TextBlock { Text = text, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } } };
                return (face, found.Header, tip, found.Action ?? (() => Task.CompletedTask), builtIn.Icon.Length > 0 ? Glyph(builtIn.Icon) : null, null);
            }
            foreach (var key in keys)
            {
                if (!MenuItems.IsSplit(key))
                {
                    if (Choice(key) is not { } one) continue;
                    var button = Make(one.Face, one.Tip, true, one.Action);
                    if (one.Command != null) EditOnRightClick(button, one.Command);
                    continue;
                }
                // A dropdown: the first choice that can be used now is the button; the arrow lists every one that can.
                var choices = MenuItems.Choices(key).Select(Choice).OfType<(object Face, string Name, string Tip, Func<Task> Action, Control? Icon, CustomCommand? Command)>().ToList();
                if (choices.Count == 0) continue;
                var pair = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 1 };
                var main = Make(choices[0].Face, choices[0].Tip, true, choices[0].Action, pair);
                if (choices[0].Command != null) EditOnRightClick(main, choices[0].Command!);
                if (choices.Count > 1)
                {
                    main.CornerRadius = new CornerRadius(4, 0, 0, 4);
                    var chevron = Glyph("M 0,0 L 4,4 L 8,0");
                    chevron.Width = 8;
                    chevron.Height = 5;
                    chevron.Margin = default;
                    // The theme's least button width would make the arrow as wide as a button.
                    var arrow = new Button { Content = chevron, Classes = { "arrow" }, Padding = new Thickness(6, 0), MinWidth = 0, Width = 22, CornerRadius = new CornerRadius(0, 4, 4, 0),
                        HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center };
                    ToolTip.SetTip(arrow, "More: " + string.Join(", ", choices.Skip(1).Select(c => c.Name)));
                    Avalonia.Automation.AutomationProperties.SetName(arrow, $"More choices for {choices[0].Name}");
                    var list = new MenuFlyout();
                    foreach (var choice in choices)
                    {
                        var item = new MenuItem { Header = choice.Name, Icon = choice.Icon };
                        var action = choice.Action;
                        item.Click += async (_, _) =>
                        {
                            chosen = true;
                            menu.Close();
                            await Run(action);
                        };
                        list.Items.Add(item);
                    }
                    list.Opened += (_, _) => dropdownsOpen++;
                    list.Closed += (_, _) =>
                    {
                        dropdownsOpen--;
                        dropdownShut = DateTime.UtcNow;
                    };
                    Avalonia.Controls.Primitives.FlyoutBase.SetAttachedFlyout(arrow, list);
                    arrow.Click += (_, _) => list.ShowAt(arrow);
                    pair.Children.Add(arrow);
                }
                row.Children.Add(pair);
            }
            if (row.Children.Count > 0) menu.Items.Add(new MenuItem { Header = row, Classes = { "buttons" }, StaysOpenOnClick = true });
        }

        var spot = new MenuSpot(this, panel, blank);

        // In search results, where the file lives comes first, whatever the menu says.
        var resultFirst = kind == LocationKind.Search && FindCommand("Open") is { } open && Emit(open) != null;
        if (resultFirst) Line();
        // In results Open is already on top, so lines and dropdowns leave it out.
        string? WithoutOpen(string key) => !resultFirst ? key : key == "Open" ? null
            : MenuItems.IsSplit(key) ? MenuItems.Choices(key).Where(c => c != "Open").ToList() is { Count: > 0 } rest ? MenuItems.Split(rest) : null : key;
        // The user's order. Each item only shows where it makes sense.
        foreach (var key in MenuItems.Parse(_settings.Display?.Menu, _settings.Commands))
        {
            if (MenuItems.IsGroup(key)) AddButtons(MenuItems.Members(key).Select(WithoutOpen).OfType<string>(), MenuItems.LookOf(key) ?? standardLook);
            // A dropdown on its own is a line of one button.
            else if (MenuItems.IsSplit(key)) AddButtons(new[] { key }.Select(WithoutOpen).OfType<string>(), standardLook);
            else if (key == MenuItems.Separator) Line();
            else if (resultFirst && key == "Open") continue;
            else if (FindCommand(key) is { } builtIn) Emit(builtIn);
            else if (CustomCommands.Find(key, _settings.Commands) is { } command) AddCommand(command);
        }
        if (menu.Items.Count > 0 && menu.Items[^1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
        menu.Open(target);
        return menu;

        MenuShow? Emit(AppCommand command)
        {
            var show = command.FolderOnly && !spot.OnFolder ? null : command.InMenu != null ? command.InMenu(spot) : new MenuShow(command.Name);
            adding = command;
            if (show != null) Add(show.Label, show.Run ?? (() => command.Run(this, panel)), show.ShowShortcut ? ShortcutOf(command) : null, show.Enabled);
            adding = null;
            return show;
        }
    }

    // A built-in command's line icon, drawn like the toolbar's in the theme's icon color; faded when it can't be used.
    // Uniform stretch draws a wide or tall icon at its box's top left; shrink the box to the icon's shape and pad it
    // back to size so it sits in the middle.
    internal static void CenterIcon(Avalonia.Controls.Shapes.Path icon, double size)
    {
        var bounds = icon.Data?.Bounds ?? default;
        if (bounds.Width <= 0 || bounds.Height <= 0 || Math.Abs(bounds.Width - bounds.Height) < 0.5) return;
        var scale = size / Math.Max(bounds.Width, bounds.Height);
        double w = bounds.Width * scale, h = bounds.Height * scale;
        icon.Width = w;
        icon.Height = h;
        icon.Margin = new Avalonia.Thickness((size - w) / 2, (size - h) / 2);
    }

    internal static Avalonia.Controls.Shapes.Path Glyph(string data, bool enabled = true)
    {
        var glyph = new Avalonia.Controls.Shapes.Path
        {
            Width = 16, Height = 16, Stretch = Avalonia.Media.Stretch.Uniform, StrokeThickness = 1.5,
            StrokeJoin = Avalonia.Media.PenLineJoin.Round, Data = Avalonia.Media.Geometry.Parse(data), Opacity = enabled ? 1 : 0.4
        };
        CenterIcon(glyph, 16);
        glyph.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("AppIconBrush"));
        return glyph;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int Size;
        public uint Mask;
        public IntPtr Window;
        public string? Verb, File, Parameters, Directory;
        public int Show;
        public IntPtr InstanceApp, IdList;
        public string? Class;
        public IntPtr ClassKey;
        public uint HotKey;
        public IntPtr Icon, Process;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteExW(ref ShellExecuteInfo info);
}
