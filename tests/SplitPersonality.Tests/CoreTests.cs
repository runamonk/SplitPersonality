using SplitPersonality.Core;

namespace SplitPersonality.Tests;

public sealed class CoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SplitPersonality-core-" + Guid.NewGuid().ToString("N"));

    public CoreTests() => Directory.CreateDirectory(_root);

    private string Write(string relative, string text = "x", DateTime? modified = null)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        if (modified is { } when) File.SetLastWriteTime(path, when);
        return path;
    }

    private string Folder(string relative) => Directory.CreateDirectory(Path.Combine(_root, relative)).FullName;

    [Theory]
    [InlineData("", "notes.txt", true)]
    [InlineData("note", "Notes.txt", true)]
    [InlineData("*.txt", "notes.txt", true)]
    [InlineData("*.txt", "notes.txt.bak", false)]
    [InlineData("*.jpg *.png", "a.PNG", true)]
    [InlineData("*.jpg;*.png", "a.gif", false)]
    [InlineData("*.jpg !thumb*", "thumb_1.jpg", false)]
    [InlineData("!*.tmp", "work.docx", true)]
    [InlineData("!*.tmp", "work.tmp", false)]
    [InlineData("img_??.jpg", "img_01.jpg", true)]
    [InlineData("img_??.jpg", "img_001.jpg", false)]
    [InlineData("a+b", "a+b (1).txt", true)]
    public void FiltersMatchNamesWildcardsAndExclusions(string filter, string name, bool kept) =>
        Assert.Equal(kept, new NameFilter(filter).Matches(name));

    // "\\server" lists its shares; Up climbs a share to its server, then to the drives.
    [Fact]
    public void ServersAreAPlaceAndSharesClimbToThem()
    {
        Assert.True(PathRules.IsServer(@"\\work-nas"));
        Assert.True(PathRules.IsServer(@"\\work-nas\"));
        Assert.False(PathRules.IsServer(@"\\work-nas\docs"));
        Assert.False(PathRules.IsServer(@"\\?\C:\Windows"));
        Assert.False(PathRules.IsServer(@"C:\"));
        Assert.Equal(@"\\work-nas", PathRules.Normalize(@"\\work-nas\"));
        // A bare drive letter is the drive, not Windows' "current folder on that drive".
        var drive = Path.GetPathRoot(_root)![..2];
        Assert.Equal(drive + @"\", PathRules.Normalize(drive));
        Assert.Equal(drive + @"\Windows", PathRules.Normalize(drive + "Windows"));
        Assert.Equal(new Location(LocationKind.Folder, @"\\work-nas"), Location.Parse(@"\\work-nas"));

        var up = Location.Folder(@"\\work-nas\docs\2024").Up()!.Value;
        Assert.Equal((Location.Folder(@"\\work-nas\docs"), "2024"), up);
        up = up.Location.Up()!.Value;
        Assert.Equal((Location.Folder(@"\\work-nas"), "docs"), up);
        Assert.Equal(Location.Network, up.Location.Up()!.Value.Location);

        // This machine only shares hidden ones (C$, ADMIN$), which stay out like in Explorer.
        // Servers sit under Network, Linux distros under Linux, and both under Computer.
        Assert.Equal((Location.Network, "work-nas"), Location.Folder(@"\\work-nas").Up()!.Value);
        Assert.Equal((Location.Linux, "Ubuntu"), Location.Folder(@"\\wsl.localhost\Ubuntu").Up()!.Value);
        Assert.Equal((Location.Computer, "Network"), Location.Network.Up()!.Value);
        Assert.Equal(Location.Network, Location.Parse("network"));
        Assert.Equal(Location.Linux, Location.Parse("Linux"));
        Assert.Equal("work-nas", Network.ServerOf(@"\\work-nas\docs\2024"));
        Assert.Null(Network.ServerOf(@"\\wsl.localhost\Ubuntu"));
        Assert.Null(Network.ServerOf(@"\\?\C:\Windows"));
        Assert.Null(Network.ServerOf(@"C:\Windows"));
        Assert.Contains(FolderListing.Drives(), d => d.Name == "Network" && Location.Place(d.Path) == Location.Network);

        // Turned away for want of a login: those ask for one. Anything else, or off the network, doesn't.
        Assert.True(Network.WantsLogin(@"\\work-nas\docs", new IOException("The user name or password is incorrect.", unchecked((int)0x8007052E))));
        Assert.True(Network.WantsLogin(@"\\work-nas", new UnauthorizedAccessException()));
        Assert.False(Network.WantsLogin(@"\\work-nas\docs", new IOException("The network path was not found.", unchecked((int)0x80070035))));
        Assert.False(Network.WantsLogin(@"C:\Secret", new UnauthorizedAccessException()));

        // Only where file sharing runs, which build machines may not have.
        if (Directory.Exists(@"\\localhost\C$")) Assert.DoesNotContain(FolderListing.List(@"\\localhost"), e => e.Name.EndsWith('$'));
    }

    [Fact]
    public void LocationsReadFoldersArchivesAndFoldersInsideArchives()
    {
        var folder = Folder("docs");
        var zip = Path.Combine(folder, "pack.zip");
        Archives.Create(zip, [Write("src/a.txt")], new ArchiveOptions(), new Operation());

        Assert.Equal(new Location(LocationKind.Folder, folder), Location.Parse(folder + "\\"));
        Assert.Equal(Location.Computer, Location.Parse(""));
        var inside = Location.Parse(zip + @"\sub\deeper")!;
        Assert.Equal(LocationKind.Archive, inside.Kind);
        Assert.Equal(zip, inside.ArchivePath);
        Assert.Equal("sub/deeper", inside.Inner);
        Assert.Null(Location.Parse(Path.Combine(folder, "missing", "x")));
        Assert.Null(Location.Parse(Write("plain.txt") + @"\inside"));

        Assert.Equal((Location.InArchive(zip, "sub"), "deeper"), inside.Up());
        Assert.Equal((Location.Folder(folder), "pack.zip"), Location.InArchive(zip).Up());
        Assert.Equal((Location.Computer, @"C:\"), Location.Folder(@"C:\").Up());
        Assert.Null(Location.Computer.Up());
    }

    [Fact]
    public void FreeNamesCountUpLikeExplorer()
    {
        Write("report.txt");
        Write("report (2).txt");
        Folder("photos");
        Assert.Equal(Path.Combine(_root, "report (3).txt"), PathRules.FreeName(_root, "report.txt"));
        Assert.Equal(Path.Combine(_root, "photos (2)"), PathRules.FreeName(_root, "photos"));
        Assert.Equal(Path.Combine(_root, "new.txt"), PathRules.FreeName(_root, "new.txt"));
    }

    [Theory]
    [InlineData("ok.txt", null)]
    [InlineData("  spaced.txt  ", null)]
    [InlineData("", "Type a name.")]
    [InlineData("a/b", "A name can't contain any of these: \\ / : * ? \" < > |")]
    [InlineData("what?", "A name can't contain any of these: \\ / : * ? \" < > |")]
    [InlineData("trailing.", "A name can't end with a dot.")]
    public void NamesAreChecked(string name, string? error)
    {
        if (error == null) Assert.Equal(name.Trim(), FolderListing.ValidateName(name));
        else Assert.Equal(error, Assert.Throws<IOException>(() => FolderListing.ValidateName(name)).Message);
    }

    // Junctions need no special rights, so they stand in for links here.
    private static void Junction(string link, string target)
    {
        using var make = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        make.WaitForExit();
        Assert.True(Directory.Exists(link) && new DirectoryInfo(link).LinkTarget != null, "mklink /J failed");
    }

    [Fact]
    public void LinksAreCopiedMovedAndDeletedAsThemselves()
    {
        var target = Folder("elsewhere");
        Write("elsewhere/big.txt", "not mine");
        Write("from/tree/own.txt", "mine");
        Junction(Path.Combine(_root, "from", "tree", "jump"), target);
        var to = Folder("to");

        // Copied as a link to the same place, not as a copy of what it leads to.
        FileOperations.Copy([Path.Combine(_root, "from", "tree")], to, new Operation());
        var copied = new DirectoryInfo(Path.Combine(to, "tree", "jump"));
        Assert.True(copied.Attributes.HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal(target, copied.LinkTarget!.TrimEnd('\\'), ignoreCase: true);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(to, "tree", "own.txt")));

        // Moved on the same drive, it is still a link.
        var moved = Folder("moved");
        FileOperations.Move([copied.FullName], moved, new Operation());
        Assert.False(Directory.Exists(copied.FullName));
        Assert.NotNull(new DirectoryInfo(Path.Combine(moved, "jump")).LinkTarget);

        // Deleting the links leaves what they lead to alone.
        FileOperations.Delete([Path.Combine(moved, "jump"), Path.Combine(_root, "from", "tree")], recycle: false, new Operation());
        Assert.False(Directory.Exists(Path.Combine(moved, "jump")));
        Assert.Equal("not mine", File.ReadAllText(Path.Combine(target, "big.txt")));
    }

    [Fact]
    public void CopyBringsFoldersAndTimesAndReportsProgress()
    {
        var old = new DateTime(2020, 5, 6, 7, 8, 9);
        var a = Write("from/a.txt", "aaa", old);
        Write("from/tree/b.txt", "bb");
        var to = Folder("to");
        var reports = new List<OperationProgress>();
        var op = new Operation(progress: new SyncProgress<OperationProgress>(reports.Add));

        FileOperations.Copy([a, Path.Combine(_root, "from", "tree")], to, op);

        Assert.Equal("aaa", File.ReadAllText(Path.Combine(to, "a.txt")));
        Assert.Equal(old, File.GetLastWriteTime(Path.Combine(to, "a.txt")));
        Assert.Equal("bb", File.ReadAllText(Path.Combine(to, "tree", "b.txt")));
        Assert.True(File.Exists(a));
        Assert.Equal(2, op.FilesTotal);
        Assert.Equal(5, op.BytesTotal);
        Assert.Equal(new OperationProgress("b.txt", 2, 2, 5, 5, 5), reports[^1]);
    }

    [Fact]
    public void CopyIntoTheSameFolderMakesASecondCopy()
    {
        var a = Write("a.txt", "one");
        FileOperations.Copy([a], _root, new Operation());
        Assert.Equal("one", File.ReadAllText(Path.Combine(_root, "a (2).txt")));
    }

    [Fact]
    public void CopyAndMoveCanGiveANewName()
    {
        var a = Write("a.txt", "one");
        var to = Path.Combine(_root, "to");
        Directory.CreateDirectory(to);
        FileOperations.Copy([a], to, new Operation(), "b.txt");
        Assert.Equal("one", File.ReadAllText(Path.Combine(to, "b.txt")));
        // The same name in the same folder still makes a second copy.
        FileOperations.Copy([a], _root, new Operation(), "a.txt");
        Assert.True(File.Exists(Path.Combine(_root, "a (2).txt")));
        FileOperations.Move([a], to, new Operation(), "c.txt");
        Assert.False(File.Exists(a));
        Assert.Equal("one", File.ReadAllText(Path.Combine(to, "c.txt")));
    }

    [Fact]
    public void AFolderCantGoIntoItself()
    {
        var folder = Folder("box");
        var inner = Folder(@"box\inner");
        Assert.Contains("into itself", Assert.Throws<IOException>(() => FileOperations.Copy([folder], inner, new Operation())).Message);
        Assert.Contains("into itself", Assert.Throws<IOException>(() => FileOperations.Move([folder], folder, new Operation())).Message);
    }

    [Theory]
    [InlineData(ConflictMode.Skip, "old", null)]
    [InlineData(ConflictMode.Overwrite, "new", null)]
    [InlineData(ConflictMode.KeepBoth, "old", "new")]
    public void ConflictsFollowTheChosenMode(ConflictMode mode, string kept, string? second)
    {
        var source = Write("from/a.txt", "new");
        var to = Folder("to");
        File.WriteAllText(Path.Combine(to, "a.txt"), "old");
        FileOperations.Copy([source], to, new Operation(mode));
        Assert.Equal(kept, File.ReadAllText(Path.Combine(to, "a.txt")));
        Assert.Equal(second, File.Exists(Path.Combine(to, "a (2).txt")) ? File.ReadAllText(Path.Combine(to, "a (2).txt")) : null);
    }

    [Fact]
    public void OverwriteOlderOnlyReplacesOlderFiles()
    {
        var to = Folder("to");
        var newer = Write("from/newer.txt", "new", new DateTime(2025, 1, 1));
        var older = Write("from/older.txt", "new", new DateTime(2019, 1, 1));
        File.WriteAllText(Path.Combine(to, "newer.txt"), "old");
        File.SetLastWriteTime(Path.Combine(to, "newer.txt"), new DateTime(2020, 1, 1));
        File.WriteAllText(Path.Combine(to, "older.txt"), "old");
        File.SetLastWriteTime(Path.Combine(to, "older.txt"), new DateTime(2020, 1, 1));
        FileOperations.Copy([newer, older], to, new Operation(ConflictMode.OverwriteOlder));
        Assert.Equal("new", File.ReadAllText(Path.Combine(to, "newer.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(to, "older.txt")));
    }

    [Fact]
    public void AnAnswerForAllIsntAskedAgain()
    {
        var to = Folder("to");
        string[] sources = [Write("from/a.txt", "new"), Write("from/b.txt", "new")];
        foreach (var name in new[] { "a.txt", "b.txt" }) File.WriteAllText(Path.Combine(to, name), "old");
        var asked = 0;
        var op = new Operation(ask: _ => { asked++; return new ConflictAnswer(ConflictChoice.Overwrite, ForAll: true); });
        FileOperations.Copy(sources, to, op);
        Assert.Equal(1, asked);
        Assert.Equal("new", File.ReadAllText(Path.Combine(to, "b.txt")));
    }

    [Fact]
    public void CancelInAConflictStopsAndLeavesWhatsThere()
    {
        var to = Folder("to");
        var source = Write("from/a.txt", "new");
        File.WriteAllText(Path.Combine(to, "a.txt"), "old");
        var op = new Operation(ask: _ => new ConflictAnswer(ConflictChoice.Cancel));
        Assert.ThrowsAny<OperationCanceledException>(() => FileOperations.Copy([source], to, op));
        Assert.Equal("old", File.ReadAllText(Path.Combine(to, "a.txt")));
    }

    [Fact]
    public void MoveMergesIntoAFolderAlreadyThereAndKeepsSkippedFiles()
    {
        Write("from/box/a.txt", "new a");
        Write("from/box/b.txt", "new b");
        Write("to/box/a.txt", "old a");
        FileOperations.Move([Path.Combine(_root, "from", "box")], Path.Combine(_root, "to"), new Operation(ConflictMode.Skip));
        Assert.Equal("old a", File.ReadAllText(Path.Combine(_root, "to", "box", "a.txt")));
        Assert.Equal("new b", File.ReadAllText(Path.Combine(_root, "to", "box", "b.txt")));
        // The skipped file is still in the source, so the source folder stays.
        Assert.Equal("new a", File.ReadAllText(Path.Combine(_root, "from", "box", "a.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "from", "box", "b.txt")));
    }

    [Fact]
    public void MoveRenamesAWholeFolderInOneGo()
    {
        Write("from/box/sub/a.txt", "a");
        FileOperations.Move([Path.Combine(_root, "from", "box")], Folder("to"), new Operation());
        Assert.Equal("a", File.ReadAllText(Path.Combine(_root, "to", "box", "sub", "a.txt")));
        Assert.False(Directory.Exists(Path.Combine(_root, "from", "box")));
    }

    [Fact]
    public void DeleteRemovesReadOnlyFilesToo()
    {
        var file = Write("box/locked.txt");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        FileOperations.Delete([Path.Combine(_root, "box")], recycle: false, new Operation());
        Assert.False(Directory.Exists(Path.Combine(_root, "box")));
    }

    [Fact]
    public void RenameCanChangeOnlyTheCase()
    {
        var folder = Folder("photos");
        var renamed = FileOperations.Rename(folder, "Photos");
        Assert.Equal("Photos", new DirectoryInfo(renamed).Name);
        Assert.Equal(["Photos"], Directory.GetDirectories(_root).Select(Path.GetFileName));
        Write("taken.txt");
        Assert.Throws<IOException>(() => FileOperations.Rename(renamed, "taken.txt"));
    }

    [Fact]
    public void OnlyLocalDrivesHaveARecycleBin()
    {
        Assert.True(FileOperations.CanRecycle(Write("here.txt")));
        Assert.False(FileOperations.CanRecycle(@"\\server\share\file.txt"));
        Assert.False(FileOperations.CanRecycle(@"\\wsl.localhost\Ubuntu\home"));
    }

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    [Fact]
    public void TransferRateWaitsASecondThenGivesSpeedAndTimeLeft()
    {
        var rate = new TransferRate();
        Assert.Null(rate.Add(0, 0));
        Assert.Null(rate.Add(500, 5_000_000));
        var speed = rate.Add(1000, 10_000_000);
        Assert.Equal(10_000_000, speed);
        // Only the last few seconds count, so an old fast patch doesn't hold it up; a stall shows no speed.
        rate.Add(4000, 10_000_000);
        Assert.Null(rate.Add(8000, 10_000_000));
        Assert.Equal(1_000_000, rate.Add(9000, 11_000_000)!.Value, 0);
        Assert.Equal("9.54 MB/s  ·  9 s left", TransferRate.Text(10_000_000, 10_000_000, 100_000_000));
        Assert.Equal("1 KB/s  ·  2 min left", TransferRate.Text(1024, 0, 100 * 1024));
        Assert.Equal("1 KB/s  ·  1 h 0 min left", TransferRate.Text(1024, 0, 3600 * 1024));
        Assert.Equal("1 KB/s", TransferRate.Text(1024, 5, 0));
    }
}

// Progress<T> reports on the thread pool; tests want each report as it happens.
internal sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);

}
