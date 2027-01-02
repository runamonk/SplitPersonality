using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SplitPersonality.Core;
using Location = SplitPersonality.Core.Location;

[assembly: AvaloniaTestApplication(typeof(SplitPersonality.Tests.TestApplication))]
// All UI tests share one dispatcher.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SplitPersonality.Tests;

public static class TestApplication
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class WindowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SplitPersonality-window-" + Guid.NewGuid().ToString("N"));
    private string Left => Path.Combine(_root, "left");
    private string Right => Path.Combine(_root, "right");
    private string SettingsFile => Path.Combine(_root, "settings", "settings.json");
    private readonly List<Window> _windows = [];

    public WindowTests()
    {
        Directory.CreateDirectory(Right);
        Write("left/report 10.txt", "ten");
        Write("left/report 2.txt", "two");
        Write("left/notes.md", "notes");
        Write("left/photos/beach.jpg", "sand");
        Directory.CreateDirectory(Path.Combine(_root, "settings"));
    }

    [AvaloniaFact]
    public async Task SavingPanelsPreservesUnreadableSettings()
    {
        var window = await Open();
        const string damaged = "{\"Favorites\":[";
        File.WriteAllText(SettingsFile, damaged);
        window.SavePanels();
        Assert.Equal(damaged, File.ReadAllText(SettingsFile));
    }

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private async Task<MainWindow> Open(AppSettings? settings = null)
    {
        (settings ?? new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false))).Save(SettingsFile);
        var window = new MainWindow(Left, Right, SettingsFile);
        _windows.Add(window);
        window.Show();
        await Settle(() => Panel(window, "LeftPanel").Location.Path == Left && Panel(window, "RightPanel").Location.Path == Right);
        return window;
    }

    // Lets background listings and jobs finish and the UI catch up.
    private static async Task Settle(Func<bool> done, int tries = 60)
    {
        for (var i = 0; i < tries && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(done(), "Timed out waiting for the window.");
    }

    private static FilePanel Panel(Window window, string name) => window.FindControl<FilePanel>(name)!;
    private static List<string> Names(FilePanel panel) => ((IList<FileRow>)panel.List.ItemsSource!).Select(r => r.Name).ToList();

    private static void Key(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None) =>
        window.KeyPress(key, modifiers, PhysicalKey.None, null);

    [AvaloniaFact]
    public async Task PanelsListFoldersFirstInNaturalOrder()
    {
        var window = await Open();
        Assert.Equal(["photos", "notes.md", "report 2.txt", "report 10.txt"], Names(Panel(window, "LeftPanel")));
        Assert.Empty(Names(Panel(window, "RightPanel")));
    }

    [AvaloniaFact]
    public async Task RenamingSeveralShowsAPreviewAndRenamesThePickedOnes()
    {
        var window = await Open();
        var panel = Panel(window, "LeftPanel");
        var rows = (IList<FileRow>)panel.List.ItemsSource!;
        // Picked out of order; numbers still follow the list.
        panel.List.SelectedItems!.Clear();
        foreach (var name in new[] { "report 10.txt", "notes.md", "report 2.txt" })
            panel.List.SelectedItems!.Add(rows.First(r => r.Name == name));
        Key(window, Avalonia.Input.Key.F2);
        await Settle(() => window.OwnedWindows.OfType<RenameDialog>().Any());
        var dialog = window.OwnedWindows.OfType<RenameDialog>().Single();
        Assert.Equal("Rename 3 items", dialog.FindControl<TextBlock>("TitleText")!.Text);
        var status = dialog.FindControl<TextBlock>("StatusText")!;
        var rename = dialog.FindControl<Button>("RenameButton")!;
        Assert.Equal("Nothing would change.", status.Text);
        Assert.False(rename.IsEnabled);

        // Right-click the new name: an example fills in a whole pattern, and a code goes in at the cursor.
        var newBox = dialog.FindControl<TextBox>("NewBox")!;
        var menu = (MenuFlyout)newBox.ContextFlyout!;
        void Click(MenuItem item) => item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        MenuItem Sub(string header) => menu.Items.OfType<MenuItem>().Single(i => i.Header as string == header);
        Click(Sub("Examples").Items.OfType<MenuItem>().Single(i => ((string)i.Header!).StartsWith("Number after the name")));
        Assert.Equal("* [#]", newBox.Text);
        Assert.Equal(["notes 1.md", "report 2 2.txt", "report 10 3.txt"], dialog.Rows.Select(r => r.NewName).ToList());
        newBox.CaretIndex = 0;
        Click(Sub("Numbers").Items.OfType<MenuItem>().First(i => i.Header is StackPanel p && ((TextBlock)p.Children[0]).Text == "[##]"));
        Assert.Equal("[##]* [#]", newBox.Text);
        Assert.Contains(menu.Items.OfType<MenuItem>(), i => i.Header as string == "Paste");

        // A name for all of them that clashes is caught, and Rename stays off.
        var extensions = dialog.FindControl<CheckBox>("IgnoreExtension")!;
        extensions.IsChecked = false;
        dialog.FindControl<TextBox>("NewBox")!.Text = "same";
        Dispatcher.UIThread.RunJobs();
        Assert.All(dialog.Rows, r => Assert.True(r.HasProblem));
        Assert.False(rename.IsEnabled);
        extensions.IsChecked = true;

        dialog.FindControl<TextBox>("OldBox")!.Text = "report *";
        dialog.FindControl<TextBox>("NewBox")!.Text = "[##] Report *";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["notes.md", "01 Report 2.txt", "02 Report 10.txt"], dialog.Rows.Select(r => r.NewName).ToList());
        Assert.Equal("2 items will be renamed.", status.Text);

        // Unticked items are left alone and take no number.
        dialog.Rows.Single(r => r.Name == "report 2.txt").Checked = false;
        Assert.Equal("01 Report 10.txt", dialog.Rows.Single(r => r.Name == "report 10.txt").NewName);
        dialog.FindControl<CheckBox>("OnlyChanges")!.IsChecked = true;
        Assert.Equal(2, ((IEnumerable<RenameRow>)dialog.FindControl<ListBox>("PreviewList")!.ItemsSource!).Count());

        // Enter on Cancel cancels; it doesn't rename.
        var cancel = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Cancel");
        cancel.Focus();
        dialog.KeyPress(Avalonia.Input.Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Settle(() => !window.OwnedWindows.Contains(dialog));
        Assert.True(File.Exists(Path.Combine(Left, "report 10.txt")));

        // Again, and this time Rename, from the box.
        Key(window, Avalonia.Input.Key.F2);
        await Settle(() => window.OwnedWindows.OfType<RenameDialog>().Any());
        dialog = window.OwnedWindows.OfType<RenameDialog>().Single();
        // Cancel kept nothing, so it starts from * to * again.
        dialog.FindControl<TextBox>("OldBox")!.Text = "report *";
        dialog.FindControl<TextBox>("NewBox")!.Text = "[##] Report *";
        Dispatcher.UIThread.RunJobs();
        dialog.Rows.Single(r => r.Name == "report 2.txt").Checked = false;
        dialog.FindControl<TextBox>("NewBox")!.Focus();

        dialog.KeyPress(Avalonia.Input.Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Settle(() => File.Exists(Path.Combine(Left, "01 Report 10.txt")), tries: 100);
        Assert.True(File.Exists(Path.Combine(Left, "report 2.txt")));
        Assert.True(File.Exists(Path.Combine(Left, "notes.md")));
        await Settle(() => Names(panel).Contains("01 Report 10.txt"));
        Assert.Contains("01 Report 10.txt", panel.SelectedEntries.Select(e => e.Name));
    }

    [AvaloniaFact]
    public async Task TheFilterKeepsMatchesAndSaysHowMany()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        left.FilterText = "*.txt";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["report 2.txt", "report 10.txt"], Names(left));
        Assert.Equal("2 of 4", left.FindControl<TextBlock>("FilterCount")!.Text);
        left.FilterText = "!report*";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["photos", "notes.md"], Names(left));
    }

    // * starts a filter, typing narrows it, Backspace takes a letter back and Esc drops it.
    [AvaloniaFact]
    public async Task StarThenTypingFiltersAndEscClears()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        left.FocusList();
        window.KeyTextInput("*");
        Assert.True(left.FindControl<StackPanel>("FilterChip")!.IsVisible);
        Assert.Equal(4, Names(left).Count);
        window.KeyTextInput("rep");
        Assert.Equal(["report 2.txt", "report 10.txt"], Names(left));
        Assert.Contains("rep", left.FindControl<TextBlock>("FilterLabel")!.Text);
        Key(window, Avalonia.Input.Key.Back);
        Assert.Equal("re", left.FilterText);
        Key(window, Avalonia.Input.Key.Down);
        Key(window, Avalonia.Input.Key.Escape);
        Assert.False(left.FindControl<StackPanel>("FilterChip")!.IsVisible);
        Assert.Equal(4, Names(left).Count);
        // Without a filter, letters jump to a name instead.
        window.KeyTextInput("n");
        Assert.Equal("notes.md", left.Current?.Name);
    }

    [AvaloniaFact]
    public async Task F5CopiesTheSelectionToTheOtherPanel()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        left.Select("notes.md");
        left.FocusList();
        Key(window, Avalonia.Input.Key.F5);
        await Settle(() => File.Exists(Path.Combine(Right, "notes.md")) && Names(Panel(window, "RightPanel")).Contains("notes.md"));
        Assert.Equal("notes", File.ReadAllText(Path.Combine(Right, "notes.md")));
    }

    [AvaloniaFact]
    public async Task AFolderSentFromWindowsOpensInANewTab()
    {
        var window = await Open();
        var right = Panel(window, "RightPanel");
        window.SetActive(right);
        Program.FoldersToOpen.Enqueue(Path.Combine(Left, "photos"));
        Program.FoldersToOpen.Enqueue(@"C:\No such folder 7f3a");
        window.OpenSentFolders();
        await Settle(() => right.TabCount == 2 && right.Location.Path == Path.Combine(Left, "photos"));
        Assert.Equal(Right, right.TabLocations[0].Path);
        Assert.Empty(Program.FoldersToOpen);

        // An archive opens as a folder too.
        var zip = Path.Combine(_root, "sent.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            archive.CreateEntry("inside.txt");
        Program.FoldersToOpen.Enqueue(zip);
        window.OpenSentFolders();
        await Settle(() => right.Location.Kind == LocationKind.Archive && Names(right).Contains("inside.txt"));
        Assert.Equal(3, right.TabCount);
        await right.CloseTab();

        // One already in a tab brings that tab up instead of opening another, in either panel.
        Program.FoldersToOpen.Enqueue(Right.ToUpperInvariant() + "\\");
        window.OpenSentFolders();
        await Settle(() => right.ShowingTab == 0 && right.Location.Path == Right);
        Assert.Equal(2, right.TabCount);
        var left = Panel(window, "LeftPanel");
        Program.FoldersToOpen.Enqueue(Left);
        window.OpenSentFolders();
        await Settle(() => window.Active == left);
        Assert.Equal(1, left.TabCount);
        Assert.Equal(2, right.TabCount);
    }

    [AvaloniaFact]
    public async Task ACommandsShortcutTakesTheBuiltInsKey()
    {
        var copy = new CustomCommand("abc", "Copy it", "cmd.exe /c copy {file} {other}", Shortcut: "F4");
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false), Commands: [copy]));
        var left = Panel(window, "LeftPanel");
        left.Select("notes.md");
        left.FocusList();
        Key(window, Avalonia.Input.Key.F4);
        await Settle(() => File.Exists(Path.Combine(Right, "notes.md")), tries: 200);

        // Edit no longer claims F4; the command shows it instead.
        var palette = window.PaletteItems(left);
        Assert.Equal("", palette.Single(i => i.Name == "Edit").Hint);
        Assert.Equal("F4", palette.Single(i => i.Name == "Copy it").Hint);
    }

    // An ISO opens like an archive; its menu offers Mount (not Unmount), and nothing in it can be deleted.
    [AvaloniaFact]
    public async Task AnIsoOpensLikeAnArchiveAndOffersMount()
    {
        var builder = new DiscUtils.Iso9660.CDBuilder { UseJoliet = true, VolumeIdentifier = "DISC" };
        builder.AddFile(@"setup\readme.txt", System.Text.Encoding.UTF8.GetBytes("read me"));
        builder.Build(Path.Combine(Left, "disc.iso"));
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await Settle(() => Names(left).Contains("disc.iso"));
        left.Select("disc.iso");
        var menu = window.ShowContextMenu(left, left.List);
        var buttons = menu.Items.OfType<MenuItem>().Select(i => i.Header).OfType<StackPanel>().SelectMany(p => p.Children.OfType<Button>()).Select(Label).ToList();
        Assert.Contains("Mount", buttons);
        Assert.DoesNotContain("Unmount", buttons);
        menu.Close();

        left.FocusList();
        Key(window, Avalonia.Input.Key.Enter);
        await Settle(() => left.Location.Kind == LocationKind.Archive && Names(left).Contains("setup"));
        left.Select("setup");
        Key(window, Avalonia.Input.Key.Enter);
        await Settle(() => Names(left).Contains("readme.txt"));
    }

    // Run with PowerShell, and Run as administrator, are offered for scripts; a text file gets neither.
    [AvaloniaFact]
    public async Task ScriptsOfferRunWithPowerShell()
    {
        File.WriteAllText(Path.Combine(Left, "tidy.ps1"), "Write-Output hi");
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await Settle(() => Names(left).Contains("tidy.ps1"));
        string? Shown(string key, string name)
        {
            left.List.SelectedItem = ((IList<FileRow>)left.List.ItemsSource!).First(r => r.Name == name);
            return MainWindow.FindCommand(key)!.InMenu!(new MenuSpot(window, left, blank: false))?.Label;
        }
        Assert.Equal("Run with PowerShell", Shown("RunPowerShell", "tidy.ps1"));
        Assert.Equal("Run as administrator", Shown("RunAsAdmin", "tidy.ps1"));
        Assert.Null(Shown("RunPowerShell", "notes.md"));
        Assert.Null(Shown("RunAsAdmin", "notes.md"));
    }

    // Resting on a picture shows its thumbnail; moving off or turning it off in Settings puts it away.
    [AvaloniaFact]
    public async Task RestingOnAPictureShowsItsThumbnail()
    {
        var picture = Path.Combine(Left, "dot.png");
        using (var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(64, 48), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul))
        {
            using (var buffer = bitmap.Lock()) System.Runtime.InteropServices.Marshal.Copy(Enumerable.Repeat((byte)200, 64 * 48 * 4).ToArray(), 0, buffer.Address, 64 * 48 * 4);
            bitmap.Save(picture, PngBitmapEncoderOptions.Default);
        }
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await Settle(() => Names(left).Contains("dot.png"));
        Avalonia.Controls.DataGridRow Row(string name) => left.List.GetVisualDescendants().OfType<Avalonia.Controls.DataGridRow>().First(r => (r.DataContext as FileRow)?.Name == name);
        Point On(string name) => Row(name).TranslatePoint(new Point(30, 8), window)!.Value;

        window.MouseMove(On("dot.png"));
        await Settle(() => left.Preview.IsOpen, tries: 100);
        Assert.Equal(64, ((Avalonia.Media.Imaging.Bitmap)left.PreviewImage.Source!).PixelSize.Width);

        // A folder has none.
        window.MouseMove(On("photos"));
        Dispatcher.UIThread.RunJobs();
        Assert.False(left.Preview.IsOpen);
        await Task.Delay(800, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.False(left.Preview.IsOpen);

        // Turned off, nothing shows.
        window.Close();
        window = await Open(new AppSettings(Display: new DisplaySettings(HoverPreview: false)));
        left = Panel(window, "LeftPanel");
        await Settle(() => Names(left).Contains("dot.png"));
        window.MouseMove(On("dot.png"));
        await Task.Delay(800, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.False(left.Preview.IsOpen);
    }

    [AvaloniaFact]
    public async Task ClosingATabGoesBackToTheOneUsedBefore()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await left.NewTab(Location.Folder(Right));
        await left.NewTab(Location.Folder(Path.Combine(Left, "photos")));
        await Settle(() => left.TabCount == 3 && left.ShowingTab == 2);

        // Used: 0, then 2. Closing 2 goes back to 0, not to its neighbour 1.
        await left.SwitchTab(0);
        await left.SwitchTab(2);
        await left.CloseTab();
        await Settle(() => left.TabCount == 2 && left.ShowingTab == 0 && left.Location.Path == Left);

        // Closing that goes back to the one used before it.
        await left.CloseTab();
        await Settle(() => left.TabCount == 1 && left.Location.Path == Right);
    }

    [AvaloniaFact]
    public async Task CtrlEnterOpensPickedFoldersInNewTabs()
    {
        foreach (var name in new[] { "a", "b", "c" }) Directory.CreateDirectory(Path.Combine(Left, name));
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false), Display: new DisplaySettings(ConfirmTabsOver: 3)));
        var left = Panel(window, "LeftPanel");
        await Settle(() => Names(left).Contains("c"));

        // One folder: its tab, and it shows.
        left.Select("photos");
        left.FocusList();
        Key(window, Avalonia.Input.Key.Enter, RawInputModifiers.Control);
        await Settle(() => left.TabCount == 2 && left.Location.Path == Path.Combine(Left, "photos"));
        await left.CloseTab();
        await Settle(() => left.TabCount == 1 && left.Location.Path == Left);

        // Four folders (files are skipped) is over the limit of 3, so it asks; they open behind this tab, in order.
        left.SelectAll();
        Key(window, Avalonia.Input.Key.Enter, RawInputModifiers.Control);
        var dialog = await DialogOf(window);
        Assert.Contains(dialog.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Open 4 tabs");
        Key(dialog, Avalonia.Input.Key.Enter);
        await Settle(() => left.TabCount == 5);
        Assert.Equal(0, left.ShowingTab);
        Assert.Equal(new[] { "", "a", "b", "c", "photos" }.Select(n => n.Length == 0 ? Left : Path.Combine(Left, n)), left.TabLocations.Select(l => l.Path));
    }

    [AvaloniaFact]
    public async Task MouseThumbButtonsGoBackAndForward()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        left.Select("photos");
        await left.OpenCurrent();
        await Settle(() => left.Location.Path == Path.Combine(Left, "photos"));
        var point = left.List.TranslatePoint(new Point(20, 20), window)!.Value;

        window.MouseDown(point, MouseButton.XButton1);
        window.MouseUp(point, MouseButton.XButton1);
        await Settle(() => left.Location.Path == Left);
        window.MouseDown(point, MouseButton.XButton2);
        window.MouseUp(point, MouseButton.XButton2);
        await Settle(() => left.Location.Path == Path.Combine(Left, "photos"));
    }

    [AvaloniaFact]
    public async Task ShiftF5CopiesAsANewName()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        left.Select("notes.md");
        left.FocusList();
        Key(window, Avalonia.Input.Key.F5, RawInputModifiers.Shift);
        var dialog = await DialogOf(window);
        var input = dialog.FindDescendantOfType<TextBox>()!;
        Assert.Equal(Path.Combine(Right, "notes.md"), input.Text);
        Assert.Equal("notes", input.SelectedText);

        // A name Windows won't take is refused before anything happens.
        input.Text = Path.Combine(Right, "no?.md");
        Key(dialog, Avalonia.Input.Key.Enter);
        Assert.Contains(dialog, window.OwnedWindows);

        input.Text = Path.Combine(Right, "renamed.md");
        Key(dialog, Avalonia.Input.Key.Enter);
        await Settle(() => File.Exists(Path.Combine(Right, "renamed.md")) && Names(Panel(window, "RightPanel")).Contains("renamed.md"));
        Assert.Equal("notes", File.ReadAllText(Path.Combine(Right, "renamed.md")));
        Assert.False(File.Exists(Path.Combine(Right, "notes.md")));
        Assert.True(File.Exists(Path.Combine(Left, "notes.md")));
    }

    [AvaloniaFact]
    public async Task TabSwitchesPanelsAndF7MakesAFolderThere()
    {
        var window = await Open();
        Panel(window, "LeftPanel").FocusList();
        Key(window, Avalonia.Input.Key.Tab);
        Assert.Same(Panel(window, "RightPanel"), window.Active);
        Key(window, Avalonia.Input.Key.F7);
        var dialog = await DialogOf(window);
        dialog.FindDescendantOfType<TextBox>()!.Text = "made";
        Key(dialog, Avalonia.Input.Key.Enter);
        await Settle(() => Directory.Exists(Path.Combine(Right, "made")) && Names(Panel(window, "RightPanel")).Contains("made"));
    }

    [AvaloniaFact]
    public async Task ArchivesOpenLikeFoldersAndBackspaceLeaves()
    {
        Archives.Create(Path.Combine(Left, "pack.zip"), [Path.Combine(Left, "photos"), Path.Combine(Left, "notes.md")], new ArchiveOptions(), new Operation());
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await Settle(() => Names(left).Contains("pack.zip"));
        left.Select("pack.zip");
        left.FocusList();
        Key(window, Avalonia.Input.Key.Enter);
        await Settle(() => left.Location.Kind == LocationKind.Archive);
        Assert.Equal(["photos", "notes.md"], Names(left));
        Key(window, Avalonia.Input.Key.Back);
        await Settle(() => left.Location.Kind == LocationKind.Folder);
        Assert.Equal("pack.zip", left.Current?.Name);
    }

    // Computer leads to Network, which starts with servers already used; Up climbs back.
    [AvaloniaFact]
    public async Task NetworkListsServersUsedBefore()
    {
        var discovered = new TaskCompletionSource();
        Network.Discovery = () => { discovered.Task.Wait(); return [@"\\FOUND-PC"]; };
        var window = await Open(new AppSettings(RecentFolders: [@"\\work-nas\docs\2024", Left]));
        var left = Panel(window, "LeftPanel");
        await left.Navigate(Location.Computer);
        await Settle(() => Names(left).Contains("Network"));
        left.Select("Network");
        left.FocusList();
        Key(window, Avalonia.Input.Key.Enter);
        await Settle(() => left.Location == Location.Network && Names(left).Contains("work-nas"));
        Assert.Equal("Network", left.Location.Display);
        var row = ((IList<FileRow>)left.List.ItemsSource!).First(r => r.Name == "work-nas");
        Assert.Equal((@"\\work-nas", "Opened before"), (row.Entry.Path, row.Entry.Note));
        // Computers discovery finds join the list once it's done.
        Assert.DoesNotContain("FOUND-PC", Names(left));
        discovered.SetResult();
        await Settle(() => Names(left).Contains("FOUND-PC"));
        Key(window, Avalonia.Input.Key.Back);
        await Settle(() => left.Location == Location.Computer);
        Assert.Equal("Network", left.Current?.Name);
    }

    // An archive inside an archive opens like a folder, reads as outer.zip\inner.zip, and can't be changed.
    [AvaloniaFact]
    public async Task ArchivesInsideArchivesOpenToo()
    {
        var inner = Path.Combine(Right, "inner.zip");
        Archives.Create(inner, [Path.Combine(Left, "photos"), Path.Combine(Left, "notes.md")], new ArchiveOptions(), new Operation());
        Archives.Create(Path.Combine(Left, "outer.zip"), [inner], new ArchiveOptions(), new Operation());
        File.Delete(inner);
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await Settle(() => Names(left).Contains("outer.zip"));
        left.Select("outer.zip");
        left.FocusList();
        Key(window, Avalonia.Input.Key.Enter);
        await Settle(() => left.Location.Kind == LocationKind.Archive && Names(left).Contains("inner.zip"));
        left.Select("inner.zip");
        Key(window, Avalonia.Input.Key.Enter);
        await Settle(() => left.Location.Name == "inner.zip");
        Assert.Equal(Path.Combine(Left, "outer.zip", "inner.zip"), left.Location.Display);
        Assert.Equal(["photos", "notes.md"], Names(left));
        Assert.Equal(Left, left.Location.DiskFolder);
        Assert.Equal(Path.Combine(Left, "outer.zip"), left.SaveState().Path);

        left.Select("photos");
        Key(window, Avalonia.Input.Key.Enter);
        await Settle(() => left.Location.Inner == "photos");
        Assert.Equal(Path.Combine(Left, "outer.zip", "inner.zip", "photos"), left.Location.Display);

        // Nothing goes in or out of the copy.
        left.Select(Names(left)[0]);
        Key(window, Avalonia.Input.Key.Delete);
        await Settle(() => window.FindControl<Border>("Notice")!.IsVisible);
        Assert.Contains("inside another archive", window.FindControl<TextBlock>("NoticeText")!.Text);

        Key(window, Avalonia.Input.Key.Back);
        await Settle(() => left.Location.Inner == "" && left.Location.Name == "inner.zip");
        Key(window, Avalonia.Input.Key.Back);
        await Settle(() => left.Location.Parent == null && Names(left).Contains("inner.zip"));
        Assert.Equal("inner.zip", left.Current?.Name);
        Key(window, Avalonia.Input.Key.Back);
        await Settle(() => left.Location.Kind == LocationKind.Folder);
        Assert.Equal("outer.zip", left.Current?.Name);
    }

    // A protected archive doesn't open until its password is given; a wrong one is refused. Once open,
    // taking a file out doesn't ask again.
    [AvaloniaFact]
    public async Task APasswordProtectedZipAsksBeforeOpeningAndExtracts()
    {
        Archives.Create(Path.Combine(Left, "secret.zip"), [Path.Combine(Left, "notes.md")], new ArchiveOptions(Password: "pw"), new Operation());
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await Settle(() => Names(left).Contains("secret.zip"));
        var opening = left.Navigate(Location.InArchive(Path.Combine(Left, "secret.zip")));
        var wrong = await DialogOf(window);
        wrong.FindDescendantOfType<TextBox>()!.Text = "nope";
        Key(wrong, Avalonia.Input.Key.Enter);
        await Settle(() => window.OwnedWindows.Count == 0 || window.OwnedWindows[0] != wrong);
        var again = await DialogOf(window);
        Assert.Contains(again.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("doesn't open") == true);
        again.FindDescendantOfType<TextBox>()!.Text = "pw";
        Key(again, Avalonia.Input.Key.Enter);
        Assert.True(await opening);
        Assert.True(((IList<FileRow>)left.List.ItemsSource!).Single(r => r.Name == "notes.md").IsLocked);
        left.Select("notes.md");
        left.FocusList();
        Key(window, Avalonia.Input.Key.F5);
        await Settle(() => File.Exists(Path.Combine(Right, "notes.md")));
        Assert.Empty(window.OwnedWindows);
        Assert.Equal("notes", File.ReadAllText(Path.Combine(Right, "notes.md")));
    }

    [AvaloniaFact]
    public async Task CancellingThePasswordKeepsTheArchiveShut()
    {
        Archives.Create(Path.Combine(Left, "secret.zip"), [Path.Combine(Left, "notes.md")], new ArchiveOptions(Password: "pw"), new Operation());
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await Settle(() => Names(left).Contains("secret.zip"));
        var opening = left.Navigate(Location.InArchive(Path.Combine(Left, "secret.zip")));
        (await DialogOf(window)).Close();
        Assert.False(await opening);
        Assert.Equal(LocationKind.Folder, left.Location.Kind);
    }

    // F5 into a panel showing an archive adds to it; Delete there takes things out again.
    [AvaloniaFact]
    public async Task FilesGoIntoAndOutOfAnArchivePanel()
    {
        var pack = Path.Combine(Right, "pack.zip");
        Archives.Create(pack, [Path.Combine(Left, "photos")], new ArchiveOptions(), new Operation());
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var right = Panel(window, "RightPanel");
        await right.Navigate(Location.InArchive(pack, "photos"));
        left.Select("notes.md");
        left.FocusList();
        Key(window, Avalonia.Input.Key.F5);
        await Settle(() => Names(right).Contains("notes.md"));
        Assert.Contains("photos/notes.md", Archives.Read(pack).Items.Select(i => i.Key));
        Assert.True(File.Exists(Path.Combine(Left, "notes.md")));

        right.Select("beach.jpg");
        right.FocusList();
        Key(window, Avalonia.Input.Key.Delete);
        var confirm = await DialogOf(window);
        var delete = confirm.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Delete");
        delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => !Names(right).Contains("beach.jpg"));
        Assert.DoesNotContain("photos/beach.jpg", Archives.Read(pack).Items.Select(i => i.Key));
    }

    // A tab moves with its place; the last one is copied, so the panel keeps a tab.
    [AvaloniaFact]
    public async Task ATabMovesToTheOtherPanel()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var right = Panel(window, "RightPanel");
        await left.NewTab(Location.Folder(Path.Combine(Left, "photos")));
        var rightTabs = right.TabCount;
        await left.MoveTabToOther();
        Assert.Equal(1, left.TabCount);
        Assert.Equal(PathRules.Normalize(Left), left.Location.Path);
        Assert.Equal(rightTabs + 1, right.TabCount);
        Assert.Equal(PathRules.Normalize(Path.Combine(Left, "photos")), right.Location.Path);

        await left.MoveTabToOther();
        Assert.Equal(1, left.TabCount);
        Assert.Equal(rightTabs + 2, right.TabCount);
        Assert.Equal(PathRules.Normalize(Left), right.Location.Path);
    }

    // Ctrl+C inside an archive takes the files out to a temporary folder and puts those on the clipboard.
    [AvaloniaFact]
    public async Task CopyingInsideAnArchivePutsTheFilesOnTheClipboard()
    {
        var pack = Path.Combine(Right, "pack.zip");
        Archives.Create(pack, [Path.Combine(Left, "photos")], new ArchiveOptions(), new Operation());
        var window = await Open();
        var right = Panel(window, "RightPanel");
        await right.Navigate(Location.InArchive(pack, "photos"));
        right.Select("beach.jpg");
        right.FocusList();
        Key(window, Avalonia.Input.Key.C, RawInputModifiers.Control);
        string[] paths = [];
        await Settle(() =>
        {
            var files = window.Clipboard!.TryGetFilesAsync().GetAwaiter().GetResult() ?? [];
            paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
            return paths.Length > 0;
        });
        var copied = Assert.Single(paths);
        Assert.Equal("beach.jpg", Path.GetFileName(copied));
        Assert.Equal("sand", File.ReadAllText(copied));
        Assert.DoesNotContain(Right, copied, StringComparison.OrdinalIgnoreCase);
    }

    // The toolbar is built from settings, in the order given; the folder box is always there.
    [AvaloniaFact]
    public async Task TheToolbarFollowsTheSettings()
    {
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false),
            Display: new DisplaySettings(Toolbar: ["Swap", "Up", "NoSuchButton"])));
        var toolbar = Panel(window, "LeftPanel").FindControl<Grid>("Toolbar")!;
        var names = toolbar.Children.Where(c => c.Name != "PathLabel").OrderBy(Grid.GetColumn)
            .Select(c => c is TextBox ? "path" : Avalonia.Automation.AutomationProperties.GetName(c)).ToList();
        Assert.Equal(["Swap panels", "Up a folder", "path"], names);
    }

    [AvaloniaFact]
    public async Task CommandsGoOnTheToolbarAndInTheMenuInTheirOrder()
    {
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false),
            Commands: [new CustomCommand("abc", "Echo", "cmd.exe /c echo {file}", Label: "echo")],
            Display: new DisplaySettings(Toolbar: ["Up", "Command:abc", "Path"],
                Menu: ["Command:abc", "Separator", "Separator", "Rename", "Command:gone", "Separator"])));
        var left = Panel(window, "LeftPanel");
        var toolbar = left.FindControl<Grid>("Toolbar")!;
        var names = toolbar.Children.Where(c => c.Name != "PathLabel").OrderBy(Grid.GetColumn)
            .Select(c => c is TextBox ? "path" : Avalonia.Automation.AutomationProperties.GetName(c)).ToList();
        Assert.Equal(["Up a folder", "Echo", "path"], names);

        left.Select("notes.md");
        var menu = window.ShowContextMenu(left, left.List);
        var items = menu.Items.Select(i => i is Separator ? "-" : (string)((MenuItem)i!).Header!).ToList();
        menu.Close();
        Assert.Equal(["Echo", "-", "Rename"], items);
    }

    [AvaloniaFact]
    public async Task ACommandRunsWithThePanelsFilledIn()
    {
        var command = new CustomCommand("abc", "Copy it", "cmd.exe /c copy {file} {other}");
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false), Commands: [command]));
        var left = Panel(window, "LeftPanel");
        left.Select("report 2.txt");
        window.RunCommand(command, left);
        await Settle(() => File.Exists(Path.Combine(Right, "report 2.txt")), tries: 200);

        await left.Navigate(Location.Computer);
        window.RunCommand(command with { Command = "cmd.exe /c echo {other} {folder}" }, left);
        Assert.Contains("needs a folder on disk", window.FindControl<TextBlock>("NoticeText")!.Text);
    }

    [AvaloniaFact]
    public async Task NewFileMoveIntoAFolderTouchAndUndo()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        left.FocusList();

        // Shift+F4 makes an empty file.
        Key(window, Avalonia.Input.Key.F4, RawInputModifiers.Shift);
        var dialog = await DialogOf(window);
        dialog.FindDescendantOfType<TextBox>()!.Text = "todo.txt";
        Key(dialog, Avalonia.Input.Key.Enter);
        await Settle(() => File.Exists(Path.Combine(Left, "todo.txt")) && Names(left).Contains("todo.txt"));
        Assert.Equal(0, new FileInfo(Path.Combine(Left, "todo.txt")).Length);

        // Touch, then Ctrl+Z puts the old time back.
        var notes = Path.Combine(Left, "notes.md");
        var old = new DateTime(2001, 2, 3, 4, 5, 6);
        File.SetLastWriteTime(notes, old);
        left.Select("notes.md");
        await MainWindow.FindCommand("Touch")!.Run(window, left);
        Assert.True(File.GetLastWriteTime(notes) > DateTime.Now.AddMinutes(-1));
        Assert.Equal("Undo Touch notes.md", MainWindow.FindCommand("Undo")!.InMenu!(new MenuSpot(window, left, blank: false))?.Label);
        left.FocusList();
        Key(window, Avalonia.Input.Key.Z, RawInputModifiers.Control);
        await Settle(() => File.GetLastWriteTime(notes) == old);

        // Two files into a new folder, and back out with Ctrl+Z; the folder goes too.
        left.Select("report 2.txt");
        left.List.SelectedItems!.Add(left.List.ItemsSource!.Cast<FileRow>().Single(r => r.Name == "report 10.txt"));
        var move = MainWindow.FindCommand("MoveToNewFolder")!.Run(window, left);
        dialog = await DialogOf(window);
        dialog.FindDescendantOfType<TextBox>()!.Text = "reports";
        Key(dialog, Avalonia.Input.Key.Enter);
        await move;
        var reports = Path.Combine(Left, "reports");
        await Settle(() => File.Exists(Path.Combine(reports, "report 2.txt")) && File.Exists(Path.Combine(reports, "report 10.txt")), tries: 200);
        Assert.False(File.Exists(Path.Combine(Left, "report 2.txt")));
        left.FocusList();
        Key(window, Avalonia.Input.Key.Z, RawInputModifiers.Control);
        await Settle(() => File.Exists(Path.Combine(Left, "report 2.txt")) && File.Exists(Path.Combine(Left, "report 10.txt")) && !Directory.Exists(reports), tries: 200);

        // A rename in other letters only comes back.
        left.Select("notes.md");
        left.FocusList();
        Key(window, Avalonia.Input.Key.F2);
        dialog = await DialogOf(window);
        dialog.FindDescendantOfType<TextBox>()!.Text = "Notes.md";
        Key(dialog, Avalonia.Input.Key.Enter);
        await Settle(() => Directory.GetFiles(Left, "*.md").Select(Path.GetFileName).Contains("Notes.md"));
        left.FocusList();
        Key(window, Avalonia.Input.Key.Z, RawInputModifiers.Control);
        await Settle(() => Directory.GetFiles(Left, "*.md").Select(Path.GetFileName).Contains("notes.md"));

        // Out of the Recycle Bin and back where it was: that entry, not just anything deleted from there.
        left.Select("report 10.txt");
        left.FocusList();
        var before = window.NextUndo;
        Key(window, Avalonia.Input.Key.Delete);
        var confirm = await DialogOf(window);
        confirm.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Delete").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var ten = Path.Combine(Left, "report 10.txt");
        // The file goes before the job ends, and Undo waits for running jobs; so wait for the delete to be undoable.
        await Settle(() => !File.Exists(ten) && window.NextUndo != before, tries: 200);
        left.FocusList();
        Key(window, Avalonia.Input.Key.Z, RawInputModifiers.Control);
        await Settle(() => File.Exists(ten), tries: 200);
        Assert.Equal("ten", File.ReadAllText(ten));
    }

    [AvaloniaFact]
    public async Task CopyNameAndPropertiesChangeDatesAndAttributes()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        left.Select("notes.md");
        left.List.SelectedItems!.Add(left.List.ItemsSource!.Cast<FileRow>().Single(r => r.Name == "report 2.txt"));
        await MainWindow.FindCommand("CopyName")!.Run(window, left);
        var text = await window.Clipboard!.TryGetTextAsync();
        Assert.Equal(["notes.md", "report 2.txt"], text!.Split(Environment.NewLine).Order().ToArray());
        // Nothing picked, as on blank space: the folder's own name.
        left.List.SelectedItems.Clear();
        Assert.Equal("Copy name", MainWindow.FindCommand("CopyName")!.InMenu!(new MenuSpot(window, left, blank: true))?.Label);
        await MainWindow.FindCommand("CopyName")!.Run(window, left);
        Assert.Equal(Path.GetFileName(Left), await window.Clipboard!.TryGetTextAsync());
        left.Select("notes.md");
        left.List.SelectedItems!.Add(left.List.ItemsSource!.Cast<FileRow>().Single(r => r.Name == "report 2.txt"));

        // Two at once: Modified is shared after setting it, Read-only goes on both.
        var notes = Path.Combine(Left, "notes.md");
        var report = Path.Combine(Left, "report 2.txt");
        File.SetLastWriteTime(notes, new DateTime(2001, 1, 1));
        var shown = MainWindow.FindCommand("Properties")!.Run(window, left);
        var dialog = await DialogOf(window);
        var boxes = dialog.GetVisualDescendants().OfType<TextBox>().ToList();
        Assert.Equal("Different on each", boxes[1].PlaceholderText);
        Assert.Equal("", boxes[1].Text);
        boxes[1].Text = "2020-05-06 07:08:09";
        var readOnly = dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => (string?)c.Content == "Read-only");
        readOnly.IsChecked = true;
        dialog.GetVisualDescendants().OfType<Button>().Single(b => (string?)b.Content == "OK").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await shown;
        try
        {
            foreach (var path in new[] { notes, report })
            {
                Assert.Equal(new DateTime(2020, 5, 6, 7, 8, 9), File.GetLastWriteTime(path));
                Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
            }
        }
        finally
        {
            foreach (var path in new[] { notes, report }) File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        }
        // Ctrl+Z puts each one's own date back.
        left.FocusList();
        Key(window, Avalonia.Input.Key.Z, RawInputModifiers.Control);
        await Settle(() => File.GetLastWriteTime(notes) == new DateTime(2001, 1, 1) && File.GetLastWriteTime(report) != new DateTime(2020, 5, 6, 7, 8, 9));
        File.SetLastWriteTime(notes, new DateTime(2020, 5, 6, 7, 8, 9));

        // A bad date changes nothing and keeps the window open.
        left.Select("notes.md");
        shown = MainWindow.FindCommand("Properties")!.Run(window, left);
        dialog = await DialogOf(window);
        dialog.GetVisualDescendants().OfType<TextBox>().ElementAt(1).Text = "soon";
        dialog.GetVisualDescendants().OfType<Button>().Single(b => (string?)b.Content == "OK").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(dialog, window.OwnedWindows);
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("Modified isn't a date") == true);
        Assert.Equal(new DateTime(2020, 5, 6, 7, 8, 9), File.GetLastWriteTime(notes));
        dialog.Close();
        await shown;
    }

    [AvaloniaFact]
    public async Task PropertiesEditAShortcut()
    {
        var link = Shortcuts.Create(Path.Combine(Left, "notes.md"), Left);
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await Settle(() => Names(left).Contains(Path.GetFileName(link)));
        left.Select(Path.GetFileName(link));
        var shown = MainWindow.FindCommand("Properties")!.Run(window, left);
        var dialog = await DialogOf(window);
        var boxes = dialog.GetVisualDescendants().OfType<TextBox>().ToList();
        Assert.Contains(boxes, b => string.Equals(b.Text, Path.Combine(Left, "notes.md"), StringComparison.OrdinalIgnoreCase));
        boxes.Single(b => b.PlaceholderText == "Switches passed to the target").Text = "--fast";
        dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => (string?)c.Content == "Run as administrator").IsChecked = true;
        dialog.GetVisualDescendants().OfType<Button>().Single(b => (string?)b.Content == "OK").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await shown;
        var info = Shortcuts.Read(link);
        Assert.Equal("--fast", info.Arguments);
        Assert.True(info.RunAsAdmin);
    }

    [AvaloniaFact]
    public async Task CreateShortcutMakesOneBesideEachPickedItem()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var command = MainWindow.FindCommand("CreateShortcut")!;
        left.Select("report 2.txt");
        Assert.Equal("Create shortcut", command.InMenu!(new MenuSpot(window, left, blank: false))?.Label);
        Assert.Null(command.InMenu(new MenuSpot(window, left, blank: true)));
        left.List.SelectedItems!.Add(left.List.ItemsSource!.Cast<FileRow>().Single(r => r.Name == "photos"));
        await command.Run(window, left);
        await Settle(() => File.Exists(Path.Combine(Left, "report 2.txt - Shortcut.lnk")) && File.Exists(Path.Combine(Left, "photos - Shortcut.lnk")), tries: 200);
    }

    [AvaloniaFact]
    public async Task TaskbarShortcutOpensTheOriginalLinkAndCanBeUndone()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var original = Shortcuts.Create(Path.Combine(Left, "report 2.txt"), Left);
        var icon = Path.Combine(Environment.SystemDirectory, "shell32.dll");
        Shortcuts.Write(original, Shortcuts.Read(original) with { IconFile = icon, IconIndex = 3, Arguments = "one two" });
        var before = File.ReadAllBytes(original);
        await left.Refresh();
        left.Select(Path.GetFileName(original));
        var command = MainWindow.FindCommand("CreateTaskbarShortcut")!;
        await command.Run(window, left);
        var made = Path.Combine(Left, "report 2.txt - Shortcut - Taskbar.lnk");
        Assert.Equal(original, Shortcuts.TaskbarSource(original));
        Assert.Equal(original, Shortcuts.TaskbarSource(made));
        var link = Shortcuts.Read(made);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), link.Target, ignoreCase: true);
        Assert.Equal($"\"{original}\"", link.Arguments);
        Assert.Equal(icon, link.IconFile, ignoreCase: true);
        Assert.Equal(3, link.IconIndex);
        await window.Undo();
        Assert.False(File.Exists(made));
        Assert.Equal(before, File.ReadAllBytes(original));
    }

    [AvaloniaFact]
    public async Task OnBlankSpaceOrATabTheFileCodesMeanTheFolder()
    {
        // Leaves an empty file in the other panel named after whatever {name} stands for.
        var command = new CustomCommand("abc", "Mark", "cmd.exe /c type nul > {other}\\{name}.marker");
        var window = await Open(new AppSettings(Commands: [command]));
        var left = Panel(window, "LeftPanel");
        left.Select("notes.md");
        window.RunCommand(command, left, forFolder: true);
        await Settle(() => File.Exists(Path.Combine(Right, Path.GetFileName(Left) + ".marker")), tries: 200);
        Assert.False(File.Exists(Path.Combine(Right, "notes.md.marker")));

        window.RunCommand(command, left, place: Location.Folder(Path.Combine(Left, "photos")));
        await Settle(() => File.Exists(Path.Combine(Right, "photos.marker")), tries: 200);

        // A tab's menu lists the commands too.
        await left.NewTab(null);
        await Settle(() => TabFaces(left).Count == 2);
        var tab = TabFaces(left)[0];
        tab.ContextMenu!.Open(tab);
        Assert.Contains(tab.ContextMenu.Items.OfType<MenuItem>(), i => (string?)i.Header == "Mark");
        tab.ContextMenu.Close();
    }

    [AvaloniaFact]
    public async Task EachRunsTheCommandOncePerPickedItem()
    {
        // Copies each picked file to the other panel under a new name made from its own.
        var command = new CustomCommand("abc", "Copy each", "cmd.exe /c copy {eachfile} {other}\\{basename}.copy");
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false), Commands: [command]));
        var left = Panel(window, "LeftPanel");
        left.Select("report 2.txt");
        left.List.SelectedItems!.Add(left.List.ItemsSource!.Cast<FileRow>().Single(r => r.Name == "notes.md"));
        window.RunCommand(command, left);
        await Settle(() => File.Exists(Path.Combine(Right, "report 2.copy")) && File.Exists(Path.Combine(Right, "notes.copy")), tries: 200);
        await Settle(() => window.FindControl<TextBlock>("StatusText")!.Text == "Copy each ran for 2 items", tries: 200);
    }

    // Moving rows around used to leave two drawn on top of each other.
    [AvaloniaFact]
    public async Task ReorderingTheMenuKeepsEveryRowInItsOwnPlace()
    {
        var window = await Open();
        var customizing = window.Customize(menu: true);
        var dialog = await DialogOf(window);
        var shown = dialog.FindControl<ListBox>("Shown")!;
        Button Find(string text) => dialog.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text);
        void Click(string text)
        {
            Find(text).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        shown.SelectedIndex = 5;
        Click("Move up");
        Click("Move up");
        Click("Move down");
        Click("Remove →");
        shown.SelectedIndex = 2;
        Click("Move down");
        dialog.FindControl<ListBox>("Hidden")!.SelectedIndex = 1;
        Click("← Add");
        Click("Move up");

        var rows = shown.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsVisible).ToList();
        Assert.Equal(rows.Count, rows.Select(r => r.TranslatePoint(default, shown)!.Value.Y).Distinct().Count());
        Assert.Equal(shown.Items.Count, shown.GetVisualDescendants().OfType<ListBoxItem>().Count(i => i.IsVisible));
    }

    [AvaloniaFact]
    public async Task ACommandThatQuitsWithAnErrorSaysSo()
    {
        var command = new CustomCommand("x", "Broken", "cmd.exe /c exit 3");
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false), Commands: [command]));
        window.RunCommand(command, Panel(window, "LeftPanel"));
        Assert.Equal("Started Broken", window.FindControl<TextBlock>("StatusText")!.Text);
        await Settle(() => window.FindControl<Border>("Notice")!.IsVisible, tries: 100);
        Assert.Contains("exit code 3", window.FindControl<TextBlock>("NoticeText")!.Text);
    }

    [AvaloniaFact]
    public async Task AddingAMenuItemPutsItBelowThePickedOne()
    {
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false),
            Display: new DisplaySettings(Menu: ["Open", "Edit", "Paste"])));
        var customizing = window.Customize(menu: true);
        var dialog = await DialogOf(window);
        var shown = dialog.FindControl<ListBox>("Shown")!;
        var available = dialog.FindControl<ListBox>("Hidden")!;
        shown.SelectedIndex = 0;
        available.SelectedItem = available.Items.OfType<ListBoxItem>().Single(i => (string)i.Tag! == "Rename");
        dialog.FindControl<Button>("AddButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["Open", "Rename", "Edit", "Paste"], shown.Items.OfType<ListBoxItem>().Select(i => (string)i.Tag!));
        dialog.Close();
        await customizing;
        // Cancelled, so nothing changed.
        Assert.Equal(["Open", "Edit", "Paste"], window.Settings.Display!.Menu!);
    }

    [AvaloniaFact]
    public async Task TabsOpenSwitchAndCloseEachWithItsOwnHistory()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var strip = left.FindControl<Border>("TabsTop")!;
        Assert.False(strip.IsVisible);

        Key(window, Avalonia.Input.Key.T, RawInputModifiers.Control);
        await Settle(() => left.TabCount == 2 && left.ShowingTab == 1 && strip.IsVisible);
        Assert.Equal(Left, left.Location.Path);

        // The new tab goes into photos; the first tab stays put and has no history of it.
        left.Select("photos");
        await left.OpenCurrent();
        await Settle(() => left.Location.Path == Path.Combine(Left, "photos"));
        Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Control);
        await Settle(() => left.ShowingTab == 0 && left.Location.Path == Left);
        await left.GoBack();
        Assert.Equal(Left, left.Location.Path);
        Assert.Equal([Left, Path.Combine(Left, "photos")], left.TabLocations.Select(l => l.Path));

        // Its tab reads "photos", and Ctrl+Shift+Tab goes back to it with its history intact.
        Assert.Contains(strip.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "photos");
        Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        await Settle(() => left.ShowingTab == 1 && left.Location.Path == Path.Combine(Left, "photos"));
        await left.GoBack();
        await Settle(() => left.Location.Path == Left);

        await left.NewTab();
        Key(window, Avalonia.Input.Key.F4, RawInputModifiers.Control);
        await Settle(() => left.TabCount == 2);
        Key(window, Avalonia.Input.Key.W, RawInputModifiers.Control);
        await Settle(() => left.TabCount == 1 && !strip.IsVisible);
        // The last tab stays.
        Key(window, Avalonia.Input.Key.W, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, left.TabCount);
    }

    [AvaloniaFact]
    public async Task TabsThatDontFitScrollWithArrowsNotABar()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        for (var i = 0; i < 2; i++) await left.NewTab();
        Dispatcher.UIThread.RunJobs();
        var strip = left.FindControl<Border>("TabsTop")!;
        var viewer = strip.GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden, viewer.HorizontalScrollBarVisibility);
        Button Arrow(string text) => strip.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text);
        // Three tabs fit: no arrows.
        await Settle(() => viewer.Viewport.Width > 0);
        Assert.False(Arrow("›").IsVisible);

        for (var i = 0; i < 25; i++) await left.NewTab();
        await left.SwitchTab(0);
        Dispatcher.UIThread.RunJobs();
        viewer = strip.GetVisualDescendants().OfType<ScrollViewer>().Single();
        await Settle(() => Arrow("›").IsVisible && viewer.Extent.Width > viewer.Viewport.Width);
        Assert.False(Arrow("‹").IsEnabled);
        Assert.True(Arrow("›").IsEnabled);
        Arrow("›").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => viewer.Offset.X > 0 && Arrow("‹").IsEnabled);

        // Switching to the last tab scrolls it into sight.
        await left.SwitchTab(left.TabCount - 1);
        Dispatcher.UIThread.RunJobs();
        viewer = strip.GetVisualDescendants().OfType<ScrollViewer>().Single();
        await Settle(() => TabFaces(left)[^1].Bounds is { Width: > 0 } last
            && last.Left >= viewer.Offset.X && last.Right <= viewer.Offset.X + viewer.Viewport.Width + 1);
    }

    [AvaloniaFact]
    public async Task QuickOpenPicksTheFolderUsedBeforeThisOne()
    {
        // Favorites are listed first, so the pick has to skip past them.
        var window = await Open(new AppSettings(Favorites: [Right], DefaultFavoritesAdded: true));
        var left = Panel(window, "LeftPanel");
        var photos = Path.Combine(Left, "photos");
        await left.Navigate(Location.Folder(photos));
        await left.Navigate(Location.Folder(Left));
        QuickOpenItem? Picked(QuickOpenDialog dialog) => dialog.GetLogicalDescendants().OfType<ListBox>().Single().SelectedItem as QuickOpenItem;
        Assert.Equal(photos, Picked(new QuickOpenDialog(window.Settings, left.Location))?.Path);
        // And from there, back again.
        await left.Navigate(Location.Folder(photos));
        Assert.Equal(Left, Picked(new QuickOpenDialog(window.Settings, left.Location))?.Path);
    }

    // The strip's tabs, left to right.
    private static List<Border> TabFaces(FilePanel panel) =>
        panel.FindControl<Border>("TabsTop")!.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault()
            ?.Children.OfType<Border>().ToList() ?? [];

    [AvaloniaFact]
    public async Task DraggingATabMovesItAndAClickStillPicksIt()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var photos = Location.Folder(Path.Combine(Left, "photos"));
        await left.NewTab(photos);
        await left.NewTab(Location.Folder(Right));
        await Settle(() => left.TabCount == 3 && TabFaces(left).Count == 3);

        // The first tab dragged past the last one ends up last; nothing else changes.
        var faces = TabFaces(left);
        var from = faces[0].TranslatePoint(new Point(8, 8), window)!.Value;
        var to = faces[2].TranslatePoint(new Point(faces[2].Bounds.Width - 4, 8), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(new Point(from.X + 20, from.Y));
        window.MouseMove(to);
        // While dragging, the tab follows the mouse and the ones it passed slide back to make room.
        Dispatcher.UIThread.RunJobs();
        Assert.True(faces[0].RenderTransform is Avalonia.Media.TranslateTransform { X: > 0 });
        Assert.True(faces[2].RenderTransform is Avalonia.Media.TranslateTransform { X: < 0 });
        if (Environment.GetEnvironmentVariable("SP_SHOTS") is { } shots) window.CaptureRenderedFrame()?.Save(Path.Combine(shots, "tab-drag.png"), PngBitmapEncoderOptions.Default);
        window.MouseUp(to, MouseButton.Left);
        await Settle(() => left.TabLocations[2].Path == Left);
        Assert.Equal([Path.Combine(Left, "photos"), Right, Left], left.TabLocations.Select(l => l.Path));
        Assert.Equal(Right, left.Location.Path);

        // A click without dragging picks the tab.
        var first = TabFaces(left)[0].TranslatePoint(new Point(8, 8), window)!.Value;
        window.MouseDown(first, MouseButton.Left);
        window.MouseUp(first, MouseButton.Left);
        await Settle(() => left.ShowingTab == 0 && left.Location.Path == Path.Combine(Left, "photos"));
    }

    // A wide tab gets past a narrow one at either end of the strip.
    [AvaloniaFact]
    public async Task AWideTabDragsPastANarrowOneAtTheEnds()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var wide = Path.Combine(Left, "a folder with a rather long name");
        Directory.CreateDirectory(wide);
        await left.NewTab(Location.Folder(Right));
        await left.NewTab(Location.Folder(wide));
        await Settle(() => left.TabCount == 3 && TabFaces(left).Count == 3);

        void Drag(Border face, double by, string? shot = null)
        {
            var from = face.TranslatePoint(new Point(face.Bounds.Width / 2, 8), window)!.Value;
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(new Point(from.X + Math.Sign(by) * 20, from.Y));
            window.MouseMove(new Point(from.X + by, from.Y));
            Dispatcher.UIThread.RunJobs();
            // Mid-drag, every tab it passed has slid over by its width: none left underneath it.
            var faces = TabFaces(left);
            foreach (var other in faces.Where(f => f != face))
                Assert.True(other.RenderTransform is Avalonia.Media.TranslateTransform t && Math.Abs(Math.Abs(t.X) - face.Bounds.Width - 2) < 0.5);
            if (shot != null && Environment.GetEnvironmentVariable("SP_SHOTS") is { } shots) window.CaptureRenderedFrame()?.Save(Path.Combine(shots, shot), PngBitmapEncoderOptions.Default);
            window.MouseUp(new Point(from.X + by, from.Y), MouseButton.Left);
        }
        Drag(TabFaces(left)[2], -600, "tab-wide-front.png");
        await Settle(() => left.TabLocations[0].Path == wide);
        Drag(TabFaces(left)[0], 600);
        await Settle(() => left.TabLocations[2].Path == wide);
    }

    [AvaloniaFact]
    public async Task FilesDroppedOnATabGoIntoItsFolder()
    {
        var window = await Open();
        var right = Panel(window, "RightPanel");
        await right.NewTab(Location.Folder(Path.Combine(Left, "photos")));
        await right.NewTab(Location.Folder(Right));
        await Settle(() => right.TabCount == 3 && TabFaces(right).Count == 3);
        var report = Path.Combine(Left, "report 2.txt");
        var file = await window.StorageProvider.TryGetFileFromPathAsync(new Uri(report));
        void Drop(Border face, KeyModifiers keys)
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateFile(file!));
            face.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, face, new Point(5, 5), keys));
        }

        // Ctrl copies into the photos tab, which isn't the one showing.
        Drop(TabFaces(right)[1], KeyModifiers.Control);
        await Settle(() => File.Exists(Path.Combine(Left, "photos", "report 2.txt")), tries: 200);
        Assert.True(File.Exists(report));
        Assert.Equal(Right, right.Location.Path);

        // A plain drop asks, the same as on the list.
        Drop(TabFaces(right)[0], KeyModifiers.None);
        Assert.Equal(["Copy here", "Move here", "Create shortcut here", "Cancel"], right.DropMenu!.Items.OfType<MenuItem>().Select(i => i.Header as string));
        right.DropMenu.Items.OfType<MenuItem>().Single(i => i.Header as string == "Cancel")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
    }

    // Shortcuts read the same everywhere: "Del" and "Enter", not Avalonia's "Delete" and "Return", and keys it can't
    // name itself (Backspace, \\, Ctrl+=) still show.
    [AvaloniaFact]
    public async Task MenuShortcutsAreWrittenOneWay()
    {
        var window = await Open(new AppSettings(Display: new DisplaySettings(Menu: ["Open", "Delete", "Up", "Root", "Mirror"])));
        var left = Panel(window, "LeftPanel");
        left.Select("notes.md");
        var menu = window.ShowContextMenu(left, left.List);
        await Settle(() => menu.Items.OfType<MenuItem>().All(i => i.Bounds.Height > 0));
        string? Keys(string header) => menu.Items.OfType<MenuItem>().Single(i => i.Header as string == header)
            .GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_InputGestureText").Text;
        Assert.Equal("Enter", Keys("Open"));
        Assert.Equal("Del", Keys("Delete"));
        menu.Close();
        left.List.SelectedItems.Clear();
        menu = window.ShowContextMenu(left, left.List, blank: true);
        await Settle(() => menu.Items.OfType<MenuItem>().All(i => i.Bounds.Height > 0));
        Assert.Equal("Backspace", Keys("Up a folder"));
        Assert.Equal("\\", Keys("Root of the drive"));
        Assert.Equal("Ctrl+=", Keys("Same folder in the other panel"));
        menu.Close();

        foreach (var (typed, shown) in new[] { ("Delete", "Del"), ("Shift+Delete", "Shift+Del"), ("Return", "Enter"), ("Ctrl+OemComma", "Ctrl+,"),
            ("ctrl+shift+e", "Ctrl+Shift+E"), ("Alt+Left", "Alt+Left"), ("Ctrl+1", "Ctrl+1"), ("Ctrl+\\", "Ctrl+\\") })
        {
            Assert.Equal(shown, CustomCommands.KeyText(typed));
            Assert.True(MainWindow.ShortcutsMatch(typed, shown));
        }
        Assert.Null(CustomCommands.ParseKeys("Ctrl+Nope"));
    }

    // Customize offers no ready-made dropdowns, for the menu or the toolbar; their choices are there one by one.
    [Fact]
    public void NoReadyMadeDropdownsAreOffered()
    {
        foreach (var all in new[] { MenuItems.All, ToolbarItems.All })
        {
            Assert.DoesNotContain(all, MenuItems.IsSplit);
            Assert.Contains("Open", all);
            Assert.Contains("CopyAs", all);
        }
    }

    // Commands about the folder or the panel stay out of a file's menu; blank space and an empty pick still have them.
    [AvaloniaFact]
    public async Task FolderCommandsOnlyShowForTheFolder()
    {
        var window = await Open(new AppSettings(Display: new DisplaySettings(Menu: ["Rename", "Refresh", "SelectAll", "NewFolder", "Paste", "Undo"])));
        var left = Panel(window, "LeftPanel");
        List<string> Labels(ContextMenu m) => m.Items.OfType<MenuItem>().Select(i => i.Header as string).OfType<string>().ToList();
        left.Select("notes.md");
        var menu = window.ShowContextMenu(left, left.List);
        Assert.Equal(["Rename"], Labels(menu).Where(l => l != "Customize this menu…"));
        menu.Close();
        left.List.SelectedItems.Clear();
        menu = window.ShowContextMenu(left, left.List, blank: true);
        Assert.Equal(["Refresh", "Select all", "New folder", "Paste"], Labels(menu).Where(l => l != "Customize this menu…"));
        menu.Close();
    }

    // A copy that can't do files in use doesn't stop or ask: it lists them at the end, checked, and retries the ones
    // still checked.
    [AvaloniaFact]
    public async Task ACopyListsWhatFailedAndRetriesTheCheckedOnes()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var held = new[] { "notes.md", "report 2.txt" }.Select(n => new FileStream(Path.Combine(Left, n), FileMode.Open, FileAccess.ReadWrite, FileShare.None)).ToList();
        left.Select("notes.md");
        left.List.SelectedItems!.Add(left.List.ItemsSource!.Cast<FileRow>().Single(r => r.Name == "report 2.txt"));
        var copying = MainWindow.FindCommand("CopyToOther")!.Run(window, left);
        var dialog = await DialogOf(window);
        var texts = dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("notes.md", texts);
        Assert.Contains("report 2.txt", texts);
        Assert.Contains("In use", texts);
        var boxes = dialog.GetVisualDescendants().OfType<CheckBox>().Where(b => b.Content == null).ToList();
        Assert.Equal(2, boxes.Count);
        Assert.All(boxes, b => Assert.True(b.IsChecked));
        Button Retry() => dialog.GetVisualDescendants().OfType<Button>().Single(b => (b.Content as string ?? "").StartsWith("Retry"));
        Assert.Equal("Retry all", Retry().Content);
        boxes[1].IsChecked = false;
        Assert.Equal("Retry 1", Retry().Content);
        Assert.Null(dialog.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Content as string == "All").IsChecked);
        held.ForEach(h => h.Dispose());
        Retry().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await copying;
        await Settle(() => File.Exists(Path.Combine(Right, "notes.md")));
        Assert.False(File.Exists(Path.Combine(Right, "report 2.txt")));
    }

    // Customize can be resized, and opens again where it was left and at that size. That's this PC's, not exported.
    [AvaloniaFact]
    public async Task CustomizeRemembersItsSizeAndPlace()
    {
        var window = await Open();
        var customizing = window.Customize(menu: true);
        var dialog = await DialogOf(window);
        Assert.True(dialog.CanResize);
        dialog.Width = 900;
        dialog.Height = 560;
        dialog.Position = new PixelPoint(120, 80);
        await Settle(() => dialog.ClientSize.Width == 900);
        dialog.Close();
        await customizing;
        Assert.Equal(new DialogBounds(120, 80, 900, 560), window.Settings.CustomizeWindow);

        customizing = window.Customize(menu: false);
        dialog = await DialogOf(window);
        await Settle(() => dialog.ClientSize.Width > 0);
        Assert.Equal(900, dialog.Width);
        Assert.Equal(560, dialog.Height);
        Assert.Equal(new PixelPoint(120, 80), dialog.Position);
        dialog.Close();
        await customizing;

        Assert.DoesNotContain("CustomizeWindow\":{", SettingsTransfer.Export(window.Settings, new SettingsParts(), "{}").Replace(" ", ""));
    }

    [AvaloniaFact]
    public async Task TheMenusButtonLineDoesNotKeepRoomForIconsAndShortcuts()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        left.Select("photos");
        var menu = window.ShowContextMenu(left, left.List);
        var row = menu.Items.OfType<MenuItem>().First(i => i.Classes.Contains("buttons"));
        await Settle(() => row.Bounds.Width > 0);
        var root = row.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_LayoutRoot");
        var header = row.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First(c => c.Name == "PART_HeaderPresenter");
        // Only the item's own padding around the buttons (less what the line is pulled out by, to line up with the
        // items' icons); the shortcut column (Ctrl+Shift+C here) isn't added on.
        Assert.Equal(row.Bounds.Width - root.Padding.Left - root.Padding.Right - header.Margin.Left, header.Bounds.Width, 1);
        menu.Close();
    }

    // Built-in items carry their toolbar icon. The line of buttons shows labels, icons or both, as set.
    [AvaloniaFact]
    public async Task MenuItemsHaveIconsAndButtonsShowWhatsSet()
    {
        foreach (var look in new[] { ButtonLook.Labels, ButtonLook.Icons, ButtonLook.Both })
        {
            var window = await Open(new AppSettings(Display: new DisplaySettings(Menu: ["Copy", "Group:CopyToOther|Cut"], MenuButtons: look)));
            var left = Panel(window, "LeftPanel");
            left.Select("photos");
            var menu = window.ShowContextMenu(left, left.List);
            Assert.IsType<Avalonia.Controls.Shapes.Path>(menu.Items.OfType<MenuItem>().Single(i => i.Header as string == "Copy").Icon);
            var copy = menu.Items.OfType<MenuItem>().Single(i => i.Classes.Contains("buttons")).GetLogicalDescendants().OfType<Button>().First();
            Assert.Equal(look != ButtonLook.Icons ? "Copy" : null, Label(copy));
            Assert.Equal(look != ButtonLook.Labels, copy.GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any());
            menu.Close();
            window.Close();
        }
    }

    // Each line of buttons has its own look, kept in its saved entry; the Customize window edits it.
    [AvaloniaFact]
    public async Task MovingRowsKeepsThemOnScreen()
    {
        var window = await Open(new AppSettings(Display: new DisplaySettings(Menu: ["Group:Cut|Paste", "Rename", "Delete"])));
        var customizing = window.Customize(menu: true);
        var dialog = (CustomizeDialog)await DialogOf(window);
        void Shown(ListBox list)
        {
            Dispatcher.UIThread.RunJobs();
            Assert.All(list.Items.OfType<ListBoxItem>(), i => Assert.NotNull(i.GetVisualParent()));
        }

        // The main list.
        var shown = dialog.FindControl<ListBox>("Shown")!;
        shown.SelectedItem = shown.Items[2];
        dialog.FindControl<Button>("UpButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Delete", ((ListBoxItem)shown.Items[1]!).Tag);
        Shown(shown);

        // The group's own window.
        shown.SelectedItem = shown.Items[0];
        dialog.FindControl<Button>("EditGroupButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => dialog.OwnedWindows.Count == 1);
        var editor = dialog.OwnedWindows[0];
        var buttons = editor.GetLogicalDescendants().OfType<ListBox>().First();
        Button Find(string text) => editor.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == text);
        buttons.SelectedIndex = 1;
        Find("Move up").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["Paste", "Cut"], buttons.Items.OfType<ListBoxItem>().Select(i => (string)i.Tag!));
        Assert.Equal(0, buttons.SelectedIndex);
        Shown(buttons);
        Find("Move down").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["Cut", "Paste"], buttons.Items.OfType<ListBoxItem>().Select(i => (string)i.Tag!));
        Shown(buttons);
        editor.Close();
        dialog.Close();
    }

    [AvaloniaFact]
    public async Task EachGroupHasItsOwnLookAndCanBeEdited()
    {
        Assert.Equal("Group[Icons]:Command:bash|Cut", MenuItems.Group(["Command:bash", "Cut"], ButtonLook.Icons));
        Assert.Equal(["Command:bash", "Cut"], MenuItems.Members("Group[Icons]:Command:bash|Cut"));
        Assert.Equal(ButtonLook.Icons, MenuItems.LookOf("Group[Icons]:Command:bash|Cut"));
        Assert.Null(MenuItems.LookOf("Group:Copy|Cut"));
        Assert.Equal(["Group[Labels]:Copy|Cut"], MenuItems.Parse(["Group[Labels]:Copy|Cut"], null));
        // A damaged header isn't a group; an unknown look is no look; numbers aren't looks.
        Assert.False(MenuItems.IsGroup("Group[Icons"));
        Assert.Empty(MenuItems.Parse(["Group[Icons"], null));
        Assert.Null(MenuItems.LookOf("Group[Fancy]:Copy|Cut"));
        Assert.Null(MenuItems.LookOf("Group[1]:Copy|Cut"));
        // Merging takes the first group's look, even when that's none of its own.
        Assert.Null(MenuItems.LookOf(MenuItems.Group(["Copy"], null)));

        // Side by side in the menu: one group icons only, one with no look of its own (icons and labels).
        var window = await Open(new AppSettings(Display: new DisplaySettings(Menu: ["Group[Icons]:Copy|Cut", "Group:Paste|CopyPath"])));
        var left = Panel(window, "LeftPanel");
        left.Select("photos");
        var menu = window.ShowContextMenu(left, left.List);
        var rows = menu.Items.OfType<MenuItem>().Where(i => i.Classes.Contains("buttons")).ToList();
        Button First(MenuItem row) => row.GetLogicalDescendants().OfType<Button>().First();
        Assert.Null(Label(First(rows[0])));
        Assert.True(First(rows[0]).GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any());
        // Paste is about the folder, so on a picked row the group starts with Copy path.
        Assert.Equal("Copy path", Label(First(rows[1])));
        Assert.True(First(rows[1]).GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any());
        menu.Close();

        // Edited in the Customize window: reordered, one taken out, icons only.
        var customizing = window.Customize(menu: true);
        var dialog = (CustomizeDialog)await DialogOf(window);
        var shown = dialog.FindControl<ListBox>("Shown")!;
        var available = dialog.FindControl<ListBox>("Hidden")!;
        List<string> Tags(ListBox list) => list.Items.OfType<ListBoxItem>().Select(i => (string)i.Tag!).ToList();
        var group = (ListBoxItem)shown.Items[1]!;
        shown.SelectedItem = group;
        Assert.True(dialog.FindControl<Button>("EditGroupButton")!.IsEnabled);
        dialog.EditGroup(group, ["CopyPath"], ButtonLook.Icons);
        // One button left is a plain item; the other goes back to Available.
        Assert.Equal(["Group[Icons]:Copy|Cut", "CopyPath"], Tags(shown));
        Assert.Contains("Paste", Tags(available));
        // Merging a plain item into a group keeps the group's look.
        shown.SelectedItems!.Clear();
        shown.SelectedItems.Add(shown.Items[0]);
        shown.SelectedItems.Add(shown.Items[1]);
        dialog.FindControl<Button>("GroupButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["Group[Icons]:Copy|Cut|CopyPath"], Tags(shown));
        Assert.EndsWith("icons only", CustomizeDialog.TextOf((ListBoxItem)shown.Items[0]!));
        dialog.EditGroup((ListBoxItem)shown.Items[0]!, ["CopyPath", "Copy"], ButtonLook.Both);
        Assert.Equal(["Group[Both]:CopyPath|Copy"], Tags(shown));
        dialog.Close();
        await customizing;

        // A group without a look merged with one that has one: the first group's (none) is kept.
        var merging = new CustomizeDialog(true, ["Group:Copy|Cut", "Group[Icons]:Paste|CopyPath"], []);
        var list = merging.FindControl<ListBox>("Shown")!;
        list.SelectedItems!.Add(list.Items[0]);
        list.SelectedItems.Add(list.Items[1]);
        merging.FindControl<Button>("GroupButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["Group:Copy|Cut|Paste|CopyPath"], Tags(list));
    }

    [AvaloniaFact]
    public async Task PathBoxCompletesRecentFoldersAndOpensTheSelectedMatch()
    {
        var photos = Path.Combine(Left, "photos");
        var window = await Open(new AppSettings(RecentFolders: [photos]));
        var left = Panel(window, "LeftPanel");
        var box = left.FindControl<TextBox>("PathBox")!;
        var popup = left.FindControl<Avalonia.Controls.Primitives.Popup>("PathPopup")!;
        box.Focus();
        box.Text = Path.Combine(Left, "PH");
        box.CaretIndex = box.Text.Length;
        await Settle(() => popup.IsOpen);
        Key(window, Avalonia.Input.Key.Tab);
        Assert.Equal(photos, box.Text);
        Assert.False(popup.IsOpen);
        Assert.True(box.IsFocused);
        Assert.Equal(Left, left.Location.Path);
        Key(window, Avalonia.Input.Key.Back);
        await Settle(() => popup.IsOpen);
        Key(window, Avalonia.Input.Key.Down);
        Key(window, Avalonia.Input.Key.Enter);
        await Settle(() => left.Location.Path == Path.Combine(Left, "photos"));
        Assert.False(popup.IsOpen);
    }

    [AvaloniaFact]
    public async Task PathBoxKeepsRecentPathsInOrderAndEscapeKeepsTheTypedPath()
    {
        string[] recent = [@"\\sp-test-host\docs", @"\\sp-test-host\archive"];
        var window = await Open(new AppSettings(RecentFolders: recent));
        var left = Panel(window, "LeftPanel");
        var box = left.FindControl<TextBox>("PathBox")!;
        var popup = left.FindControl<Avalonia.Controls.Primitives.Popup>("PathPopup")!;
        box.Focus();
        box.Text = Path.Combine(Left, "pho");
        Assert.False(popup.IsOpen);
        box.Text = @"\\";
        box.CaretIndex = box.Text.Length;
        await Settle(() => popup.IsOpen);
        Assert.Equal(recent, left.FindControl<ListBox>("PathMatches")!.Items.Cast<string>());
        Key(window, Avalonia.Input.Key.Escape);
        Assert.False(popup.IsOpen);
        Assert.Equal(@"\\", box.Text);
        Assert.True(box.IsFocused);
    }

    // The folder box shows its path trimmed in the middle until it's typed in; the star lists favorites, then the drives.
    [AvaloniaFact]
    public async Task ThePathTrimsInTheMiddleAndTheStarListsDrives()
    {
        var window = await Open(new AppSettings(Favorites: [Left], DefaultFavoritesAdded: true));
        var left = Panel(window, "LeftPanel");
        var box = left.FindControl<TextBox>("PathBox")!;
        var label = left.FindControl<TextBlock>("PathLabel")!;
        Assert.Equal((Left, true, Avalonia.Media.TextTrimming.PathSegmentEllipsis), (label.Text, label.IsVisible, label.TextTrimming));
        box.Focus();
        Assert.False(label.IsVisible);
        Assert.Equal(Left, box.Text);
        left.FocusList();
        Assert.True(label.IsVisible);

        Assert.Contains("Drives", ToolbarItems.Parse(null, null));
        Assert.DoesNotContain("Favorites", ToolbarItems.All);
        // A saved star turns into Locations, once.
        Assert.Equal(["Drives", ToolbarItems.Path], ToolbarItems.Parse(["Drives", ToolbarItems.Path, "Favorites"], null));
        Assert.Equal(["Drives", ToolbarItems.Path], ToolbarItems.Parse(["Favorites", ToolbarItems.Path], null));
        var menu = left.FavoritesMenu(Core.FolderListing.Drives())!;
        var names = menu.Items.Select(i => i switch
        {
            Separator => "-",
            MenuItem { Header: Panel p } => p.GetLogicalDescendants().OfType<TextBlock>().First().Text,
            MenuItem m => m.Header as string,
            _ => "?"
        }).ToList();
        // Drives first, then the favorites, then editing them; the drives button opens the same list.
        var network = names.IndexOf("Network");
        var favorite = names.IndexOf(Path.GetFileName(Left));
        Assert.True(network >= 0 && network < names.IndexOf("All drives") && names.IndexOf("All drives") < favorite, string.Join(" / ", names));
        Assert.Equal(["-", "Edit favorites…"], names.TakeLast(2));
    }

    [AvaloniaFact]
    public async Task AFolderOpensInANewTabFromTheMenu()
    {
        var window = await Open(new AppSettings(Display: new DisplaySettings(Menu: ["NewTab"])));
        var left = Panel(window, "LeftPanel");
        left.Select("photos");
        var menu = window.ShowContextMenu(left, left.List);
        var item = menu.Items.OfType<MenuItem>().Single(i => i.Header as string == "Open in a new tab");
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await Settle(() => left.TabCount == 2 && left.Location.Path == Path.Combine(Left, "photos"));
        menu.Close();

        menu = window.ShowContextMenu(left, left.List, blank: true);
        Assert.Contains(menu.Items.OfType<MenuItem>(), i => i.Header as string == "New tab");
        menu.Close();
    }

    [AvaloniaFact]
    public async Task TabsBetweenThePanelsShareOneUprightBar()
    {
        var window = await Open(new AppSettings(Display: new DisplaySettings(Tabs: TabPlacement.Center)));
        var left = Panel(window, "LeftPanel");
        var right = Panel(window, "RightPanel");
        var bar = window.FindControl<Border>("SharedTabs")!;
        await left.NewTab();
        await Settle(() => bar.IsVisible);
        Assert.False(left.FindControl<Border>("TabsTop")!.IsVisible);
        await right.NewTab(Location.Folder(Path.Combine(Left, "photos")));
        await Settle(() => bar.GetVisualDescendants().OfType<LayoutTransformControl>().Count() == 4);

        // The left panel's two tabs come first, then the right panel's, all standing up.
        var tabs = bar.GetVisualDescendants().OfType<LayoutTransformControl>().ToList();
        Assert.True(tabs[0].Bounds.Height > tabs[0].Bounds.Width);
        Assert.Equal("photos", tabs[3].GetVisualDescendants().OfType<TextBlock>().First().Text);

        // Picking one of the right panel's tabs makes the right panel the one in use.
        window.SetActive(left);
        var point = tabs[2].TranslatePoint(new Point(8, 20), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        await Settle(() => window.Active == right && right.Location.Path == Right);

        // Back to one tab each and the bar goes away.
        await left.CloseTab();
        await right.CloseTab();
        await Settle(() => !bar.IsVisible);
    }

    [AvaloniaFact]
    public async Task TabMenuCopiesTheClickedFolderWithoutSwitchingTabs()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await left.NewTab(Location.Folder(Right));
        await Settle(() => TabFaces(left).Count == 2 && left.ShowingTab == 1);
        var items = TabFaces(left)[0].ContextMenu!.Items.OfType<MenuItem>();
        void Click(string label) => items.Single(i => i.IsVisible && (string?)i.Header == label)
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

        Click("Copy path");
        Assert.Equal(Left, await window.Clipboard!.TryGetTextAsync());
        Click("Copy name");
        Assert.Equal(Path.GetFileName(Left), await window.Clipboard!.TryGetTextAsync());
        Assert.Equal(1, left.ShowingTab);
    }

    [AvaloniaFact]
    public async Task OnlyADrivesTabOffersTheDrivesProperties()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var drive = Path.GetPathRoot(Left)!;
        await left.NewTab(Location.Folder(drive));
        await Settle(() => TabFaces(left).Count == 2);
        List<string?> Labels(int index)
        {
            var menu = TabFaces(left)[index].ContextMenu!;
            menu.Open(TabFaces(left)[index]);
            var labels = menu.Items.OfType<MenuItem>().Select(i => i.Header as string).ToList();
            menu.Close();
            return labels;
        }
        var folder = Labels(0);
        Assert.Contains("Properties", folder);
        Assert.DoesNotContain(drive[..2] + " properties", folder);
        var root = Labels(1);
        Assert.Contains(drive[..2] + " properties", root);
        Assert.DoesNotContain("Properties", root);
    }

    [AvaloniaFact]
    public async Task APinnedTabStaysOnItsFolderAndKeepsToTheFront()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var photos = Path.Combine(Left, "photos");
        await left.NewTab(Location.Folder(Right));
        await Settle(() => left.TabCount == 2 && left.ShowingTab == 1);

        // Pinning the second tab (Ctrl+Shift+P) moves it to the front, and the strip shows even with one tab.
        Key(window, Avalonia.Input.Key.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        await Settle(() => left.ShowingTab == 0 && left.Pinned);
        Assert.Equal([Right, Left], left.TabLocations.Select(l => l.Path));

        // Ctrl+W leaves it alone.
        Key(window, Avalonia.Input.Key.W, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, left.TabCount);

        // Going into a folder from it opens a new tab after the pinned ones; the pinned tab stays put.
        await left.NextTab(1);
        await Settle(() => left.ShowingTab == 1 && left.Location.Path == Left);
        left.TogglePin();
        await Settle(() => left.ShowingTab == 1 && left.Pinned);
        left.Select("photos");
        await left.OpenCurrent();
        await Settle(() => left.TabCount == 3 && left.Location.Path == photos);
        Assert.Equal([Right, Left, photos], left.TabLocations.Select(l => l.Path));
        Assert.Equal(2, left.ShowingTab);

        // A dragged unpinned tab can't go before the pinned ones.
        var faces = TabFaces(left);
        var from = faces[2].TranslatePoint(new Point(8, 8), window)!.Value;
        var to = faces[0].TranslatePoint(new Point(4, 8), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(new Point(from.X - 20, from.Y));
        window.MouseMove(to);
        window.MouseUp(to, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([Right, Left, photos], left.TabLocations.Select(l => l.Path));

        // Pins are remembered, even with a single pinned tab.
        Key(window, Avalonia.Input.Key.W, RawInputModifiers.Control);
        await Settle(() => left.TabCount == 2);
        await left.NextTab(1);
        left.TogglePin();
        await left.NextTab(1);
        await Settle(() => left.TabCount == 2 && left.Pinned);
        window.SavePanels();
        var saved = AppSettings.Read(SettingsFile).Left!;
        Assert.Equal([true, false], saved.Tabs!.Select(t => t.Pinned));

        var again = new MainWindow(null, null, SettingsFile);
        _windows.Add(again);
        again.Show();
        var restored = Panel(again, "LeftPanel");
        await Settle(() => restored.TabCount == 2);
        await restored.NextTab(0);
        Assert.Equal(saved.Tabs!.Select(t => t.Path), restored.TabLocations.Select(l => l.Path));
    }

    [AvaloniaFact]
    public async Task TabsAreRememberedAndSwapWithTheirPanel()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var right = Panel(window, "RightPanel");
        await left.NewTab(Location.Folder(Path.Combine(Left, "photos")));
        await Settle(() => left.TabCount == 2);

        await window.SwapPanels();
        await Settle(() => right.TabCount == 2 && left.TabCount == 1);
        Assert.Equal(Path.Combine(Left, "photos"), right.Location.Path);
        Assert.Equal(Right, left.Location.Path);

        window.SavePanels();
        var saved = AppSettings.Read(SettingsFile).Right!;
        Assert.Equal([Left, Path.Combine(Left, "photos")], saved.Tabs!.Select(t => t.Path));
        Assert.Equal(1, saved.ActiveTab);
        Assert.Null(AppSettings.Read(SettingsFile).Left!.Tabs);

        // A fresh start brings them back, on the tab that was showing.
        var again = new MainWindow(null, null, SettingsFile);
        _windows.Add(again);
        again.Show();
        var restored = Panel(again, "RightPanel");
        await Settle(() => restored.Location.Path == Path.Combine(Left, "photos"));
        Assert.Equal(2, restored.TabCount);
        Assert.Equal(1, restored.ShowingTab);
        await restored.NextTab(1);
        await Settle(() => restored.Location.Path == Left);
    }

    [AvaloniaFact]
    public async Task APlainDropAsksWhetherToCopyOrMove()
    {
        var window = await Open();
        var right = Panel(window, "RightPanel");
        var report = Path.Combine(Left, "report 2.txt");
        var file = await window.StorageProvider.TryGetFileFromPathAsync(new Uri(report));
        Assert.NotNull(file);
        void Drop(KeyModifiers keys)
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateFile(file));
            right.List.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, right.List, new Point(5, 5), keys));
        }
        MenuItem Choice(string header) => right.DropMenu!.Items.OfType<MenuItem>().Single(i => i.Header as string == header);

        // Cancel leaves it where it is.
        Drop(KeyModifiers.None);
        Assert.Equal(["Copy here", "Move here", "Create shortcut here", "Cancel"], right.DropMenu!.Items.OfType<MenuItem>().Select(i => i.Header as string));
        Choice("Cancel").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await Settle(() => true);
        Assert.True(File.Exists(report));
        Assert.False(File.Exists(Path.Combine(Right, "report 2.txt")));

        // A shortcut, named the way Explorer names them, and a second one doesn't replace the first.
        for (var i = 0; i < 2; i++)
        {
            Drop(KeyModifiers.None);
            Choice("Create shortcut here").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        }
        await Settle(() => File.Exists(Path.Combine(Right, "report 2.txt - Shortcut.lnk")) && File.Exists(Path.Combine(Right, "report 2.txt - Shortcut (2).lnk")), tries: 200);
        Assert.Equal(report, Shortcuts.Read(Path.Combine(Right, "report 2.txt - Shortcut.lnk")).Target, ignoreCase: true);

        Drop(KeyModifiers.None);
        Choice("Move here").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await Settle(() => File.Exists(Path.Combine(Right, "report 2.txt")) && !File.Exists(report), tries: 200);

        // Ctrl copies without asking.
        File.Move(Path.Combine(Right, "report 2.txt"), report);
        var menu = right.DropMenu;
        Drop(KeyModifiers.Control);
        await Settle(() => File.Exists(Path.Combine(Right, "report 2.txt")), tries: 200);
        Assert.True(File.Exists(report));
        Assert.Same(menu, right.DropMenu);
    }

    [AvaloniaFact]
    public async Task CopyingADropIntoItsOwnFolderAsksForAName()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var file = await window.StorageProvider.TryGetFileFromPathAsync(new Uri(Path.Combine(Left, "notes.md")));
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(file!));
        left.List.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, left.List, new Point(5, 5), KeyModifiers.None));
        // Moving it where it already is would do nothing, so that isn't offered.
        Assert.Equal(["Copy here", "Create shortcut here", "Cancel"], left.DropMenu!.Items.OfType<MenuItem>().Select(i => i.Header as string));
        left.DropMenu!.Items.OfType<MenuItem>().Single(i => i.Header as string == "Copy here")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

        var dialog = await DialogOf(window);
        var input = dialog.FindDescendantOfType<TextBox>()!;
        Assert.Equal("notes.md", input.Text);
        Assert.Equal("notes", input.SelectedText);
        // Its own name is taken, so that's refused.
        Key(dialog, Avalonia.Input.Key.Enter);
        Assert.Contains(dialog, window.OwnedWindows);
        input.Text = "notes copy.md";
        Key(dialog, Avalonia.Input.Key.Enter);
        await Settle(() => File.Exists(Path.Combine(Left, "notes copy.md")) && Names(left).Contains("notes copy.md"));
        Assert.False(File.Exists(Path.Combine(Left, "notes (2).md")));
    }

    [AvaloniaFact]
    public async Task DroppingAnArchiveOffersToExtractIt()
    {
        var window = await Open();
        var right = Panel(window, "RightPanel");
        var pack = Path.Combine(Left, "pack.zip");
        Archives.Create(pack, [Path.Combine(Left, "notes.md")], new ArchiveOptions(), new Operation());
        var file = await window.StorageProvider.TryGetFileFromPathAsync(new Uri(pack));
        Assert.NotNull(file);
        void Drop()
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateFile(file));
            right.List.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, right.List, new Point(5, 5), KeyModifiers.None));
        }
        void Pick(string header) => right.DropMenu!.Items.OfType<MenuItem>().Single(i => i.Header as string == header)
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

        Drop();
        Assert.Equal(["Copy here", "Move here", "Create shortcut here", "Extract here", "Extract to \"pack\\\"", "Cancel"],
            right.DropMenu!.Items.OfType<MenuItem>().Select(i => i.Header as string));
        Pick("Extract to \"pack\\\"");
        await Settle(() => File.Exists(Path.Combine(Right, "pack", "notes.md")), tries: 200);

        Drop();
        Pick("Extract here");
        await Settle(() => File.Exists(Path.Combine(Right, "notes.md")), tries: 200);
        Assert.True(File.Exists(pack));
        Assert.False(File.Exists(Path.Combine(Right, "pack.zip")));

        // A plain file gets no extract choices.
        var report = await window.StorageProvider.TryGetFileFromPathAsync(new Uri(Path.Combine(Left, "report 2.txt")));
        var plain = new DataTransfer();
        plain.Add(DataTransferItem.CreateFile(report!));
        right.List.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, plain, right.List, new Point(5, 5), KeyModifiers.None));
        Assert.Equal(["Copy here", "Move here", "Create shortcut here", "Cancel"], right.DropMenu!.Items.OfType<MenuItem>().Select(i => i.Header as string));
        Pick("Cancel");
    }

    [AvaloniaFact]
    public async Task ClickingACommandInTheMenuOrToolbarRunsIt()
    {
        var copy = new CustomCommand("abc", "Copy it", "cmd.exe /c copy {file} {other}");
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false), Commands: [copy],
            Display: new DisplaySettings(Toolbar: ["Command:abc", "Path"], Menu: ["Command:abc", "Group:Command:abc|Rename"])));
        var left = Panel(window, "LeftPanel");
        var target = Path.Combine(Right, "report 2.txt");

        left.Select("report 2.txt");
        var menu = window.ShowContextMenu(left, left.List);
        var item = menu.Items.OfType<MenuItem>().First(i => i.Header as string == "Copy it");
        Dispatcher.UIThread.RunJobs();
        var point = item.TranslatePoint(new Point(10, 10), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        await Settle(() => File.Exists(target), tries: 200);
        // The file shows up before cmd lets go of it.
        await Settle(() =>
        {
            try { File.Delete(target); return true; }
            catch (IOException) { return false; }
        }, tries: 200);

        var button = left.FindControl<Grid>("Toolbar")!.Children.OfType<Button>().Single();
        var at = button.TranslatePoint(new Point(10, 10), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        await Settle(() => File.Exists(target), tries: 200);
    }

    [AvaloniaFact]
    public async Task ACommandMadeInSettingsLandsOnTheToolbar()
    {
        var window = await Open();
        Key(window, Avalonia.Input.Key.OemComma, RawInputModifiers.Control);
        var dialog = await DialogOf(window);
        dialog.FindControl<TabControl>("Tabs")!.SelectedIndex = SettingsDialog.CommandsTab;
        Dispatcher.UIThread.RunJobs();
        Button Find(string text) => dialog.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text);
        Find("New").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        dialog.FindControl<TextBox>("CommandName")!.Text = "Bash";
        dialog.FindControl<TextBox>("CommandLine")!.Text = "git-bash.exe --cd={sourcepath}";
        var line = dialog.FindControl<TextBox>("CommandLine")!;
        line.CaretIndex = line.Text!.IndexOf("={") + 1;
        line.SelectionStart = line.SelectionEnd = line.CaretIndex;
        var panelCodes = ((MenuFlyout)line.ContextFlyout!).Items.OfType<MenuItem>().Single(i => i.Header as string == "This panel");
        panelCodes.Items.OfType<MenuItem>().Last().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("git-bash.exe --cd={foldername}{sourcepath}", line.Text);
        line.Text = "git-bash.exe --cd={sourcepath}";
        Dispatcher.UIThread.RunJobs();

        // New commands wait in Available for the menu and toolbar until added, before anything is saved.
        bool IsCommand(ListBoxItem i) => ((string)i.Tag!).StartsWith(CustomCommands.KeyPrefix);
        dialog.FindControl<TabControl>("Tabs")!.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Find("Customize the right-click menu…").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var menu = await DialogOf(dialog);
        Assert.Contains(menu.FindControl<ListBox>("Hidden")!.Items.OfType<ListBoxItem>(), IsCommand);
        Assert.DoesNotContain(menu.FindControl<ListBox>("Shown")!.Items.OfType<ListBoxItem>(), IsCommand);
        menu.Close();
        await Settle(() => dialog.OwnedWindows.Count == 0);
        Find("Customize the toolbar…").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var bar = await DialogOf(dialog);
        var available = bar.FindControl<ListBox>("Hidden")!;
        available.SelectedItem = available.Items.OfType<ListBoxItem>().Single(IsCommand);
        bar.FindControl<Button>("AddButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        bar.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Save")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => dialog.OwnedWindows.Count == 0);

        // Apply saves and leaves the dialog open.
        Find("Apply").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.False(dialog.FindControl<TextBlock>("ErrorText")!.IsVisible);
        Assert.Single(window.OwnedWindows);
        var saved = Assert.Single(window.Settings.Commands!);
        Assert.Equal(("Bash", "git-bash.exe --cd={sourcepath}"), (saved.Name, saved.Command));
        Assert.Equal(CustomCommands.Key(saved), window.Settings.Display!.Toolbar![^1]);
        Assert.Null(window.Settings.Display.Menu);
        var toolbar = Panel(window, "RightPanel").FindControl<Grid>("Toolbar")!;
        Assert.Contains(toolbar.Children, c => Avalonia.Automation.AutomationProperties.GetName(c) == "Bash");

        // Cancel after Apply keeps what was applied.
        Find("Cancel").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => window.OwnedWindows.Count == 0);
        Assert.Single(window.Settings.Commands!);
    }

    [AvaloniaFact]
    public async Task TheSearchTabSaysWhichEverythingAndKeepsTheChoice()
    {
        var window = await Open();
        Key(window, Avalonia.Input.Key.OemComma, RawInputModifiers.Control);
        var dialog = await DialogOf(window);
        var tabs = dialog.FindControl<TabControl>("Tabs")!;
        tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(t => t.Header as string == "Search");
        Dispatcher.UIThread.RunJobs();
        var choice = dialog.FindControl<ComboBox>("EverythingChoice")!;
        var shown = dialog.FindControl<TextBlock>("SearchEverythingState")!;
        await Settle(() => shown.Text != "Looking for Everything…");
        var items = choice.Items.OfType<ComboBoxItem>().ToList();
        Assert.Equal("Whichever Everything is running", items[0].Content);
        Assert.Equal(Everything.Running().Count + 1, items.Count);
        // A copy that isn't running (as a saved one that has since closed is offered): the way to get Everything shows.
        // Not saved with one, so other tests asking Everything aren't sent to it.
        choice.Items.Add(new ComboBoxItem { Content = "Everything (nosuch instance) (not running)", Tag = "nosuch" });
        choice.SelectedIndex = choice.Items.Count - 1;
        await Settle(() => shown.Text!.StartsWith("That copy"));
        Assert.StartsWith("That copy of Everything isn't running.", dialog.FindControl<TextBlock>("SearchEverythingState")!.Text);
        Assert.True(dialog.FindControl<HyperlinkButton>("SearchEverythingLink")!.IsVisible);
        var path = Environment.GetEnvironmentVariable("SP_RENDER");
        if (path != null) dialog.CaptureRenderedFrame()?.Save(path, PngBitmapEncoderOptions.Default);

        choice.SelectedIndex = 0;
        await Settle(() => !shown.Text!.StartsWith("That copy"));
        var state = shown.Text!;
        Assert.Equal(Everything.IsRunning, state.StartsWith("Using Everything"));
        Assert.Equal(!Everything.IsRunning, state.Contains("Until then"));
        Assert.Equal(!Everything.IsRunning, dialog.FindControl<HyperlinkButton>("SearchEverythingLink")!.IsVisible);
        Assert.Equal(!Everything.IsRunning, dialog.FindControl<HyperlinkButton>("EverythingLink")!.IsVisible);
        if (path != null) dialog.CaptureRenderedFrame()?.Save(path.Replace(".png", "-running.png"), PngBitmapEncoderOptions.Default);
        dialog.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Save").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => window.OwnedWindows.Count == 0);
        Assert.Null(window.Settings.Search!.EverythingInstance);
        Assert.Null(Everything.Instance);
    }

    [AvaloniaFact]
    public async Task EditingACommandOpensSettingsOnIt()
    {
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false),
            Commands: [new CustomCommand("b", "Second", "cmd"), new CustomCommand("a", "first", "cmd")]));
        _ = window.OpenSettings(SettingsDialog.CommandsTab, "b");
        var dialog = await DialogOf(window);
        Assert.Equal(SettingsDialog.CommandsTab, dialog.FindControl<TabControl>("Tabs")!.SelectedIndex);
        Assert.Equal("Second", dialog.FindControl<TextBox>("CommandName")!.Text);
        var list = dialog.FindControl<ListBox>("CommandList")!;
        Assert.Equal(1, list.SelectedIndex);
        void Click(string text) => dialog.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text)
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Click("New");
        Assert.Equal(0, list.SelectedIndex);
        dialog.FindControl<TextBox>("CommandName")!.Text = "Middle";
        dialog.FindControl<TextBox>("CommandLine")!.Text = "cmd";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, list.SelectedIndex);
        Click("Apply");
        Assert.Equal(1, list.SelectedIndex);
        Assert.Equal("Middle", dialog.FindControl<TextBox>("CommandName")!.Text);
        dialog.Close();
        await Settle(() => window.OwnedWindows.Count == 0);
    }

    [AvaloniaFact]
    public async Task TheMenuStartsShortWithALineOfButtons()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        left.Select("notes.md");
        var menu = window.ShowContextMenu(left, left.List);
        string Describe(object? item) => item switch
        {
            Separator => "-",
            // A dropdown is its button and an arrow, shown as "Copy▾".
            MenuItem { Header: StackPanel row } => string.Join("|", row.Children.Select(c => c is StackPanel pair
                ? Label(pair.Children.OfType<Button>().First()) + (pair.Children.Count > 1 ? "▾" : "") : Label((Button)c))),
            MenuItem m => (string)m.Header!,
            _ => "?"
        };
        // Mount, Unmount, Extract and Run as administrator only show for what they fit, and Pin tab and the New line
        // are about the folder. Paste only shows with something on the clipboard, which is the machine's own, so it's
        // left out of the comparison.
        Assert.Equal(["Open▾", "Archive", "Copy▾|Move▾|Rename|Delete", "-", "Copy path|Copy name", "-", "Copy|Cut", "-",
            "Calculate sizes (all 1 folder)", "Properties▾", "-", "Customize this menu…"], menu.Items.Select(Describe).Select(d => d.Replace("|Paste", "")).ToList());
        var pair = (StackPanel)((StackPanel)((MenuItem)menu.Items[0]!).Header!).Children[0];
        var choices = (MenuFlyout)Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout((Button)pair.Children[1])!;
        Assert.Contains("Open with…", choices.Items.OfType<MenuItem>().Select(i => (string)i.Header!));
        var copyPath = menu.Items.OfType<MenuItem>().Select(i => i.Header).OfType<StackPanel>().SelectMany(p => p.Children.OfType<Button>()).First(b => Label(b) == "Copy path");
        copyPath.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => !menu.IsOpen);
        Assert.Equal(Path.Combine(Left, "notes.md"), await window.Clipboard!.TryGetTextAsync());

        left.List.SelectedItems.Clear();
        var blank = window.ShowContextMenu(left, left.List, blank: true);
        Assert.Equal(["Pin tab", "New folder|New file|New archive"], blank.Items.Select(Describe).Take(2));
        blank.Close();
    }

    // Only the name picks a row; beside it is the folder: a click clears the selection, a right-click doesn't pick
    // the row and its menu is the folder's, and a double-click does nothing. Turned off, the whole row counts.
    [AvaloniaFact]
    public async Task SinglePaneHidesTheOtherPanelAndIsRemembered()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var right = Panel(window, "RightPanel");
        left.List.SelectedItem = ((IList<FileRow>)left.List.ItemsSource!).First(r => r.Name == "notes.md");
        Assert.Equal("Copy to the other panel", MainWindow.FindCommand("CopyToOther")!.InMenu!(new MenuSpot(window, left, blank: false)) is { Enabled: true } shown ? shown.Label : null);

        bool HasSwap() => left.Toolbar.Children.Any(c => Avalonia.Automation.AutomationProperties.GetName(c) == ToolbarItems.Label("Swap"));
        Assert.True(HasSwap());
        // The other panel's tabs, a pinned one too, all go when it's hidden.
        await right.NewTab(Location.Folder(Left));
        right.TogglePin();
        await right.NewTab(Location.Folder(Path.Combine(Left, "photos")));
        Assert.Equal(3, right.TabCount);
        Key(window, Avalonia.Input.Key.F9);
        Assert.True(window.SinglePane);
        await Settle(() => right.TabCount == 1 && right.Location.Kind == LocationKind.Computer);
        Assert.True(left.IsVisible);
        Assert.False(right.IsVisible);
        // Buttons aimed at the other panel go too.
        Assert.False(HasSwap());
        // Nothing aims at the hidden panel.
        Assert.False(MainWindow.FindCommand("CopyToOther")!.InMenu!(new MenuSpot(window, left, blank: false))!.Enabled);
        Assert.Null(MainWindow.FindCommand("OpenInOtherPanel")!.InMenu!(new MenuSpot(window, left, blank: false)));
        // Tab steps through this panel's tabs, and never shows the hidden one.
        await left.NewTab();
        Assert.Equal(1, left.ShowingTab);
        Key(window, Avalonia.Input.Key.Tab);
        await Settle(() => left.ShowingTab == 0);
        Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Shift);
        await Settle(() => left.ShowingTab == 1);
        // Ctrl+Tab still goes forward, as everywhere else.
        Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Control);
        await Settle(() => left.ShowingTab == 0);
        Assert.Same(left, window.Active);
        Assert.False(right.IsVisible);
        await left.SwitchTab(1);
        await left.CloseTab();
        // Both again: the other panel starts where this one is.
        await left.Navigate(Location.Folder(Path.Combine(Left, "photos")));
        Key(window, Avalonia.Input.Key.F9);
        await Settle(() => right.IsVisible && right.Location.Path == Path.Combine(Left, "photos"));
        Key(window, Avalonia.Input.Key.F9);
        await Settle(() => right.Location.Kind == LocationKind.Computer);

        window.Close();
        Assert.True(AppSettings.Read(SettingsFile).SinglePane);
        var again = new MainWindow(Left, Right, SettingsFile);
        _windows.Add(again);
        again.Show();
        await Settle(() => Panel(again, "LeftPanel").Location.Path == Left);
        Assert.True(again.SinglePane);
        Assert.False(Panel(again, "RightPanel").IsVisible);
        // Starting in single pane, the hidden panel opens nothing.
        Assert.Equal(LocationKind.Computer, Panel(again, "RightPanel").Location.Kind);
        Key(again, Avalonia.Input.Key.F9);
        Assert.True(Panel(again, "RightPanel").IsVisible);
        Assert.False(AppSettings.Read(SettingsFile).SinglePane);
        // The Settings checkbox does the same.
        again.ApplySettings(AppSettings.Read(SettingsFile) with { SinglePane = true });
        Assert.True(again.SinglePane);
        Assert.False(Panel(again, "RightPanel").IsVisible);
    }

    [AvaloniaFact]
    public async Task NewWindowsFollowTheLiveWindow()
    {
        var window = await Open();
        window.Width = 800;
        window.Height = 480;
        window.Position = new PixelPoint(50, 60);
        Dispatcher.UIThread.RunJobs();
        var first = window.NextWindowBounds()!;
        Assert.Equal(new LaunchBounds(90, 100, 800, 480, false), first);
        Assert.Equal(first, LaunchBounds.Read([Program.NewWindow, first.Argument, Left]));
        Assert.Equal(first with { X = 130, Y = 140 }, window.NextWindowBounds());

        var area = window.Screens.ScreenFromWindow(window)!.WorkingArea;
        window.Position = new PixelPoint(area.Right - 800, area.Bottom - 480);
        Assert.Equal(first with { X = area.X, Y = area.Y }, window.NextWindowBounds());
        window.ApplySettings(window.Settings with { NewWindows = WindowPlacement.MatchCurrent });
        Assert.Equal(first with { X = window.Position.X, Y = window.Position.Y }, window.NextWindowBounds());
        window.WindowState = WindowState.Maximized;
        Assert.True(window.NextWindowBounds()!.Maximized);
        window.ApplySettings(window.Settings with { NewWindows = WindowPlacement.LastSaved });
        Assert.Null(window.NextWindowBounds());
    }

    // A new window starts single, on its folder alone, and leaves the saved tabs and layout alone.
    [AvaloniaFact]
    public async Task ANewWindowDoesNotSaveItsSession()
    {
        var other = Path.Combine(Left, "photos");
        new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false), Left: new PanelState(Left, Tabs: [new PanelState(Left), new PanelState(Right)], ActiveTab: 0)).Save(SettingsFile);
        var window = new MainWindow(other, null, SettingsFile, newWindow: true);
        _windows.Add(window);
        window.Show();
        var left = Panel(window, "LeftPanel");
        await Settle(() => left.Location.Path == other);
        Assert.True(window.SinglePane);
        Assert.Equal(1, left.TabCount);
        window.Close();
        var saved = AppSettings.Read(SettingsFile);
        Assert.False(saved.SinglePane);
        Assert.Equal([Left, Right], saved.Left!.Tabs!.Select(t => t.Path));
    }

    [AvaloniaFact]
    public async Task OnlyTheNamePicksARow()
    {
        var window = await Open();
        window.Width = 900;
        var left = Panel(window, "LeftPanel");
        Dispatcher.UIThread.RunJobs();
        DataGridRow Row(string name) => left.List.GetVisualDescendants().OfType<DataGridRow>().Single(r => (r.DataContext as FileRow)?.Name == name);
        Point Spot(string name, bool onName)
        {
            var row = Row(name);
            var x = onName ? 20 : left.List.Columns[0].ActualWidth + 30;
            return row.TranslatePoint(new Point(x, row.Bounds.Height / 2), window)!.Value;
        }
        void Click(Point at, MouseButton button = MouseButton.Left)
        {
            window.MouseDown(at, button);
            window.MouseUp(at, button);
            Dispatcher.UIThread.RunJobs();
        }

        Avalonia.Media.IBrush? NameFill(string name) => Row(name).GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("name")).Background;
        Click(Spot("notes.md", onName: true));
        Assert.Equal("notes.md", left.Current?.Name);
        // Only the name is highlighted, not the whole row.
        Assert.NotNull(NameFill("notes.md"));
        Assert.False(Row("notes.md").GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Rectangle>().Single(r => r.Name == "BackgroundRectangle").IsVisible);
        Click(Spot("report 2.txt", onName: false));
        Assert.Empty(left.SelectedEntries);
        Assert.True(((FileRow)Row("report 2.txt").DataContext!).Caret);
        // The keyboard carries on from the outlined file.
        Key(window, Avalonia.Input.Key.Down);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("report 10.txt", left.Current?.Name);
        Click(Spot("report 2.txt", onName: false));
        Click(Spot("notes.md", onName: true));
        Assert.False(((FileRow)Row("report 2.txt").DataContext!).Caret);
        // A right-click beside a name drops the selection and outlines that file; its menu is the folder's.
        // The menu opens over the window, so this comes last.
        Click(Spot("report 2.txt", onName: false), MouseButton.Right);
        Assert.Empty(left.SelectedEntries);
        Assert.True(((FileRow)Row("report 2.txt").DataContext!).Caret);

        window.Close();
        var whole = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false), Display: new DisplaySettings(PickByName: false)));
        whole.Width = 900;
        left = Panel(whole, "LeftPanel");
        Dispatcher.UIThread.RunJobs();
        var row = Row("report 2.txt");
        var beside = row.TranslatePoint(new Point(left.List.Columns[0].ActualWidth + 30, row.Bounds.Height / 2), whole)!.Value;
        whole.MouseDown(beside, MouseButton.Left);
        whole.MouseUp(beside, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("report 2.txt", left.Current?.Name);
    }

    // Saving Settings keeps what the dialog doesn't show: the menu's dropdown upgrade stays done.
    [AvaloniaFact]
    public void SavingSettingsKeepsTheMenuUpgraded()
    {
        AppSettings? saved = null;
        var dialog = new SettingsDialog(new AppSettings(Display: new DisplaySettings(Menu: ["Rename"], PickByName: false)), apply: s => saved = s);
        dialog.Show();
        dialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Apply").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(saved!.Display!.PickByName);
        dialog.Close();
    }

    [AvaloniaFact]
    public async Task DropdownsWorkOnTheToolbarAndKeepTheirChoicesTidy()
    {
        // Unknown choices go and one left is a plain item; a command can be in a dropdown and on its own too.
        Assert.Equal(["Split:CopyToOther+CopyAs", "CopyToOther", "Path"], ToolbarItems.Parse(["Split:CopyToOther+Nope+CopyAs", "CopyToOther"], []));
        Assert.Equal(["Delete", "Split:Rename+Delete"], MenuItems.Parse(["Split:Delete+Gone", "Split:Rename+Delete"], []));
        Assert.Equal(["Group:Split:CopyToOther+CopyAs|Rename|CopyAs"], MenuItems.Parse(["Group:Split:CopyToOther+CopyAs|Rename|CopyAs"], []));
        // On its own it still can't repeat.
        Assert.Equal(["Rename"], MenuItems.Parse(["Rename", "Rename"], []));

        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false),
            Display: new DisplaySettings(Toolbar: ["Split:CopyToOther+CopyAs", "Path"])));
        var left = Panel(window, "LeftPanel");
        var toolbar = left.FindControl<Grid>("Toolbar")!;
        var pair = toolbar.Children.OfType<StackPanel>().Single();
        Assert.Equal(["Copy to the other panel", "More choices for Copy to the other panel"],
            pair.Children.Select(c => Avalonia.Automation.AutomationProperties.GetName(c)));
        left.Select("notes.md");
        var arrow = (Button)pair.Children[1];
        arrow.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var choices = (MenuFlyout)Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(arrow)!;
        Assert.Equal(["Copy to the other panel", "Copy as…"], choices.Items.OfType<MenuItem>().Select(i => (string)i.Header!));
        choices.Hide();
        // The button itself does the first choice.
        ((Button)pair.Children[0]).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => File.Exists(Path.Combine(Right, "notes.md")));

        // Customize: two picked become one dropdown; Ungroup takes it apart. No ready-made ones are offered: the user
        // combines their own. A command waits in Available until it's used on its own, even while in a dropdown.
        List<string> Tags(ListBox list) => list.Items.OfType<ListBoxItem>().Select(i => (string)i.Tag!).ToList();
        var customize = new CustomizeDialog(false, ["Back", "Forward", "Path"], []);
        var shown = customize.FindControl<ListBox>("Shown")!;
        var available = customize.FindControl<ListBox>("Hidden")!;
        Assert.DoesNotContain(Tags(available), MenuItems.IsSplit);
        shown.SelectedItems!.Add(shown.Items[0]);
        shown.SelectedItems.Add(shown.Items[1]);
        customize.FindControl<Button>("SplitButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["Split:Back+Forward", "Path"], Tags(shown));
        Assert.Equal("Back ▾  Forward", CustomizeDialog.TextOf((ListBoxItem)shown.Items[0]!));
        customize.FindControl<Button>("UngroupButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(["Back", "Forward", "Path"], Tags(shown));
        available.SelectedItem = available.Items.OfType<ListBoxItem>().Single(i => (string)i.Tag! == "CopyToOther");
        customize.FindControl<Button>("AddButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.DoesNotContain("CopyToOther", Tags(available));
        Assert.Contains("CopyAs", Tags(available));

        // The filter box narrows Available to matching names, and lets go of a pick it hides.
        List<string> Visible() => available.Items.OfType<ListBoxItem>().Where(i => i.IsVisible).Select(i => (string)i.Tag!).ToList();
        available.SelectedItem = available.Items.OfType<ListBoxItem>().Single(i => (string)i.Tag! == "Refresh");
        customize.FindControl<TextBox>("Filter")!.Text = "copy as";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["CopyAs"], Visible());
        Assert.Null(available.SelectedItem);
        customize.FindControl<TextBox>("Filter")!.Text = "";
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Refresh", Visible());
    }

    [AvaloniaFact]
    public async Task CommandsAndAnyItemsCanShareALineOfButtons()
    {
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false),
            Commands: [new CustomCommand("abc", "Echo", "cmd.exe /c echo", Label: "Say")],
            Display: new DisplaySettings(Menu: ["Group:Command:abc|Rename|ExtractAll"])));
        var left = Panel(window, "LeftPanel");
        left.Select("notes.md");
        var menu = window.ShowContextMenu(left, left.List);
        var row = Assert.IsType<StackPanel>(((MenuItem)Assert.Single(menu.Items)!).Header);
        var buttons = row.Children.OfType<Button>().ToList();
        menu.Close();
        Assert.Equal("Say", ((StackPanel)buttons[0].Content!).Children.OfType<TextBlock>().Single().Text);
        // Extracting a whole archive makes no sense in a folder, so it's left out: the menu only shows what can be used.
        Assert.Equal(["Rename"], buttons.Skip(1).Select(Label));
        Assert.All(buttons, b => Assert.True(b.IsEnabled));

        // A line with nothing usable left isn't shown at all, and neither is a greyed item.
        window = await Open(new AppSettings(Display: new DisplaySettings(Menu: ["Group:ExtractAll|ExtractHere", "Separator", "Rename", "Back"])));
        left = Panel(window, "LeftPanel");
        left.Select("notes.md");
        menu = window.ShowContextMenu(left, left.List);
        var items = menu.Items.ToList();
        menu.Close();
        Assert.Equal("Rename", Assert.IsType<MenuItem>(Assert.Single(items)).Header);
    }

    [AvaloniaFact]
    public async Task MenuItemsGroupAndUngroupInTheirWindow()
    {
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false),
            Commands: [new CustomCommand("abc", "Echo", "cmd")], Display: new DisplaySettings(Menu: ["Open", "Command:abc", "Edit", "Paste"])));
        var customizing = window.Customize(menu: true);
        var dialog = await DialogOf(window);
        var shown = dialog.FindControl<ListBox>("Shown")!;
        var available = dialog.FindControl<ListBox>("Hidden")!;
        void Click(string name) => dialog.FindControl<Button>(name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        List<string> Tags(ListBox list) => list.Items.OfType<ListBoxItem>().Select(i => (string)i.Tag!).ToList();

        // Available is A to Z, separator first.
        var names = available.Items.OfType<ListBoxItem>().Skip(1).Select(CustomizeDialog.TextOf).ToList();
        Assert.Equal(names.Order(StringComparer.CurrentCultureIgnoreCase), names);
        Assert.Equal("Separator", Tags(available)[0]);

        shown.SelectedItems!.Add(shown.Items[1]);
        Assert.False(dialog.FindControl<Button>("GroupButton")!.IsEnabled);
        shown.SelectedItems.Add(shown.Items[2]);
        Click("GroupButton");
        Assert.Equal(["Open", "Group:Command:abc|Edit", "Paste"], Tags(shown));
        Assert.Equal("[ Echo | Edit ]", CustomizeDialog.TextOf((ListBoxItem)shown.Items[1]!));

        // Removing a line of buttons sends its items back to Available, in order.
        shown.SelectedItem = shown.Items[1];
        Click("RemoveButton");
        Assert.Contains("Command:abc", Tags(available));
        Assert.Contains("Edit", Tags(available));
        names = available.Items.OfType<ListBoxItem>().Skip(1).Select(CustomizeDialog.TextOf).ToList();
        Assert.Equal(names.Order(StringComparer.CurrentCultureIgnoreCase), names);

        shown.SelectedItems!.Clear();
        shown.SelectedItems.Add(shown.Items[0]);
        shown.SelectedItems.Add(shown.Items[1]);
        Click("GroupButton");
        Click("UngroupButton");
        Assert.Equal(["Open", "Paste"], Tags(shown));

        shown.SelectedItems!.Clear();
        shown.SelectedItems.Add(shown.Items[0]);
        shown.SelectedItems.Add(shown.Items[1]);
        Click("GroupButton");
        dialog.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Save")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await customizing;
        Assert.Equal(["Group:Open|Paste"], window.Settings.Display!.Menu!);
        Assert.Equal(["Group:Open|Paste"], AppSettings.Read(SettingsFile).Display!.Menu!);
    }

    [AvaloniaFact]
    // The tab keeps the sizes, folders underneath included, while it's open; a change made here or Ctrl+R forgets them.
    public async Task CalculateSizesAreKeptByTheTabWithEveryFolderUnderneath()
    {
        Write("left/photos/more/sea.jpg", "waves");
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        string Size(string name) => ((IList<FileRow>)left.List.ItemsSource!).Single(r => r.Name == name).SizeLabel;
        Assert.Equal("", Size("photos"));
        Key(window, Avalonia.Input.Key.S, RawInputModifiers.Control | RawInputModifiers.Shift);
        await Settle(() => Size("photos") == "9 bytes");

        // Never measured on its own, but known from the pass over photos.
        await left.Navigate(Location.Folder(Path.Combine(Left, "photos")));
        Assert.Equal("5 bytes", Size("more"));
        await left.GoUp();
        Assert.Equal("9 bytes", Size("photos"));

        // Another tab has its own.
        await left.NewTab();
        Assert.Equal("", Size("photos"));
        await left.CloseTab();
        Assert.Equal("9 bytes", Size("photos"));

        Key(window, Avalonia.Input.Key.R, RawInputModifiers.Control);
        await Settle(() => Size("photos") == "");
    }

    [AvaloniaFact]
    public async Task SizesFollowThePickedFoldersOrABlankClickDoesThemAll()
    {
        Write("left/music/song.mp3", "la");
        Write("left/docs/letter.txt", "dear");
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false),
            Display: new DisplaySettings(Menu: ["CalculateSizes"])));
        var left = Panel(window, "LeftPanel");
        IList<FileRow> Rows() => (IList<FileRow>)left.List.ItemsSource!;
        string MenuLabel(bool blank = false)
        {
            var menu = window.ShowContextMenu(left, left.List, blank);
            menu.Close();
            return (string)((MenuItem)menu.Items[0]!).Header!;
        }
        string Size(string name) => Rows().Single(r => r.Name == name).SizeLabel;

        left.Select("photos");
        Assert.Equal("Calculate size of photos", MenuLabel());
        Assert.Equal("Calculate sizes (all 3 folders)", MenuLabel(blank: true));
        await left.CalculateSizes();
        Assert.Equal(("4 bytes", "", ""), (Size("photos"), Size("music"), Size("docs")));

        left.List.SelectedItems!.Add(Rows().Single(r => r.Name == "music"));
        left.List.SelectedItems.Add(Rows().Single(r => r.Name == "notes.md"));
        Assert.Equal("Calculate sizes (2 folders)", MenuLabel());

        // Only files picked: nothing else it could mean but every folder.
        left.Select("notes.md");
        Assert.Equal("Calculate sizes (all 3 folders)", MenuLabel());
        var bar = left.FindControl<ProgressBar>("SizingBar")!;
        var sizing = left.CalculateSizes(all: true);
        Assert.True(bar.IsVisible);
        Assert.Equal(3, bar.Maximum);
        await sizing;
        Assert.False(bar.IsVisible);
        Assert.Equal(("4 bytes", "2 bytes", "4 bytes"), (Size("photos"), Size("music"), Size("docs")));
    }

    [AvaloniaFact]
    public async Task SizingShowsProgressAndEscStopsIt()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        FileRow Photos() => ((IList<FileRow>)left.List.ItemsSource!).Single(r => r.Name == "photos");
        left.Select("photos");
        left.FocusList();
        var sizing = left.CalculateSizes();
        var status = left.FindControl<TextBlock>("StatusText")!;
        Assert.Contains("Sizing photos", status.Text);
        Assert.Contains("Esc stops", status.Text);
        Assert.False(left.FindControl<ProgressBar>("SizingBar")!.IsVisible);
        Assert.True(Photos().Measuring);
        Assert.Equal("0 bytes", Photos().SizeLabel);

        // What Esc does. Called straight away: a key press lets this tiny folder finish first.
        Assert.True(left.StopMeasuring());
        await sizing;
        Assert.DoesNotContain("Sizing", status.Text);
        Assert.Equal("", Photos().SizeLabel);
        Assert.False(Photos().Measuring);
        Assert.False(left.StopMeasuring());
    }

    [AvaloniaFact]
    public async Task ARefreshWhileSizingKeepsTheSizeOnTheNewRow()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        FileRow Photos() => ((IList<FileRow>)left.List.ItemsSource!).Single(r => r.Name == "photos");
        left.Select("photos");
        var sizing = left.CalculateSizes();
        var before = Photos();
        Assert.True(before.Measuring);

        // What the folder watcher does when something in here changes: new rows.
        left.Rebuild();
        Assert.NotSame(before, Photos());
        await sizing;
        Assert.Equal("4 bytes", Photos().SizeLabel);
        Assert.False(Photos().Measuring);
        Assert.False(before.Measuring);
    }

    [AvaloniaFact]
    public async Task LeavingWhileSizesAreWorkedOutStopsQuietly()
    {
        for (var i = 0; i < 40; i++) Write($"left/photos/deep{i}/a/b/c/file.txt", "x");
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var sizing = left.CalculateSizes();
        await left.GoUp();
        await sizing;
        Assert.False(window.FindControl<Border>("Notice")!.IsVisible);
        await left.Navigate(Location.Folder(Left));
        Assert.All((IList<FileRow>)left.List.ItemsSource!, r => Assert.Equal("", r.IsFolder ? r.SizeLabel : ""));
    }

    [AvaloniaFact]
    public async Task BackslashAndTheRootButtonGoToTheTopOfTheDrive()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await left.Navigate(Location.Folder(Path.Combine(Left, "photos")));
        left.FocusList();
        window.KeyTextInput("\\");
        var top = Path.GetPathRoot(Left)!;
        await Settle(() => left.Location.Path == top);
        Assert.Null(left.Root());
        var button = left.FindControl<Grid>("Toolbar")!.Children.OfType<Button>()
            .Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Root of the drive");
        Assert.False(button.IsEnabled);
    }

    [AvaloniaFact]
    public async Task TheThemesCornerRadiusRoundsEverythingAndZeroIsSquare()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var button = left.FindControl<Grid>("Toolbar")!.Children.OfType<Button>().First();
        var path = left.FindControl<TextBox>("PathBox")!;
        Assert.Equal(new CornerRadius(0), button.CornerRadius);
        var theme = AppThemes.All[0];
        try
        {
            AppThemes.Apply(theme with { CornerRadius = 6 });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new CornerRadius(6), button.CornerRadius);
            Assert.Equal(new CornerRadius(6), path.CornerRadius);
        }
        finally { AppThemes.Apply(theme); }
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new CornerRadius(0), path.CornerRadius);
    }

    [Fact]
    public void ThemesKeepTheirCornerRadiusAndCheckIt()
    {
        var theme = AppThemes.All[0] with { Name = "Round", CornerRadius = 6 };
        var json = ThemeCatalog.Serialize([theme, AppThemes.All[1]]);
        Assert.Equal([6, null], ThemeCatalog.Parse(json).Select(t => t.CornerRadius));
        // Square themes leave it out, so the file stays as Brain Pending writes it.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "CornerRadius"));
        var tooRound = ThemeCatalog.Serialize([theme with { CornerRadius = 99 }]);
        Assert.Throws<InvalidDataException>(() => ThemeCatalog.Parse(tooRound));
    }

    [Fact]
    public void ThemesKeepLineIconsAndTheyAreOnUnlessTurnedOff()
    {
        var json = ThemeCatalog.Serialize([AppThemes.All[0] with { Name = "Plain", LineIcons = false }, AppThemes.All[1]]);
        Assert.Equal([false, null], ThemeCatalog.Parse(json).Select(t => t.LineIcons));
        Assert.Equal([false, true], ThemeCatalog.Parse(json).Select(t => t.LineIconsOrDefault));
        // Themes that keep the default leave it out of the file.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "LineIcons"));
    }

    [AvaloniaFact]
    public void FileIconsFollowTheIconColorUnlessTheyHaveTheirOwn()
    {
        var theme = AppThemes.All[0];
        string Brush() => ((Avalonia.Media.SolidColorBrush)Avalonia.Application.Current!.Resources["AppFileIconBrush"]!).Color.ToString();
        try
        {
            AppThemes.Apply(theme);
            Assert.Equal(Avalonia.Media.Color.Parse(theme.Icon).ToString(), Brush());
            AppThemes.Apply(theme with { FileIcon = "#FF8800" });
            Assert.Equal(Avalonia.Media.Color.Parse("#FF8800").ToString(), Brush());
        }
        finally { AppThemes.Apply(theme); }

        // Saved only when set, and checked like the other colors.
        var json = ThemeCatalog.Serialize([theme with { Name = "Own", FileIcon = "#FF8800" }, AppThemes.All[1]]);
        Assert.Equal(["#FF8800", null], ThemeCatalog.Parse(json).Select(t => t.FileIcon));
        Assert.Throws<InvalidDataException>(() => ThemeCatalog.Parse(ThemeCatalog.Serialize([theme with { FileIcon = "orange-ish" }])));
    }

    [AvaloniaFact]
    public async Task RowsDrawLineIconsUnlessTheThemeTurnsThemOff()
    {
        FileRow Row(MainWindow w, string name) => ((IList<FileRow>)Panel(w, "LeftPanel").List.ItemsSource!).Single(r => r.Name == name);
        var window = await Open();
        Assert.True(Row(window, "report 2.txt").ShowGlyph);
        Assert.Null(Row(window, "report 2.txt").Icon);
        // An outline by kind; a kind it doesn't know gets the plain page.
        Assert.Equal(Glyphs.ForExtension("txt"), Row(window, "report 2.txt").Glyph);
        Assert.Equal(Glyphs.ForExtension("png"), Glyphs.ForExtension("JPG"));
        Assert.NotEqual(Glyphs.ForExtension("txt"), Glyphs.ForExtension("zip"));
        Assert.Equal(Glyphs.ForExtension("unknown"), Glyphs.ForExtension("dat"));

        // A theme with them off shows Windows' icons.
        var catalog = new ThemeCatalog(SettingsFile);
        File.WriteAllText(catalog.FilePath, ThemeCatalog.Serialize(AppThemes.All.Select(t => t with { LineIcons = false })));
        window = await Open();
        Assert.False(AppThemes.LineIcons);
        Assert.NotNull(Row(window, "report 2.txt").Icon);
        Assert.False(Row(window, "report 2.txt").ShowGlyph);
    }

    [AvaloniaFact]
    public async Task TheThemeEditorTurnsLineIconsOff()
    {
        var catalog = new ThemeCatalog(SettingsFile);
        await Open();
        var dialog = new ThemeEditorDialog(catalog, "Dark");
        _windows.Add(dialog);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        var box = dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "LineIcons");
        Assert.True(box.IsChecked);
        box.IsChecked = false;
        dialog.FindControl<Button>("SaveButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => File.Exists(catalog.FilePath) && File.ReadAllText(catalog.FilePath).Contains("LineIcons"));
        Assert.False(ThemeCatalog.Parse(File.ReadAllText(catalog.FilePath)).Single(t => t.Name == "Dark").LineIconsOrDefault);
    }

    [AvaloniaFact]
    public async Task TheThemeEditorSetsAndPreviewsTheCornerRadius()
    {
        var catalog = new ThemeCatalog(SettingsFile);
        var window = await Open();
        var dialog = new ThemeEditorDialog(catalog, "Dark");
        _windows.Add(dialog);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        var radius = dialog.GetVisualDescendants().OfType<NumericUpDown>().Single(n => n.Name == "CornerRadius");
        Assert.Equal(0, radius.Value);
        radius.Value = 8;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new CornerRadius(8), dialog.FindControl<Border>("PreviewAccent")!.CornerRadius);
        // The editor previews only: the app keeps its corners until the themes are saved.
        var path = Panel(window, "LeftPanel").FindControl<TextBox>("PathBox")!;
        Assert.Equal(new CornerRadius(0), path.CornerRadius);
    }

    [AvaloniaFact]
    public async Task ThePaletteFindsAndRunsCommands()
    {
        var window = await Open(new AppSettings(Operations: new OperationSettings(ConfirmCopyMove: false),
            Commands: [new CustomCommand("a", "Git Bash", "git-bash.exe")]));
        Key(window, Avalonia.Input.Key.P, RawInputModifiers.Control);
        var dialog = await DialogOf(window);
        var results = dialog.FindControl<ListBox>("Results")!;
        dialog.FindControl<TextBox>("Query")!.Text = "bash";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Git Bash", ((PaletteItem)results.SelectedItem!).Name);
        dialog.FindControl<TextBox>("Query")!.Text = "copy";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Copy", ((PaletteItem)results.SelectedItem!).Name);
        dialog.FindControl<TextBox>("Query")!.Text = "swap";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Swap panels", ((PaletteItem)results.SelectedItem!).Name);
        Key(dialog, Avalonia.Input.Key.Enter);
        await Settle(() => Panel(window, "LeftPanel").Location.Path == Right);
    }

    // One list feeds all three, so a new command can't turn up in one and not the others.
    [AvaloniaFact]
    public async Task EveryCommandIsInThePaletteTheToolbarAndTheMenu()
    {
        var window = await Open();
        var palette = window.PaletteItems(Panel(window, "LeftPanel")).Select(i => i.Name).ToHashSet();
        Assert.Equal(MainWindow.Commands.Count, MainWindow.Commands.Select(c => c.Key).Distinct().Count());
        foreach (var command in MainWindow.Commands)
        {
            Assert.Contains(command.Name.TrimEnd('…'), palette);
            // Favorites stays in the palette and menu; Locations replaced its toolbar button.
            if (command.Key != "Favorites") Assert.Contains(command.Key, ToolbarItems.All);
            Assert.Contains(command.Key, MenuItems.All);
            Assert.NotNull(Avalonia.Media.Geometry.Parse(command.Icon));
        }
        // Old saved keys still mean what they meant.
        Assert.Equal(ToolbarItems.DefaultKeys, ToolbarItems.Parse(ToolbarItems.DefaultKeys, []));
        Assert.Equal(MenuItems.DefaultKeys, MenuItems.Parse(MenuItems.DefaultKeys, []));
        Assert.Contains("CalculateAllSizes", ToolbarItems.Parse(["CalculateSizes"], []));
    }

    [Theory]
    [InlineData("fenix 8 Pro - 51mm", "F8P")]
    [InlineData("Galaxy S24 (Ron)", "GS")]
    [InlineData("Pixel", "Pix")]
    [InlineData("Apple iPhone 15 Pro Max", "AI1P")]
    [InlineData("Wi-Fi Camera", "WC")]
    public void DeviceNamesShortenForTheDriveButton(string name, string shown) => Assert.Equal(shown, FilePanel.ShortName(name));

    [AvaloniaFact]
    public async Task ConflictsAskAndKeepBothRenames()
    {
        File.WriteAllText(Path.Combine(Right, "notes.md"), "old");
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        left.Select("notes.md");
        left.FocusList();
        Key(window, Avalonia.Input.Key.F5);
        var dialog = await DialogOf(window);
        var keepBoth = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Keep both");
        keepBoth.Command?.Execute(null);
        keepBoth.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => File.Exists(Path.Combine(Right, "notes (2).md")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Right, "notes.md")));
    }

    [AvaloniaFact]
    public async Task LocationsOpensAtOnceAndCatchesUp()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await left.Navigate(Location.Folder(Left));
        await FilePanel.WarmDrives;
        FilePanel._lastDrives = [new FileEntry("Stale (Q:)", @"Q:\", true, IsDrive: true, Note: "Local disk")];
        // A drive that's slow to answer: the read waits until the test lets it go.
        using var answer = new ManualResetEventSlim();
        FilePanel.ReadDrives = () => { answer.Wait(); return FolderListing.Drives(); };
        try
        {
            var showing = left.ShowLocations(left, Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft);
            // Open before the drives have been read again, on the list from last time.
            var menu = left.LocationsShown!;
            Assert.True(menu.IsOpen);
            string Headers() => string.Join("|", menu.Items.OfType<MenuItem>().Select(i => i.Header is Panel p ? p.GetLogicalDescendants().OfType<TextBlock>().First().Text : i.Header as string));
            Assert.Contains("Stale (Q:)", Headers());
            answer.Set();
            await showing;
            // Then the real drives replace it in the same menu.
            Assert.DoesNotContain("Stale (Q:)", Headers());
            Assert.Contains(Path.GetPathRoot(_root)!.TrimEnd('\\'), Headers());
            menu.Hide();
        }
        finally
        {
            FilePanel.ReadDrives = FolderListing.Drives;
            FilePanel._lastDrives = null;
        }
    }

    [AvaloniaFact]
    public async Task ALongFavoritePathIsTrimmedInTheMiddleNotCutOff()
    {
        var deep = Path.Combine(Left, "a rather long folder name", "and another long one", "and yet another one here", "the end");
        Directory.CreateDirectory(deep);
        // A long name of its own too, so name and path together are wider than the menu lets a row be.
        var window = await Open(new AppSettings(Favorites: [deep], FavoriteNames: new() { [deep] = "My favorite folder with a fairly long name" },
            DefaultFavoritesAdded: true));
        var left = Panel(window, "LeftPanel");
        await left.ShowLocations(left, Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft);
        var menu = left.LocationsShown!;
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        var item = menu.Items.OfType<MenuItem>().Single(i => i.Header is Panel p && p.GetLogicalDescendants().OfType<TextBlock>().Last().Text == deep);
        var header = (Panel)item.Header!;
        var path = header.Children.OfType<TextBlock>().Last();
        Assert.Equal(Avalonia.Media.TextTrimming.PathSegmentEllipsis, path.TextTrimming);
        // It ends inside the row, the row inside the menu, and the path was shortened to get there.
        Assert.True(path.Bounds.Right <= header.Bounds.Width + 0.5, $"The path ends at {path.Bounds.Right} in a row {header.Bounds.Width} wide.");
        var presenter = item.GetVisualAncestors().OfType<MenuFlyoutPresenter>().First();
        var end = header.TranslatePoint(new Avalonia.Point(header.Bounds.Width, 0), presenter)!.Value.X;
        Assert.True(end <= presenter.Bounds.Width, $"The row ends at {end} in a menu {presenter.Bounds.Width} wide.");
        // No row, the one with a shortcut included, is wider than the menu.
        Assert.All(menu.Items.OfType<MenuItem>(), i => Assert.True(i.Bounds.Width <= presenter.Bounds.Width, $"{i.Bounds.Width} in {presenter.Bounds.Width}"));
        // None has a shortcut column; Add shows Ctrl+D in its own text.
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), i => i.InputGesture != null);
        Assert.Contains(menu.Items.OfType<MenuItem>(), i => i.Header is Panel p && p.Children.OfType<TextBlock>().Any(t => t.Text == "Ctrl+D"));
        Assert.True(path.TextLayout.TextLines.Any(l => l.HasCollapsed), $"The path wasn't shortened: path {path.Bounds} row {header.Bounds} text {path.TextLayout.Width} presenter {item.Bounds}");
        Assert.Equal(deep, ToolTip.GetTip(header));
        menu.Hide();
    }

    [AvaloniaFact]
    public async Task ASlowOldDriveReadDoesNotUndoANewerOne()
    {
        await FilePanel.WarmDrives;
        List<FileEntry> Named(string name) => [new FileEntry(name, @"Q:\", true, IsDrive: true)];
        using var slow = new ManualResetEventSlim();
        var first = true;
        FilePanel.ReadDrives = () =>
        {
            if (!first) return Named("New");
            first = false;
            slow.Wait();
            return Named("Old");
        };
        try
        {
            // Started first, stuck on a drive that's slow to answer; then a newer read finishes.
            var old = Task.Run(FilePanel.ReadAndKeep);
            while (first) await Task.Delay(10);
            FilePanel.ReadAndKeep();
            Assert.Equal("New", FilePanel._lastDrives![0].Name);
            slow.Set();
            await old;
            Assert.Equal("New", FilePanel._lastDrives![0].Name);
        }
        finally
        {
            FilePanel.ReadDrives = FolderListing.Drives;
            FilePanel._lastDrives = null;
        }
    }

    [AvaloniaFact]
    public async Task UpFromADriveShowsTheDrives()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        await left.Navigate(Location.Folder(Path.GetPathRoot(_root)!));
        await left.GoUp();
        Assert.Equal(LocationKind.Computer, left.Location.Kind);
        Assert.Contains(Names(left), n => n.Contains(Path.GetPathRoot(_root)!.TrimEnd('\\')));
        // Drives have no date, so no Modified column there; it comes back in a folder.
        var columns = left.FindControl<DataGrid>("List")!.Columns;
        // Headers resize and sort but don't drag around: the order was never saved, and the ghost covered the text.
        Assert.False(left.List.CanUserReorderColumns);
        var modified = columns.Single(c => c.SortMemberPath == "Modified");
        var type = columns.Single(c => c.SortMemberPath == "Type");
        Assert.False(modified.IsVisible);
        Assert.DoesNotContain(left.ColumnsMenu().Items.OfType<MenuItem>(), i => i.Header as string == "Modified");
        // Size says how much is free, Type what kind of drive; they share Modified's room.
        var size = columns.Single(c => c.SortMemberPath == "Size");
        var drive = ((IList<FileRow>)left.List.ItemsSource!).First(r => r.Entry.IsDrive && r.Entry.Free != null);
        Assert.Contains(" free of ", drive.SizeLabel);
        Assert.DoesNotContain("free", drive.TypeLabel);
        Assert.True(size.Width.Value >= 170 && type.Width.Value >= 150);
        // Narrow it and the free space shortens to "free / total"; widen it and the words come back.
        FitText Cell() => left.List.GetVisualDescendants().OfType<FitText>().First(t => t.Long == drive.SizeLabel);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(drive.SizeLabel, Cell().Text);
        size.Width = new DataGridLength(90);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(drive.ShortSizeLabel, Cell().Text);
        Assert.Contains(" / ", Cell().Text);
        size.Width = new DataGridLength(250);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(drive.SizeLabel, Cell().Text);
        await left.Navigate(Location.Folder(Left));
        Assert.True(modified.IsVisible);
        Assert.Equal((90d, 90d), (size.Width.Value, type.Width.Value));
        // A narrow header's label uses the whole header, not the width less the theme's unused sort-arrow slot.
        size.Width = new DataGridLength(60);
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var label = left.List.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => h.Content as string == "Size")
            .GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First(c => c.Name == "PART_ContentPresenter");
        Assert.True(label.Bounds.Width > 40, $"label is {label.Bounds.Width} wide");
    }

    [AvaloniaFact]
    public async Task ANewArchiveStartsEmptyWithoutAPassword()
    {
        var window = await Open();
        var left = Panel(window, "LeftPanel");
        var making = window.NewArchive();
        var dialog = await DialogOf(window);
        Assert.Equal("New archive", dialog.FindControl<TextBox>("NameBox")!.Text);
        Assert.False(dialog.FindControl<StackPanel>("PasswordRows")!.IsVisible);
        dialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Create")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await making;
        var path = Path.Combine(Left, "New archive.zip");
        Assert.Empty(Archives.Read(path).Items);
        await Settle(() => left.Current?.Name == "New archive.zip");

        // The next one gets a free name.
        making = window.NewArchive();
        dialog = await DialogOf(window);
        Assert.Equal("New archive (2)", dialog.FindControl<TextBox>("NameBox")!.Text);
        dialog.Close();
        await making;
    }

    // Add folder is a typed path, starting on the active panel's folder. One that can't be found is warned
    // about once, then added anyway: a share may need a login, a drive may be unplugged.
    [AvaloniaFact]
    public async Task FavoritesTakeATypedPathEvenOneNotFound()
    {
        var window = await Open(new AppSettings(Favorites: [], DefaultFavoritesAdded: true));
        var editing = window.EditFavorites();
        var dialog = (FavoritesDialog)await DialogOf(window);
        dialog.GetLogicalDescendants().OfType<SplitButton>().Single().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(SplitButton.ClickEvent));
        var prompt = await DialogOf(dialog);
        var box = prompt.FindDescendantOfType<TextBox>()!;
        Assert.Equal(Left, box.Text);
        Key(prompt, Avalonia.Input.Key.Enter);
        await Settle(() => dialog.OwnedWindows.Count == 0);

        foreach (var typed in new[] { @"\\work-nas\docs\", Path.Combine(_root, "unplugged") })
        {
            var adding = dialog.AddTyped();
            prompt = await DialogOf(dialog);
            prompt.FindDescendantOfType<TextBox>()!.Text = typed;
            Key(prompt, Avalonia.Input.Key.Enter);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(prompt.GetLogicalDescendants().OfType<TextBlock>(), t => t.IsVisible && t.Text?.StartsWith("Can't find that folder") == true);
            Key(prompt, Avalonia.Input.Key.Enter);
            await adding;
        }
        Assert.Equal([Left, @"\\work-nas\docs", Path.Combine(_root, "unplugged")], dialog.Paths);
        // The share isn't marked missing just because it can't be reached from here; the local one is.
        var rows = dialog.FindControl<ListBox>("List")!.Items.OfType<ListBoxItem>().ToList();
        Assert.DoesNotContain(rows[1].GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.Contains("not found") == true);
        Assert.Contains(rows[2].GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.Contains("not found") == true);
        dialog.Close();
        await editing;
    }

    // A favorite can be changed in place; a path another favorite already has is refused.
    [AvaloniaFact]
    public async Task AFavoriteCanBeChanged()
    {
        var photos = Path.Combine(Left, "photos");
        var window = await Open(new AppSettings(Favorites: [Left, photos], DefaultFavoritesAdded: true));
        var editing = window.EditFavorites();
        var dialog = (FavoritesDialog)await DialogOf(window);
        var list = dialog.FindControl<ListBox>("List")!;
        var edit = dialog.FindControl<Button>("EditButton")!;
        Assert.False(edit.IsEnabled);
        ((ListBoxItem)list.Items[1]!).IsSelected = true;
        Assert.True(edit.IsEnabled);

        var changing = dialog.EditPicked();
        var prompt = await DialogOf(dialog);
        var box = prompt.FindDescendantOfType<TextBox>()!;
        Assert.Equal(photos, box.Text);
        box.Text = Left;
        Key(prompt, Avalonia.Input.Key.Enter);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(prompt.GetLogicalDescendants().OfType<TextBlock>(), t => t.IsVisible && t.Text == "That's already a favorite.");
        box.Text = Right;
        Key(prompt, Avalonia.Input.Key.Enter);
        await changing;
        Assert.Equal([Left, Right], dialog.Paths);
        Assert.True(((ListBoxItem)list.Items[1]!).IsSelected);
        dialog.Close();
        await editing;
    }

    // A favorite can have a name of its own, shown instead of its folder's in the star menu and quick open,
    // and carried by an export along with the favorites.
    [AvaloniaFact]
    public async Task AFavoriteCanHaveItsOwnName()
    {
        var photos = Path.Combine(Left, "photos");
        var window = await Open(new AppSettings(Favorites: [Left, photos], DefaultFavoritesAdded: true));
        var left = Panel(window, "LeftPanel");
        var editing = window.EditFavorites();
        var dialog = (FavoritesDialog)await DialogOf(window);
        ((ListBoxItem)dialog.FindControl<ListBox>("List")!.Items[1]!).IsSelected = true;
        var changing = dialog.EditPicked();
        var prompt = await DialogOf(dialog);
        var boxes = prompt.GetLogicalDescendants().OfType<TextBox>().ToList();
        Assert.Equal(photos, boxes[0].Text);
        boxes[1].Text = "  Holiday pictures ";
        Key(prompt, Avalonia.Input.Key.Enter);
        await changing;
        Assert.Contains(dialog.FindControl<ListBox>("List")!.Items.OfType<ListBoxItem>().Last().GetLogicalDescendants().OfType<TextBlock>(),
            t => t.Text == "Holiday pictures");
        dialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Save").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await editing;
        Assert.Equal("Holiday pictures", AppSettings.Read(SettingsFile).FavoriteName(photos));

        var star = left.FavoritesMenu()!;
        var item = star.Items.OfType<MenuItem>().Single(i => i.Header is Panel p && p.Children.OfType<TextBlock>().Last().Text == photos);
        Assert.Equal("Holiday pictures", ((Panel)item.Header!).Children.OfType<TextBlock>().First().Text);
        var quick = new QuickOpenDialog(window.Settings, left.Location);
        Assert.Contains(quick.GetLogicalDescendants().OfType<ListBox>().SelectMany(l => l.Items.OfType<QuickOpenItem>()), i => i.Name == "Holiday pictures" && i.Path == photos);
        // Typing a drive puts that drive first.
        var drive = Path.GetPathRoot(Left)!;
        quick.FindControl<TextBox>("Query")!.Text = drive[..2];
        Dispatcher.UIThread.RunJobs();
        var first = quick.GetLogicalDescendants().OfType<ListBox>().SelectMany(l => l.Items.OfType<QuickOpenItem>()).First();
        Assert.Equal(("Drive", drive), (first.Kind, first.Path));

        var json = SettingsTransfer.Export(window.Settings, new SettingsParts(Themes: false), "[]");
        Assert.Equal("Holiday pictures", SettingsTransfer.Import(json, new AppSettings()).Settings.FavoriteName(photos));
        Assert.Null(SettingsTransfer.Import(SettingsTransfer.Export(window.Settings, new SettingsParts(Themes: false, Favorites: false), "[]"), new AppSettings())
            .Settings.FavoriteNames);
    }

    [AvaloniaFact]
    public async Task FavoritesAreEditedInTheirOwnDialog()
    {
        var gone = Path.Combine(_root, "gone");
        var photos = Path.Combine(Left, "photos");
        var window = await Open(new AppSettings(Favorites: [Left, gone, photos], DefaultFavoritesAdded: true));
        var editing = window.EditFavorites();
        var dialog = (FavoritesDialog)await DialogOf(window);
        var list = dialog.FindControl<ListBox>("List")!;
        var rows = list.Items.OfType<ListBoxItem>().ToList();
        Assert.Equal([Left, gone, photos], dialog.Paths);
        // A folder that's gone is marked.
        Assert.Contains(rows[1].GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "gone  (not found)");

        // photos up one, the missing one out.
        rows[2].IsSelected = true;
        Button Find(string text) => dialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == text);
        Find("Move up").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal([Left, photos, gone], dialog.Paths);
        list.SelectedItems!.Clear();
        list.Items.OfType<ListBoxItem>().Last().IsSelected = true;
        Find("Remove").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Find("Save").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await editing;
        Assert.Equal([Left, photos], AppSettings.Read(SettingsFile).Favorites!);
        Assert.Equal([Left, photos], window.Settings.Favorites!);
    }

    [AvaloniaFact]
    public async Task FavoritesAreRemembered()
    {
        var window = await Open();
        Panel(window, "LeftPanel").FocusList();
        Key(window, Avalonia.Input.Key.D, RawInputModifiers.Control);
        // It joins the usual folders a fresh start has.
        Assert.Equal([.. AppSettings.DefaultFavorites, Left], AppSettings.Read(SettingsFile).Favorites ?? []);
    }

    [AvaloniaFact]
    public async Task FavoritesCanHaveSeparators()
    {
        var photos = Path.Combine(Left, "photos");
        var window = await Open(new AppSettings(Favorites: ["-", Left, "-", "-", photos, "-"], DefaultFavoritesAdded: true));
        // The panel is in Left, already a favorite, so there's no add item. Doubled and end separators
        // collapse: Left, line, photos, line, Edit.
        var menu = Panel(window, "LeftPanel").FavoritesMenu()!;
        Assert.Equal(["MenuItem", "Separator", "MenuItem", "Separator", "MenuItem"], menu.Items.Select(i => i!.GetType().Name));
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), i => i.Header is string text && text.Contains("Remove"));
        // In a folder that isn't one, adding is offered, just above Edit.
        await Panel(window, "LeftPanel").Navigate(Location.Folder(Right));
        Assert.Equal(["Ctrl+D", "Add this folder to favorites"], ((Panel)Panel(window, "LeftPanel").FavoritesMenu()!.Items.OfType<MenuItem>().SkipLast(1).Last().Header!)
            .Children.OfType<TextBlock>().Select(t => t.Text));

        var dialog = new FavoritesDialog([Left, photos]);
        dialog.FindControl<ListBox>("List")!.Items.OfType<ListBoxItem>().First().IsSelected = true;
        dialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Add separator")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal([Left, "-", photos], dialog.Paths);
        // More than one is fine.
        dialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Add separator")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(2, dialog.Paths.Count(p => p == "-"));
    }

    [AvaloniaFact]
    public async Task DensityChangesTheSpacing()
    {
        var display = new DisplaySettings(Density: Density.Compact);
        var window = await Open(new AppSettings(Display: display));
        Assert.Equal(22.0, Avalonia.Application.Current!.Resources["AppRowHeight"]);
        Assert.Equal(new Thickness(16), Avalonia.Application.Current.Resources["AppDialogMargin"]);
        // The toolbar is rebuilt with the settings, so look its first button up each time.
        double Tool() => Panel(window, "LeftPanel").GetLogicalDescendants().OfType<Button>().First(b => b.Classes.Contains("quiet") && b.Height > 0).Height;
        Assert.Equal(26, Tool());

        // The status bar's menu switches it straight away, and remembers it.
        void Pick(string name) => window.DensityMenu().Items.OfType<MenuItem>().Single(i => (string)i.Header! == name)
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Pick("Spacious");
        Assert.Equal(Density.Spacious, AppSettings.Read(SettingsFile).Display!.Density);
        Assert.Equal(32.0, Avalonia.Application.Current.Resources["AppRowHeight"]);
        Assert.Equal(36, Tool());
        Pick("Comfortable");
        Assert.Equal(30, Tool());
        File.WriteAllText(SettingsFile, "{");
        Pick("Spacious");
        Assert.Equal(Density.Comfortable, window.Settings.Display!.Density);
        Assert.NotEqual("Density: Spacious", window.FindControl<TextBlock>("StatusText")!.Text);
        Assert.Equal("{", File.ReadAllText(SettingsFile));
    }

    // Ctrl+F in the left panel, filled in by the caller, and the results tab it opens.
    private async Task<FilePanel> SearchFor(MainWindow window, Action<SearchDialog> fill)
    {
        var panel = Panel(window, "LeftPanel");
        panel.FocusList();
        Key(window, Avalonia.Input.Key.F, RawInputModifiers.Control);
        var dialog = (SearchDialog)await DialogOf(window);
        Assert.Equal(Left, dialog.FindControl<ComboBox>("RootBox")!.Text);
        fill(dialog);
        var tabs = panel.TabCount;
        dialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Search")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        // The results get a tab once something's found.
        await Settle(() => panel.TabCount > tabs && panel.Location.Search is { Done: true });
        Dispatcher.UIThread.RunJobs();
        return panel;
    }

    [AvaloniaFact]
    public async Task ArchivesInSearchResultsCanBeExtracted()
    {
        var sub = Directory.CreateDirectory(Path.Combine(Left, "deeper")).FullName;
        string[] two = [Path.Combine(Left, "notes.md"), Path.Combine(Left, "report 2.txt")];
        Archives.Create(Path.Combine(Left, "one.zip"), two, new ArchiveOptions(), new Operation());
        Archives.Create(Path.Combine(sub, "two.zip"), two, new ArchiveOptions(), new Operation());
        // Already one folder, and one file: these still get a folder named after the archive.
        Archives.Create(Path.Combine(sub, "pack.zip"), [Path.Combine(Left, "photos")], new ArchiveOptions(), new Operation());
        Archives.Create(Path.Combine(sub, "single.zip"), [Path.Combine(Left, "report 10.txt")], new ArchiveOptions(), new Operation());
        // Menus saved with the commands that were folded in get the two that are left.
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false),
            Display: new DisplaySettings(Menu: ["ExtractHere", "ExtractToFolder", "ExtractToOther", "ExtractToOtherFolders", "ExtractAll"])));
        var panel = await SearchFor(window, d => d.FindControl<ComboBox>("NameBox")!.Text = "*.zip");
        Assert.Equal(["one.zip", "pack.zip", "single.zip", "two.zip"], Names(panel).Order());
        panel.SelectAll();
        var menu = window.ShowContextMenu(panel, panel.List);
        var items = menu.Items.OfType<MenuItem>().ToList();
        menu.Close();
        // Where a result lives always comes first, with a line under it.
        Assert.Equal(["Show in its folder", "Extract here", "Extract to the other panel"], items.Select(i => i.Header as string));
        Assert.IsType<Separator>(menu.Items[1]);

        // Each goes into a folder named after it beside the archive, not in the folder the search started from.
        items[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await Settle(() => File.Exists(Path.Combine(Left, "one", "notes.md")) && File.Exists(Path.Combine(sub, "two", "report 2.txt"))
            && File.Exists(Path.Combine(sub, "pack", "photos", "beach.jpg")) && File.Exists(Path.Combine(sub, "single", "report 10.txt")), tries: 200);
        Assert.False(Directory.Exists(Path.Combine(Left, "two")));

        // Or the same in the other panel.
        items[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await Settle(() => File.Exists(Path.Combine(Right, "one", "notes.md")) && File.Exists(Path.Combine(Right, "two", "report 2.txt"))
            && File.Exists(Path.Combine(Right, "pack", "photos", "beach.jpg")) && File.Exists(Path.Combine(Right, "single", "report 10.txt")), tries: 200);

        // A second time, the folders get free names rather than mixing in.
        await window.ExtractArchiveFiles([Path.Combine(sub, "pack.zip")], Right, ownFolder: true);
        Assert.True(File.Exists(Path.Combine(Right, "pack (2)", "photos", "beach.jpg")));

        // Other things that work on files anywhere on disk show here too.
        window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false),
            Display: new DisplaySettings(Menu: ["CopyAs", "MoveAs", "Open", "Explorer", "Terminal", "AddToArchive"])));
        panel = await SearchFor(window, d => d.FindControl<ComboBox>("NameBox")!.Text = "two.zip");
        panel.SelectAll();
        menu = window.ShowContextMenu(panel, panel.List);
        // Listed in the menu as well, it still shows once, at the top.
        Assert.Equal(["Show in its folder", "Copy as…", "Move as…", "Show in Explorer", "Open terminal here"], menu.Items.OfType<MenuItem>().Select(i => i.Header as string));
        menu.Close();
    }

    [AvaloniaFact]
    public async Task SearchTabsRestoreSavedMatchesAndReadPreviewsFromDisk()
    {
        Write("left/example.cs", "private context\n  Needle\n");
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false)));
        await SearchFor(window, d =>
        {
            d.FindControl<ComboBox>("NameBox")!.Text = "*.cs";
            d.FindControl<ComboBox>("TextQuery")!.Text = "Needle";
            d.FindControl<CheckBox>("MatchCase")!.IsChecked = true;
        });
        window.Close();
        var cache = Path.ChangeExtension(SettingsFile, "searches.json");
        Assert.DoesNotContain("private context", File.ReadAllText(cache));
        Assert.DoesNotContain("private context", File.ReadAllText(SettingsFile));
        Write("left/example.cs", "changed context\n  Needle\n");
        Write("left/later.cs", "Needle");

        var again = new MainWindow(null, null, SettingsFile);
        _windows.Add(again);
        again.Show();
        var panel = Panel(again, "LeftPanel");
        await Settle(() => panel.Location.Search is { Done: true, Restored: true });
        Assert.Equal(["example.cs"], Names(panel));
        Assert.Equal(2, panel.Current!.Hit!.Row);
        Assert.Equal(3, panel.Current.Hit.Column);
        var preview = panel.FindControl<TextBlock>("PreviewText")!;
        await Settle(() => preview.Inlines!.Text?.Contains("changed context") == true);
        await panel.SwitchTab(0);
        Assert.True(panel.LastSearch!.MatchCase);
        Assert.Equal("Needle", panel.LastSearch.Text);
        Assert.Equal("*.cs", panel.LastSearch.Name);
        await panel.SwitchTab(1);
        await panel.Refresh();
        await Settle(() => Names(panel).Count == 2);
        await panel.CloseTab();
        again.Close();
        Assert.False(File.Exists(cache));
    }

    [AvaloniaFact]
    public async Task CtrlFSearchesHereAndOpensResultsInANewTab()
    {
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false)));
        var panel = await SearchFor(window, d => d.FindControl<ComboBox>("NameBox")!.Text = "*.jpg *.md");
        Assert.Equal(2, panel.TabCount);
        Assert.Equal(["notes.md", "beach.jpg"], Names(panel).Order().Reverse());
        Assert.True(panel.List.Columns.Single(c => c.Tag as string == "Folder").IsVisible);
        Assert.False(panel.FindControl<Border>("SearchPreview")!.IsVisible);
        Assert.Equal("Search: *.jpg *.md", FilePanel.TabTitle(panel.Location));
        Assert.Equal(["*.jpg *.md"], window.Settings.RecentNames!);

        // Show in its folder opens the result's folder in another new tab, with it picked; the results stay.
        panel.Select("beach.jpg");
        await panel.ShowInItsFolder();
        Assert.Equal(3, panel.TabCount);
        Assert.Equal(Path.Combine(Left, "photos"), panel.Location.Path);
        Assert.Equal("beach.jpg", panel.Current!.Name);
        Assert.False(panel.List.Columns.Single(c => c.Tag as string == "Folder").IsVisible);
        await panel.SwitchTab(1);
        Assert.Equal(LocationKind.Search, panel.Location.Kind);
        Assert.Equal(2, Names(panel).Count);

        // Enter on an archive opens it in a new tab of its own, as it would in its folder.
        Archives.Create(Path.Combine(Left, "photos", "pack.zip"), [Path.Combine(Left, "notes.md")], new ArchiveOptions(), new Operation());
        panel = await SearchFor(window, d => d.FindControl<ComboBox>("NameBox")!.Text = "pack.zip");
        var tabs = panel.TabCount;
        panel.Select("pack.zip");
        await panel.OpenCurrent();
        Assert.Equal(tabs + 1, panel.TabCount);
        Assert.Equal(LocationKind.Archive, panel.Location.Kind);
        Assert.Equal(["notes.md"], Names(panel));
    }

    [AvaloniaFact]
    public async Task TheNameColumnCanBeDraggedWiderThanThePanel()
    {
        var window = await Open();
        var list = Panel(window, "LeftPanel").List;
        var name = list.Columns.First(c => c.SortMemberPath == "Name");
        var others = list.Columns.Where(c => c.IsVisible && c != name).Select(c => c.ActualWidth).ToList();
        var start = name.ActualWidth;
        void Drag(double by)
        {
            var header = list.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => Equals(h.Content, name.Header));
            var edge = header.TranslatePoint(new Point(header.Bounds.Width - 1, header.Bounds.Height / 2), window)!.Value;
            window.MouseMove(edge);
            window.MouseDown(edge, MouseButton.Left);
            for (var x = 1; x <= 20; x++) window.MouseMove(edge + new Point(by * x / 20, 0));
            window.MouseUp(edge + new Point(by, 0), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        // Wider than the panel: the other columns keep their widths and move over.
        Drag(200);
        Assert.Equal(start + 200, name.ActualWidth, 1);
        Assert.Equal(others, list.Columns.Where(c => c.IsVisible && c != name).Select(c => c.ActualWidth));
        Assert.False(name.Width.IsStar);

        // Back down and it fills the panel again.
        Drag(-300);
        await Settle(() => name.Width.IsStar);
        Assert.Equal(start, name.ActualWidth, 1);
    }

    [AvaloniaFact]
    public async Task ColumnsAreChosenFromTheHeadersMenu()
    {
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false)));
        var panel = Panel(window, "LeftPanel");
        List<string> Shown() => panel.List.Columns.Where(c => c.IsVisible).OrderBy(c => c.DisplayIndex).Select(c => c.SortMemberPath ?? c.Tag as string ?? "").ToList();
        List<(string, bool)> Menu() => panel.ColumnsMenu().Items.OfType<MenuItem>().Select(i => ((string)i.Header!, i.IsChecked)).ToList();
        void Click(string key) => panel.ColumnsMenu().Items.OfType<MenuItem>().Single(i => (string)i.Header! == key)
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

        Assert.Equal(["Name", "Size", "Type", "Modified"], Shown());
        Assert.Equal([("Size", true), ("Type", true), ("Modified", true)], Menu());
        Click("Size");
        Assert.Equal(["Name", "Type", "Modified"], Shown());
        Assert.Equal(["Size"], window.Settings.Display!.HiddenColumns!);

        // Results have their own set, and start without Type.
        panel = await SearchFor(window, d => d.FindControl<ComboBox>("NameBox")!.Text = "*.txt");
        Assert.Equal(["Name", "Folder", "Size", "Modified"], Shown());
        Assert.Equal([("Folder", true), ("Size", true), ("Type", false), ("Modified", true)], Menu());
        Click("Type");
        Click("Folder");
        Assert.Equal(["Name", "Size", "Type", "Modified"], Shown());
        Assert.True(panel.List.Columns.First(c => c.SortMemberPath == "Name").Width.IsStar);

        // Back in the folder, its own choice still holds.
        await panel.SwitchTab(0);
        Assert.Equal(["Name", "Type", "Modified"], Shown());
    }

    [AvaloniaFact]
    public async Task InResultsNameFitsTheFilesAndFolderGetsTheRest()
    {
        Write("left/a longer report name for the search results.txt", "");
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false)));
        window.Width = 1200;
        Key(window, Avalonia.Input.Key.F9);
        var list = (await SearchFor(window, d => d.FindControl<ComboBox>("NameBox")!.Text = "*.txt")).List;
        var name = list.Columns.First(c => c.SortMemberPath == "Name");
        var folder = list.Columns.First(c => c.SortMemberPath == "Folder");
        var others = list.Columns.Where(c => c.IsVisible && c != name).Select(c => c.ActualWidth).ToList();
        var start = name.ActualWidth;
        Assert.InRange(name.ActualWidth, 200, 400);
        Assert.True(folder.ActualWidth > name.ActualWidth);

        // Dragging Name wider pushes the rest over; none of them shrink.
        var header = list.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => Equals(h.Content, name.Header));
        var edge = header.TranslatePoint(new Point(header.Bounds.Width - 1, header.Bounds.Height / 2), window)!.Value;
        window.MouseMove(edge);
        window.MouseDown(edge, MouseButton.Left);
        for (var x = 1; x <= 20; x++) window.MouseMove(edge + new Point(10 * x, 0));
        window.MouseUp(edge + new Point(200, 0), MouseButton.Left);
        await Settle(() => true);
        Assert.False(name.Width.IsStar);
        Assert.Equal(start + 200, name.ActualWidth, 1);
        Assert.Equal(others, list.Columns.Where(c => c.IsVisible && c != name).Select(c => c.ActualWidth));

        await SearchFor(window, d => d.FindControl<ComboBox>("NameBox")!.Text = "report*.txt");
        Assert.InRange(name.ActualWidth, 120, 180);
        Assert.True(folder.ActualWidth > others[0]);
    }

    [AvaloniaFact]
    public async Task ResultsSortByClickingAHeaderAndGoToCommands()
    {
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false)));
        var panel = await SearchFor(window, d => d.FindControl<ComboBox>("NameBox")!.Text = "*.txt *.md *.jpg");
        void ClickHeader(string label)
        {
            var column = panel.List.Columns.Single(c => c.SortMemberPath == label);
            var header = panel.List.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => Equals(h.Content, column.Header));
            var point = header.TranslatePoint(new Point(10, header.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        var before = Names(panel);
        ClickHeader("Name");
        Assert.Equal(before.AsEnumerable().Reverse(), Names(panel));
        ClickHeader("Name");
        Assert.Equal(before, Names(panel));
        // The rows only have labels for these, so the grid wouldn't sort them unless told it may. (Type is off in results.)
        foreach (var (label, sort) in new[] { ("Size", SortColumn.Size), ("Modified", SortColumn.Modified), ("Folder", SortColumn.Folder) })
        {
            ClickHeader(label);
            Assert.Equal(sort, panel.Sort);
        }
        Assert.Equal(["notes.md", "report 2.txt", "report 10.txt", "beach.jpg"], Names(panel));

        // A command gets the picked results, which live in different folders.
        var output = Path.Combine(Right, "picked.txt");
        var command = new CustomCommand("abc", "List", $"cmd.exe /c echo {{files}} > \"{output}\"");
        panel.List.SelectAll();
        window.RunCommand(command, panel);
        await Settle(() => File.Exists(output) && File.ReadAllText(output).Contains("beach.jpg"), tries: 200);
    }

    [AvaloniaFact]
    public async Task ASearchCanSkipOtherFoldersOrNone()
    {
        var hidden = Path.Combine(Left, "node_modules");
        Directory.CreateDirectory(hidden);
        File.WriteAllText(Path.Combine(hidden, "deep.md"), "x");
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false)));

        // The defaults skip node_modules, and the dialog says so quietly.
        var panel = await SearchFor(window, d =>
        {
            Assert.StartsWith("Skipping 6 folders: $Recycle.Bin", d.FindControl<TextBlock>("SkipSummary")!.Text);
            Assert.False(d.FindControl<StackPanel>("SkipEditor")!.IsVisible);
            d.FindControl<ComboBox>("NameBox")!.Text = "*.md";
        });
        Assert.Equal(["notes.md"], Names(panel));

        // Skip nothing, for this search only.
        panel = await SearchFor(window, d =>
        {
            d.FindControl<Button>("SkipChange")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(d.FindControl<StackPanel>("SkipEditor")!.IsVisible);
            d.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Skip nothing")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Skipping no folders.", d.FindControl<TextBlock>("SkipSummary")!.Text);
        });
        Assert.Equal(["deep.md", "notes.md"], Names(panel).Order());
        Assert.Equal(SearchRun.DefaultExcluded, window.Settings.Search?.ExcludedList ?? SearchRun.DefaultExcluded);

        // Ctrl+F from those results starts from the same choice.
        Key(window, Avalonia.Input.Key.F, RawInputModifiers.Control);
        var again = (SearchDialog)await DialogOf(window);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Skipping no folders.", again.FindControl<TextBlock>("SkipSummary")!.Text);
        again.Close();
    }

    [AvaloniaFact]
    public async Task CodePreviewKeepsTheMatchInsideAColoredString()
    {
        Write("left/example.cs", "return \"file\" + 42; // name");
        var window = await Open(new AppSettings(ColorTheme: "Dark", Search: new SearchSettings(UseEverything: false)));
        var panel = await SearchFor(window, d => d.FindControl<ComboBox>("TextQuery")!.Text = "ile");
        panel.Select("example.cs");
        var runs = panel.FindControl<TextBlock>("PreviewText")!.Inlines!.OfType<Avalonia.Controls.Documents.Run>().ToList();
        var theme = AppThemes.All.Single(t => t.Name == "Dark");
        var match = runs.Single(r => r.Text == "ile");
        Assert.Equal(Avalonia.Media.FontWeight.Bold, match.FontWeight);
        void Check(string token, string color) => Assert.Equal(Avalonia.Media.Color.Parse(color),
            ((Avalonia.Media.ISolidColorBrush)runs.Single(r => r.Text == token).Foreground!).Color);
        Check("return", theme.KeywordColor);
        Check("ile", theme.StringColor);
        Check("42", theme.NumberColor);
        Check("// name", theme.CommentColor);
        try
        {
            AppThemes.Apply(theme with { CodeString = "#FF9900" });
            Dispatcher.UIThread.RunJobs();
            Check("ile", "#FF9900");
        }
        finally { AppThemes.Apply(theme); }
    }

    [AvaloniaFact]
    public async Task PreviewStepsThroughMatchesOnTheSameAndDifferentLines()
    {
        Write("left/matches.cs", "test1 Test2\nbetween\ntest3\n");
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false)));
        var panel = await SearchFor(window, d =>
        {
            d.FindControl<ComboBox>("TextQuery")!.Text = @"test\d";
            d.FindControl<CheckBox>("UseRegex")!.IsChecked = true;
        });
        var count = panel.FindControl<TextBlock>("MatchCount")!;
        var text = panel.FindControl<TextBlock>("PreviewText")!;
        var bands = panel.FindControl<Panel>("MatchBands")!;
        void Click(string name) => panel.FindControl<Button>(name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        bool Active(string value) => text.Inlines!.OfType<Avalonia.Controls.Documents.Run>()
            .Any(run => run.Text == value && run.FontWeight == Avalonia.Media.FontWeight.Bold);
        await Settle(() => count.Text == "1 of 3" && count.Bounds.Width > 0);
        await Settle(() => Active("test1") && bands.Children.Count == 2);
        Assert.True(bands.Children[0].Opacity > bands.Children[1].Opacity);
        Click("NextMatch");
        await Settle(() => count.Text == "2 of 3" && Active("Test2"));
        Assert.Equal((1, 7), (panel.CurrentMatch!.Row, panel.CurrentMatch.Column));
        Click("ExpandPreview");
        await Settle(() => Active("Test2"));
        Click("NextMatch");
        await Settle(() => count.Text == "3 of 3" && Active("test3"));
        Assert.Equal((3, 1), (panel.CurrentMatch!.Row, panel.CurrentMatch.Column));
        Assert.True(bands.Children[1].Opacity > bands.Children[0].Opacity);
        Key(window, Avalonia.Input.Key.G, RawInputModifiers.Control);
        await Settle(() => Active("test1"));
        Key(window, Avalonia.Input.Key.G, RawInputModifiers.Control | RawInputModifiers.Shift);
        await Settle(() => Active("test3"));
    }

    [AvaloniaFact]
    public async Task PreviewFillsThePaneAndExpandsAroundTheMatch()
    {
        Write("left/long.cs", string.Join('\n', Enumerable.Range(1, 500).Select(i => i == 240 ? "needle" : $"row {i}")));
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false, Preview: PreviewPlacement.Right)));
        var panel = await SearchFor(window, d => d.FindControl<ComboBox>("TextQuery")!.Text = "needle");
        var scroll = panel.FindControl<ScrollViewer>("PreviewScroll")!;
        var text = panel.FindControl<TextBlock>("PreviewText")!;
        var expand = panel.FindControl<Button>("ExpandPreview")!;
        bool Shows(string value) => text.Inlines!.Text?.Contains(value) == true;
        void Click(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        await Settle(() => Shows("row 230") && Shows("row 250"));
        Assert.True(scroll.Extent.Height >= scroll.Viewport.Height - 16);
        Key(window, Avalonia.Input.Key.M, RawInputModifiers.Control);
        await Settle(() => scroll.Offset.Y > 100 && Shows("needle"));
        Key(window, Avalonia.Input.Key.E, RawInputModifiers.Control);
        await Settle(() => scroll.Offset.Y > 3000 && Shows("needle"));
        Assert.Equal("Back to match", expand.Content);
        Assert.Equal("Back to match (Ctrl+E)", ToolTip.GetTip(expand));
        scroll.ScrollToEnd();
        await Settle(() => Shows("row 500"));
        Assert.False(Shows("needle"));
        scroll.ScrollToHome();
        await Settle(() => Shows("row 1\n") || Shows("row 1\r"));
        Click(expand);
        await Settle(() => Shows("needle") && scroll.Offset.Y < 16);
        Assert.Equal("Show entire file", expand.Content);
    }

    [AvaloniaFact]
    public async Task AutoPreviewFollowsPanelWidth()
    {
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false)));
        window.Width = 1200;
        var panel = await SearchFor(window, d => d.FindControl<ComboBox>("TextQuery")!.Text = "notes");
        var preview = panel.FindControl<Border>("SearchPreview")!;
        await Settle(() => preview.Bounds.Height > 0);
        void Drag(string name, Point delta)
        {
            var splitter = panel.FindControl<GridSplitter>(name)!;
            window.UpdateLayout();
            var start = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(start + delta / 2);
            window.MouseMove(start + delta);
            window.MouseUp(start + delta, MouseButton.Left);
        }
        Assert.Equal(2, Grid.GetRow(preview));
        var height = preview.Bounds.Height;
        Drag("PreviewBelowSplitter", new Point(0, -40));
        await Settle(() => preview.Bounds.Height > height);
        var resized = preview.Bounds.Height;
        Key(window, Avalonia.Input.Key.F9);
        await Settle(() => Grid.GetColumn(preview) == 2 && preview.Bounds.Width > 0);
        Assert.Equal(0, Grid.GetRow(preview));
        var width = preview.Bounds.Width;
        Drag("PreviewRightSplitter", new Point(-40, 0));
        await Settle(() => preview.Bounds.Width > width);
        window.Width = 900;
        await Settle(() => Grid.GetRow(preview) == 2 && preview.Bounds.Height == resized);
        Assert.Equal(0, Grid.GetColumn(preview));
        window.ApplySettings(window.Settings with { Search = window.Settings.Search! with { Preview = PreviewPlacement.Right } });
        await Settle(() => Grid.GetColumn(preview) == 2);
    }

    [AvaloniaFact]
    public async Task SearchPreviewsStayOnTheSelectedPathAsMatchesArrive()
    {
        var window = await Open();
        var panel = Panel(window, "LeftPanel");
        var search = new SearchRun(new SearchQuery(Right, Text: "needle", UseEverything: false));
        FileEntry Result(string folder)
        {
            var path = Write($"left/{folder}/same.txt", $"needle in {folder}");
            return new FileEntry("same.txt", path, false, Hit: SearchRun.FindText(path, search.Query.TextMatcher()!));
        }

        var first = Result("one");
        var second = Result("two");
        search.Add(first);
        search.Add(second);
        await panel.Navigate(Location.Searching(search));
        window.UpdateLayout();
        var rows = (IList<FileRow>)panel.List.ItemsSource!;
        var preview = panel.FindControl<TextBlock>("PreviewText")!;
        panel.List.SelectedItem = rows.Single(r => r.Entry == second);
        Assert.Same(second, panel.Current);
        Assert.Same(second.Hit, panel.CurrentMatch);
        Assert.Contains("needle in two", preview.Inlines!.Text);
        for (var i = 0; i < 300; i++)
            search.Add(first with { Name = $"{i}.txt", Path = Path.Combine(Left, $"{i}.txt") });
        await Settle(() => Names(panel).Count == 302);
        Assert.Same(rows, panel.List.ItemsSource);
        Assert.Same(second, panel.Current);
        panel.List.SelectedItem = rows.Single(r => r.Entry == first);
        Assert.Contains("needle in one", preview.Inlines.Text);
        panel.List.SelectedItem = rows.Single(r => r.Entry == second);
        await search.Start();
        await Settle(() => panel.List.ItemsSource != rows);
        Assert.Same(second, Assert.Single(panel.SelectedEntries));
        Assert.Contains("needle in two", preview.Inlines.Text);
    }

    [AvaloniaFact]
    public async Task TextSearchShowsTheMatchAndDeletedResultsGo()
    {
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false),
            Operations: new OperationSettings(ConfirmDelete: false, UseRecycleBin: false)));
        var panel = await SearchFor(window, d => d.FindControl<ComboBox>("TextQuery")!.Text = "t");
        // "ten", "two" and "notes" have a t; "sand" doesn't.
        Assert.Equal(["notes.md", "report 10.txt", "report 2.txt"], Names(panel).Order());
        panel.Select("report 10.txt");
        Assert.True(panel.FindControl<Border>("SearchPreview")!.IsVisible);
        var position = panel.FindControl<TextBlock>("MatchPosition")!;
        Assert.Equal("Line 1, column 1", position.Text);
        Assert.Contains("ten", panel.FindControl<TextBlock>("PreviewText")!.Inlines!.Text);

        panel.Select("notes.md");
        Assert.Equal("Line 1, column 3", position.Text);
        Key(window, Avalonia.Input.Key.Delete);
        // Without the Recycle Bin it always asks.
        var confirm = await DialogOf(window);
        confirm.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Delete")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => !File.Exists(Path.Combine(Left, "notes.md")) && Names(panel).Count == 2);

        // A refresh runs it again.
        Write("left/photos/tide.txt", "tide");
        await panel.Refresh();
        await Settle(() => panel.Location.Search is { Done: true } && Names(panel).Count == 3);
    }

    [AvaloniaFact]
    public async Task TypedSearchBoxesAreUsed()
    {
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false)));
        Panel(window, "LeftPanel").FocusList();
        Key(window, Avalonia.Input.Key.F, RawInputModifiers.Control);
        var dialog = (SearchDialog)await DialogOf(window);
        var text = dialog.FindControl<ComboBox>("TextQuery")!;
        text.Focus();
        Dispatcher.UIThread.RunJobs();
        dialog.KeyTextInput("sand");
        Dispatcher.UIThread.RunJobs();
        var name = dialog.FindControl<ComboBox>("NameBox")!;
        name.Focus();
        Dispatcher.UIThread.RunJobs();
        dialog.KeyTextInput("*.jpg");
        Dispatcher.UIThread.RunJobs();
        var query = dialog.Build()!;
        Assert.Equal("sand", query.Text);
        Assert.Equal("*.jpg", query.Name);

        // Enter in the text box searches with what was typed.
        text.Focus();
        Dispatcher.UIThread.RunJobs();
        dialog.KeyPress(Avalonia.Input.Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Settle(() => Panel(window, "LeftPanel").Location.Search is { Done: true });
        var search = Panel(window, "LeftPanel").Location.Search!;
        Assert.Equal("sand", search.Query.Text);
        Assert.Equal(["beach.jpg"], search.Snapshot().Select(e => e.Name));
    }

    [AvaloniaFact]
    public async Task NothingFoundStaysInTheDialogAndTheTabRemembers()
    {
        var window = await Open(new AppSettings(Search: new SearchSettings(UseEverything: false)));
        var panel = Panel(window, "LeftPanel");
        panel.FocusList();
        Key(window, Avalonia.Input.Key.F, RawInputModifiers.Control);
        var dialog = (SearchDialog)await DialogOf(window);
        var name = dialog.FindControl<ComboBox>("NameBox")!;
        var search = dialog.FindControl<Button>("SearchButton")!;
        var status = dialog.FindControl<TextBlock>("Status")!;

        // Nothing found: no empty tab, and the dialog stays with the search in it to fix.
        name.Text = "*.nope";
        search.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => status.Text == "Nothing found.");
        Assert.True(dialog.IsVisible);
        Assert.True(search.IsEnabled);
        Assert.Equal(1, panel.TabCount);
        Assert.Equal("*.nope", name.Text);

        // Fixed, it finds something and the results open.
        name.Text = "*.md";
        search.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Settle(() => panel.TabCount == 2 && panel.Location.Search is { Done: true });
        Assert.False(dialog.IsVisible);
        Assert.Equal(["notes.md"], Names(panel));

        // Back on the folder's tab, Ctrl+F starts from what was looked for there.
        await panel.SwitchTab(0);
        panel.FocusList();
        Key(window, Avalonia.Input.Key.F, RawInputModifiers.Control);
        var again = (SearchDialog)await DialogOf(window);
        Assert.Equal("*.md", again.FindControl<ComboBox>("NameBox")!.Text);
        Assert.Equal(Left, again.FindControl<ComboBox>("RootBox")!.Text);
        again.Close();

        // Another tab has its own, and starts empty.
        var other = Panel(window, "RightPanel");
        other.FocusList();
        Key(window, Avalonia.Input.Key.F, RawInputModifiers.Control);
        var fresh = (SearchDialog)await DialogOf(window);
        Assert.True(string.IsNullOrEmpty(fresh.FindControl<ComboBox>("NameBox")!.Text));
        var lookIn = fresh.FindControl<ComboBox>("RootBox")!;
        Assert.True(lookIn.IsEditable);
        Assert.Equal(Right, lookIn.Text);
        Assert.Equal(Left, Assert.Single(lookIn.Items));
        lookIn.SelectedIndex = 0;
        Assert.Equal(Left, fresh.Build()!.Root);
        fresh.Close();
    }

    [AvaloniaFact]
    public async Task InvalidSearchInputDoesNotPreventClosing()
    {
        var window = await Open();
        Panel(window, "LeftPanel").FocusList();
        Key(window, Avalonia.Input.Key.F, RawInputModifiers.Control);
        var dialog = (SearchDialog)await DialogOf(window);
        var root = dialog.FindControl<ComboBox>("RootBox")!;
        root.Text = "";
        Assert.Null(dialog.Build());
        root.Text = "\"\"";
        Assert.Null(dialog.Build());
        root.Text = Left;
        var size = dialog.FindControl<NumericUpDown>("MaxSize")!;
        size.Value = 8796093022208m;
        Assert.Null(dialog.Build());
        size.Value = null;
        root.Text = "   ";
        dialog.Close();
        Assert.False(dialog.IsVisible);
    }

    [AvaloniaFact]
    public async Task ABadSearchIsRefusedInTheDialog()
    {
        var window = await Open();
        Panel(window, "LeftPanel").FocusList();
        Key(window, Avalonia.Input.Key.F, RawInputModifiers.Control);
        var dialog = (SearchDialog)await DialogOf(window);
        dialog.FindControl<ComboBox>("TextQuery")!.Text = "(";
        dialog.FindControl<CheckBox>("UseRegex")!.IsChecked = true;
        Assert.Null(dialog.Build());
        Assert.Contains("regular expression", dialog.FindControl<TextBlock>("Problem")!.Text);
        dialog.FindControl<CheckBox>("UseRegex")!.IsChecked = false;
        dialog.FindControl<ComboBox>("RootBox")!.Text = Path.Combine(_root, "nowhere");
        Assert.Null(dialog.Build());
        dialog.Close();
    }

    // Not a check: renders the window so it can be looked at. Set SPLIT_SCREENSHOTS to a folder to get the pictures.
    [AvaloniaFact]
    public async Task Screenshots()
    {
        var folder = Environment.GetEnvironmentVariable("SPLIT_SCREENSHOTS");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "SPLIT_SCREENSHOTS isn't set.");
        foreach (var theme in new[] { "Dark", "Light", "Dracula" })
        {
            var window = await Open(new AppSettings(ColorTheme: theme, Operations: new OperationSettings(ConfirmCopyMove: false),
                Commands: [new CustomCommand("bash", "Bash", "cmd.exe /k cd /d {folder}", Label: "cmd", Description: "A prompt in this folder"),
                    new CustomCommand("pad", "Notepad", "notepad.exe {file}")],
                Display: new DisplaySettings(Toolbar: [.. ToolbarItems.DefaultKeys, "Command:bash", "Command:pad", MenuItems.Split(["NewFolder", "NewFile", "MoveToNewFolder", "NewArchive"]), MenuItems.Split(["CopyToOther", "CopyAs"])],
                    Menu: [.. MenuItems.DefaultKeys, "Separator", "Group:Command:bash|Command:pad|Terminal"])));
            window.Width = 1100;
            window.Height = 620;
            Panel(window, "LeftPanel").Select("report 2.txt");
            Panel(window, "LeftPanel").FocusList();
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()?.Save(Path.Combine(folder!, $"window-{theme}.png"), PngBitmapEncoderOptions.Default);
            if (theme == "Dark")
            {
                window.KeyTextInput("*rep");
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame()?.Save(Path.Combine(folder!, "window-filter.png"), PngBitmapEncoderOptions.Default);
                Key(window, Avalonia.Input.Key.Escape);
                var left = Panel(window, "LeftPanel");
                await left.CalculateSizes();
                left.Select("notes.md");
                var menu = window.ShowContextMenu(left, left.List);
                await Task.Delay(500, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame()?.Save(Path.Combine(folder!, "window-menu.png"), PngBitmapEncoderOptions.Default);
                menu.Close();
                // Tabs above the list, then standing up between the panels.
                await left.NewTab(Location.Folder(Path.Combine(Left, "photos")));
                await Panel(window, "RightPanel").NewTab(Location.Computer);
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame()?.Save(Path.Combine(folder!, "window-tabs.png"), PngBitmapEncoderOptions.Default);
                var center = await Open(new AppSettings(ColorTheme: theme, Display: new DisplaySettings(Tabs: TabPlacement.Center)));
                center.Width = 1100;
                center.Height = 620;
                await Panel(center, "LeftPanel").NewTab(Location.Folder(Path.Combine(Left, "photos")));
                await Panel(center, "RightPanel").NewTab(Location.Computer);
                Dispatcher.UIThread.RunJobs();
                center.CaptureRenderedFrame()?.Save(Path.Combine(folder!, "window-tabs-center.png"), PngBitmapEncoderOptions.Default);
                center.Close();
                window.Activate();
                foreach (var density in Enum.GetValues<Density>())
                {
                    DensityStyles.Apply(density);
                    var favorites = new FavoritesDialog(["shell:Desktop", "shell:Downloads", "-", Left, Path.Combine(Left, "photos")]);
                    favorites.Show();
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(300, TestContext.Current.CancellationToken);
                    Dispatcher.UIThread.RunJobs();
                    favorites.CaptureRenderedFrame()?.Save(Path.Combine(folder!, $"dialog-favorites-{density}.png"), PngBitmapEncoderOptions.Default);
                    favorites.Close();
                }
                DensityStyles.Apply(Density.Comfortable);
                var searching = new SearchDialog(window.Settings, Left);
                searching.Show();
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(300, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                searching.CaptureRenderedFrame()?.Save(Path.Combine(folder!, "dialog-search.png"), PngBitmapEncoderOptions.Default);
                searching.Close();
                await DeviceShots(window, folder!);
                await DialogShots(window, folder!);
                var editor = new ThemeEditorDialog(new ThemeCatalog(SettingsFile), "Dark");
                editor.Show();
                Dispatcher.UIThread.RunJobs();
                editor.GetVisualDescendants().OfType<NumericUpDown>().Single(n => n.Name == "CornerRadius").Value = 8;
                editor.GetVisualDescendants().OfType<ScrollViewer>().First(v => v.Content is StackPanel { Name: "ColorRows" }).ScrollToEnd();
                await Task.Delay(500, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
                editor.CaptureRenderedFrame()?.Save(Path.Combine(folder!, "dialog-theme-editor.png"), PngBitmapEncoderOptions.Default);
                editor.Close();
            }
            window.Close();
        }
    }

    // The drive list, and the first device plugged in, if there is one.
    private async Task DeviceShots(MainWindow window, string folder)
    {
        var right = Panel(window, "RightPanel");
        await right.Navigate(Location.Computer);
        window.CaptureRenderedFrame()?.Save(Path.Combine(folder, "window-drives.png"), PngBitmapEncoderOptions.Default);
        if (Devices.List().FirstOrDefault() is not { } device)
        {
            await right.Navigate(Location.Folder(Right));
            return;
        }
        await right.Navigate(Location.OnDevice(device.Path, device.Name, Location.Computer));
        var storage = Names(right).FirstOrDefault();
        if (storage != null)
        {
            right.Select(storage);
            await right.OpenCurrent();
        }
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Save(Path.Combine(folder, "window-device.png"), PngBitmapEncoderOptions.Default);
        await right.Navigate(Location.Folder(Right));
    }

    private async Task DialogShots(MainWindow window, string folder)
    {
        async Task Shot(Action open, string name, Action<Window>? fill = null)
        {
            open();
            var dialog = await DialogOf(window);
            fill?.Invoke(dialog);
            await Task.Delay(1200, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            dialog.CaptureRenderedFrame()?.Save(Path.Combine(folder, $"dialog-{name}.png"), PngBitmapEncoderOptions.Default);
            dialog.Close();
            await Settle(() => window.OwnedWindows.Count == 0);
        }
        await Shot(() => Key(window, Avalonia.Input.Key.O, RawInputModifiers.Control | RawInputModifiers.Shift), "quickopen",
            d => d.FindDescendantOfType<TextBox>()!.Text = "system32");
        await Shot(() => Key(window, Avalonia.Input.Key.O, RawInputModifiers.Control | RawInputModifiers.Shift), "quickopen-empty");
        await Shot(() => _ = window.EditFavorites(), "favorites", d =>
        {
            var list = d.FindControl<ListBox>("List")!;
            foreach (var path in new[] { Left, Path.Combine(Left, "photos"), Path.Combine(_root, "gone") }) list.Items.Add(FavoritesDialog.Row(path));
            ((ListBoxItem)list.Items[1]!).IsSelected = true;
        });
        await Shot(() => Key(window, Avalonia.Input.Key.P, RawInputModifiers.Control), "palette",
            d => d.FindControl<TextBox>("Query")!.Text = "copy");
        await Shot(() => Key(window, Avalonia.Input.Key.OemComma, RawInputModifiers.Control), "settings");
        await Shot(() => _ = window.Customize(menu: false), "customize-toolbar");
        await Shot(() => _ = window.Customize(menu: true), "customize-menu");
        await Shot(() => Key(window, Avalonia.Input.Key.OemComma, RawInputModifiers.Control), "settings-panels",
            d => d.FindControl<TabControl>("Tabs")!.SelectedIndex = 1);
        await Shot(() => Key(window, Avalonia.Input.Key.OemComma, RawInputModifiers.Control), "settings-commands",
            d => d.FindControl<TabControl>("Tabs")!.SelectedIndex = SettingsDialog.CommandsTab);
        await Shot(() => Key(window, Avalonia.Input.Key.OemComma, RawInputModifiers.Control), "settings-codes", d =>
        {
            d.FindControl<TabControl>("Tabs")!.SelectedIndex = SettingsDialog.CommandsTab;
            Dispatcher.UIThread.RunJobs();
            var line = d.FindControl<TextBox>("CommandLine")!;
            var menu = (MenuFlyout)line.ContextFlyout!;
            menu.ShowAt(line);
            Dispatcher.UIThread.RunJobs();
            menu.Items.OfType<MenuItem>().Single(i => i.Header as string == "Under the cursor").IsSubMenuOpen = true;
        });
        Panel(window, "LeftPanel").SelectAll();
        await Shot(() => Key(window, Avalonia.Input.Key.F5, RawInputModifiers.Alt), "archive");
        File.WriteAllText(Path.Combine(Right, "notes.md"), "old");
        Panel(window, "LeftPanel").Select("notes.md");
        await Shot(() => Key(window, Avalonia.Input.Key.F5), "conflict");
    }

    // A menu button's words: the button is the label, or an icon then the label.
    private static string? Label(Button button) => button.Content as string ?? (button.Content as StackPanel)?.Children.OfType<TextBlock>().LastOrDefault()?.Text;

    private static async Task<Window> DialogOf(Window owner)
    {
        await Settle(() => owner.OwnedWindows.Count > 0);
        var dialog = owner.OwnedWindows[^1];
        Dispatcher.UIThread.RunJobs();
        return dialog;
    }

    public void Dispose()
    {
        foreach (var window in _windows) window.Close();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
