using System.Runtime.InteropServices.ComTypes;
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
    [InlineData("shell:!")]
    [InlineData("shell:AQ==")]
    [InlineData("shell:BAAA")]
    [InlineData("shell:AAAA")]
    public void InvalidDevicePathsFailBeforeShellLookup(string path)
    {
        if (OperatingSystem.IsWindows()) Assert.Throws<IOException>(() => Devices.Folder(path));
    }

    private sealed class ProgressLog : IProgress<OperationProgress>
    {
        public OperationProgress? Last { get; private set; }
        public void Report(OperationProgress value) => Last = value;
    }

    [Fact]
    public void PartialMoveDoesNotConsumeTheCut()
    {
        var first = Write("from/first");
        var second = Write("from/second");
        var destination = Folder("to");
        FileOperations.Move([first], destination, new Operation());
        Assert.False(FileOperations.AllSourcesGone([first, second]));
        FileOperations.Move([second], destination, new Operation());
        Assert.True(FileOperations.AllSourcesGone([first, second]));
    }

    [Fact]
    public void SkippedMoveCountsBytesWithoutCopying()
    {
        var source = Write("from/item", "abc");
        Write("to/item", "old");
        var progress = new ProgressLog();
        FileOperations.Move([source], Folder("to"), new Operation(ConflictMode.Skip, progress: progress));
        Assert.NotNull(progress.Last);
        Assert.Equal(3, progress.Last.BytesDone);
        Assert.Equal(0, progress.Last.Copied);
        Assert.True(File.Exists(source));
    }

    // A file another program has open is asked about: Skip all leaves every busy one and does the rest, Try again
    // gets it once it's free, and Stop ends the job. Recycle Bin and permanent delete alike, and copy and move.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BusyFilesCanBeSkippedOrTriedAgain(bool recycle)
    {
        var paths = new[] { Write("a.txt"), Write("busy1.txt"), Write("b.txt"), Write("busy2.txt") };
        var asked = new List<string>();
        using (new FileStream(paths[1], FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(paths[3], FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var op = new Operation { AskTrouble = (name, _) => { asked.Add(name); return new TroubleAnswer(TroubleChoice.Skip, ForAll: true); } };
            FileOperations.Delete(paths, recycle, op);
            Assert.Equal(["busy1.txt"], asked);
            Assert.Equal(2, op.Skipped);
        }
        Assert.Equal([false, true, false, true], paths.Select(File.Exists));

        // Try again: the file is let go while the question is up.
        var held = new FileStream(paths[1], FileMode.Open, FileAccess.Read, FileShare.None);
        var retry = new Operation { AskTrouble = (_, _) => { held.Dispose(); return new TroubleAnswer(TroubleChoice.Retry); } };
        FileOperations.Delete([paths[1]], recycle, retry);
        Assert.False(File.Exists(paths[1]));

        using (new FileStream(paths[3], FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var stop = new Operation { AskTrouble = (_, _) => new TroubleAnswer(TroubleChoice.Cancel) };
            Assert.ThrowsAny<OperationCanceledException>(() => FileOperations.Delete([paths[3]], recycle, stop));
            // Nobody to ask: it stops with the error, as before.
            Assert.ThrowsAny<IOException>(() => FileOperations.Delete([paths[3]], recycle, new Operation()));
        }
        Assert.True(File.Exists(paths[3]));
    }

    [Fact]
    public void CopyAndMoveSkipBusyFilesAndCarryOn()
    {
        var tree = Folder("tree");
        var one = Write(@"tree\one.txt", "1");
        var busy = Write(@"tree\busy.txt", "busy");
        var two = Write(@"tree\two.txt", "2");
        var copies = Folder("copies");
        var moved = Folder("moved");
        using (new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var copy = new Operation { AskTrouble = (_, _) => new TroubleAnswer(TroubleChoice.Skip) };
            FileOperations.Copy([tree], copies, copy);
            Assert.Equal(1, copy.Skipped);
            Assert.True(File.Exists(Path.Combine(copies, "tree", "one.txt")));
            Assert.True(File.Exists(Path.Combine(copies, "tree", "two.txt")));
            Assert.False(File.Exists(Path.Combine(copies, "tree", "busy.txt")));
            Assert.Empty(Directory.GetFiles(Path.Combine(copies, "tree"), "*.tmp*"));

            // The folder can't be renamed whole with something in it busy, so it goes file by file.
            var move = new Operation { AskTrouble = (_, _) => new TroubleAnswer(TroubleChoice.Skip) };
            FileOperations.Move([tree], moved, move);
            Assert.Equal(1, move.Skipped);
            Assert.True(File.Exists(Path.Combine(moved, "tree", "one.txt")));
            Assert.True(File.Exists(Path.Combine(moved, "tree", "two.txt")));
            Assert.True(File.Exists(busy));
            Assert.False(File.Exists(one));
            Assert.False(File.Exists(two));
        }
    }

    // A copy or move job doesn't ask: what fails is listed with where it was going, and Retry does just those.
    [Fact]
    public void CopyAndMoveListWhatFailsAndRetryOnlyThat()
    {
        var tree = Folder("listed");
        Write(@"listed\one.txt", "1");
        var busy = Write(@"listed\busy.txt", "busy");
        var copies = Folder("listed-copies");
        var moved = Folder("listed-moved");
        var copy = new Operation { CollectFailures = true, AskTrouble = (_, _) => throw new InvalidOperationException("Shouldn't ask.") };
        var move = new Operation { CollectFailures = true };
        using (new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            FileOperations.Copy([tree], copies, copy);
            FileOperations.Move([tree], moved, move);
        }
        var copied = Assert.Single(copy.Failures);
        Assert.Equal((FailedStep.Copy, busy, Path.Combine(copies, "listed", "busy.txt")), (copied.Step, copied.Source, copied.Target));
        Assert.NotEmpty(copied.Why);
        Assert.Equal(FailedStep.Move, Assert.Single(move.Failures).Step);
        Assert.True(File.Exists(Path.Combine(moved, "listed", "one.txt")));
        Assert.True(File.Exists(busy));

        // Let go now: retrying does those two and nothing else.
        var again = new Operation { CollectFailures = true };
        FileOperations.Retry([.. copy.Failures, .. move.Failures], again);
        Assert.Empty(again.Failures);
        Assert.Equal("busy", File.ReadAllText(Path.Combine(copies, "listed", "busy.txt")));
        Assert.Equal("busy", File.ReadAllText(Path.Combine(moved, "listed", "busy.txt")));
        Assert.False(File.Exists(busy));
    }

    // A delete doesn't ask either when failures are collected: the busy one is listed and Retry deletes it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeleteListsWhatsInUseAndRetriesIt(bool recycle)
    {
        var tree = Folder("del-list-" + recycle);
        var gone = Write($@"del-list-{recycle}\gone.txt", "1");
        var busy = Write($@"del-list-{recycle}\busy.txt", "busy");
        var op = new Operation { CollectFailures = true };
        using (new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            FileOperations.Delete([gone, busy], recycle, op);
        var left = Assert.Single(op.Failures);
        Assert.Equal((recycle ? FailedStep.Recycle : FailedStep.Delete, busy, "In use"), (left.Step, left.Source, left.Why));
        Assert.False(File.Exists(gone));

        var again = new Operation { CollectFailures = true };
        FileOperations.Retry(op.Failures, again);
        Assert.Empty(again.Failures);
        Assert.False(File.Exists(busy));
    }

    // Files to the Recycle Bin go in batches; one in use inside a batch is the only one listed, and each recycled
    // one is found in the bin in one pass.
    [Fact]
    public void RecyclingInBatchesListsOnlyTheBusyOne()
    {
        Folder("batch");
        var files = Enumerable.Range(0, 150).Select(i => Write($@"batch\f{i}.txt", "x")).ToList();
        var since = DateTime.UtcNow.AddSeconds(-2);
        var op = new Operation { CollectFailures = true };
        using (new FileStream(files[42], FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            FileOperations.Delete(files, recycle: true, op);
        Assert.Equal(files[42], Assert.Single(op.Failures).Source);
        Assert.Equal([files[42]], files.Where(File.Exists));
        Assert.Equal(150, op.FilesDone);
        var found = RecycleBin.FindAll(files, since);
        Assert.Equal(149, found.Count);
        Assert.DoesNotContain(files[42], found.Keys);
    }

    // A window open in the folder being moved: its files go, the folder stays and is listed, and Retry removes it.
    [Fact]
    public void AMovedFolderInUseIsListedAndRetried()
    {
        var tree = Folder("in-use");
        Write(@"in-use\one.txt", "1");
        var moved = Folder("in-use-moved");
        var move = new Operation { CollectFailures = true };
        var cmd = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/k")
            { WorkingDirectory = tree, CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true })!;
        try
        {
            Thread.Sleep(300);
            FileOperations.Move([tree], moved, move);
        }
        finally
        {
            cmd.Kill();
            cmd.WaitForExit();
        }
        var left = Assert.Single(move.Failures);
        Assert.Equal((FailedStep.RemoveOriginal, tree), (left.Step, left.Source));
        Assert.True(File.Exists(Path.Combine(moved, "in-use", "one.txt")));
        Assert.True(Directory.Exists(tree));

        var again = new Operation { CollectFailures = true };
        FileOperations.Retry(move.Failures, again);
        Assert.Empty(again.Failures);
        Assert.False(Directory.Exists(tree));
        Assert.True(File.Exists(Path.Combine(moved, "in-use", "one.txt")));
    }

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
        if (Directory.Exists(@"\\localhost\C$")) Assert.DoesNotContain(FolderListing.List(@"\\localhost", TestContext.Current.CancellationToken), e => e.Name.EndsWith('$'));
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

    // What Remote Desktop puts on the clipboard: a list of names, and each file's contents asked for by its place in it.
    private sealed class ClipboardFiles(params (string Name, bool Folder, byte[]? Contents, bool AsStream)[] files)
        : System.Runtime.InteropServices.ComTypes.IDataObject
    {
        public DateTime Written = new(2021, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        // A size the list claims for the first file, as when the connection drops before it all comes.
        public int? ClaimFirst;

        public void GetData(ref FORMATETC format, out STGMEDIUM medium)
        {
            medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL };
            if (format.cfFormat == unchecked((short)RegisterClipboardFormat("FileGroupDescriptorW")))
            {
                var list = new byte[4 + files.Length * 592];
                BitConverter.TryWriteBytes(list.AsSpan(0), files.Length);
                for (var i = 0; i < files.Length; i++)
                {
                    var at = 4 + i * 592;
                    BitConverter.TryWriteBytes(list.AsSpan(at), 0x4 | 0x20 | 0x40); // attributes, written time, size
                    BitConverter.TryWriteBytes(list.AsSpan(at + 36), files[i].Folder ? 0x10 : 0x80);
                    BitConverter.TryWriteBytes(list.AsSpan(at + 56), Written.ToFileTimeUtc());
                    BitConverter.TryWriteBytes(list.AsSpan(at + 68), i == 0 && ClaimFirst is { } claim ? claim : files[i].Contents?.Length ?? 0);
                    System.Text.Encoding.Unicode.GetBytes(files[i].Name).CopyTo(list, at + 72);
                }
                medium.unionmember = Block(list);
                return;
            }
            var file = files[format.lindex];
            if (!file.AsStream)
            {
                medium.unionmember = Block(file.Contents!);
                return;
            }
            Assert.Equal(0, CreateStreamOnHGlobal(Block(file.Contents!), true, out var stream));
            medium.tymed = TYMED.TYMED_ISTREAM;
            medium.unionmember = stream;
        }

        private static IntPtr Block(byte[] bytes)
        {
            var block = GlobalAlloc(0x2, (UIntPtr)Math.Max(1, bytes.Length));
            var at = GlobalLock(block);
            System.Runtime.InteropServices.Marshal.Copy(bytes, 0, at, bytes.Length);
            GlobalUnlock(block);
            return block;
        }

        public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) => throw new NotImplementedException();
        public int QueryGetData(ref FORMATETC format) => 0;
        public int GetCanonicalFormatEtc(ref FORMATETC format, out FORMATETC result) { result = format; return 1; }
        public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release) => throw new NotImplementedException();
        public IEnumFORMATETC EnumFormatEtc(DATADIR direction) => throw new NotImplementedException();
        public int DAdvise(ref FORMATETC format, ADVF advf, IAdviseSink sink, out int connection) { connection = 0; return unchecked((int)0x80004001); }
        public void DUnadvise(int connection) { }
        public int EnumDAdvise(out IEnumSTATDATA? advises) { advises = null; return unchecked((int)0x80004001); }
    }

    [Fact]
    public void FilesFromTheClipboardArePastedWithProgressAndConflicts()
    {
        var to = Folder("to");
        File.WriteAllText(Path.Combine(to, "a.txt"), "old");
        var data = new ClipboardFiles(
            ("a.txt", false, "from memory"u8.ToArray(), false),
            ("sub", true, null, false),
            ("sub\\b.txt", false, "from a stream"u8.ToArray(), true));
        var reports = new List<OperationProgress>();
        var op = new Operation(ConflictMode.Overwrite, progress: new SyncProgress<OperationProgress>(reports.Add));

        ShellPaste.Copy(data, to, op);

        Assert.Equal("from memory", File.ReadAllText(Path.Combine(to, "a.txt")));
        Assert.Equal("from a stream", File.ReadAllText(Path.Combine(to, "sub", "b.txt")));
        Assert.Equal(data.Written, File.GetLastWriteTimeUtc(Path.Combine(to, "sub", "b.txt")));
        Assert.Equal(2, op.FilesDone);
        Assert.Equal(24, reports[^1].BytesDone);
        Assert.Empty(Directory.GetFiles(to, "*.partial", SearchOption.AllDirectories));
    }

    [Fact]
    public void AFileThatComesAcrossShortDoesNotReplaceOne()
    {
        var to = Folder("to");
        File.WriteAllText(Path.Combine(to, "a.txt"), "keep me");
        var data = new ClipboardFiles(("a.txt", false, "cut"u8.ToArray(), true)) { ClaimFirst = 100 };
        var failed = Assert.Throws<IOException>(() => ShellPaste.Copy(data, to, new Operation(ConflictMode.Overwrite)));
        Assert.Contains("incomplete", failed.Message);
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(to, "a.txt")));
        Assert.Empty(Directory.GetFiles(to, "*.partial"));
    }

    [Fact]
    public void AClipboardNameThatClimbsOutStopsThePaste()
    {
        var to = Folder("to");
        var data = new ClipboardFiles(("fine.txt", false, "x"u8.ToArray(), false), ("..\\evil.txt", false, "x"u8.ToArray(), false));
        Assert.Throws<IOException>(() => ShellPaste.Copy(data, to, new Operation()));
        Assert.Empty(Directory.GetFiles(to));
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
    }

    private static List<RenameSource> Sources(params string[] paths) => paths.Select(p => new RenameSource(p, Directory.Exists(p), new DateTime(2026, 3, 4, 5, 6, 7))).ToList();
    private static List<string> NewNames(IEnumerable<RenamePlan> plans) => plans.Select(p => p.NewName).ToList();

    [Fact]
    public void BatchRenameWorksOutNamesWithWildcardsTokensAndCase()
    {
        var a = Write("ren/holiday a.JPG", "a");
        var b = Write("ren/holiday b.jpg", "b");
        var c = Write("ren/notes.txt", "c");
        var items = Sources(a, b, c);

        // * to * changes nothing.
        Assert.All(BatchRename.Preview(items, new RenameRule()), p => Assert.False(p.Changes));
        // Pieces picked up by * and ? go back in order; an item the pattern misses is left alone and takes no number.
        var plans = BatchRename.Preview(items, new RenameRule(Old: "holiday ?", New: "[folder] [##] ?"));
        Assert.Equal(["ren 01 a.JPG", "ren 02 b.jpg", "notes.txt"], NewNames(plans));
        Assert.False(plans[2].Matched);
        // Extensions take part when asked to, and case changes apply to what's renamed.
        Assert.Equal(["HOLIDAY A.JPG", "HOLIDAY B.JPG", "NOTES.TXT"], NewNames(BatchRename.Preview(items, new RenameRule(IgnoreExtension: false, Case: RenameCase.Upper))));
        Assert.Equal(["Holiday A.JPG", "Holiday B.jpg", "Notes.txt"], NewNames(BatchRename.Preview(items, new RenameRule(Case: RenameCase.Title))));
        // Numbers start and step where told; dates come from the modified time.
        Assert.Equal(["10 x.JPG", "15 x.jpg"], NewNames(BatchRename.Preview(items[..2], new RenameRule(New: "[#] x", NumberFrom: 10, NumberStep: 5))));
        Assert.Equal(["2026-03-04 holiday a.JPG"], NewNames(BatchRename.Preview(items[..1], new RenameRule(New: "[date] *"))));
        // Find and replace is plain text and follows Match case.
        Assert.Equal(["trip a.JPG", "trip b.jpg", "notes.txt"], NewNames(BatchRename.Preview(items, new RenameRule(RenameMode.Replace, "HOLIDAY", "trip"))));
        Assert.All(BatchRename.Preview(items, new RenameRule(RenameMode.Replace, "HOLIDAY", "trip", MatchCase: true)), p => Assert.False(p.Changes));
        // Regular expressions use groups; a token's $ isn't read as one.
        Assert.Equal(["a-holiday.JPG", "b-holiday.jpg", "notes.txt"], NewNames(BatchRename.Preview(items, new RenameRule(RenameMode.Regex, @"^(\w+) (\w)$", "$2-$1"))));
        Assert.Throws<ArgumentException>(() => BatchRename.Preview(items, new RenameRule(RenameMode.Regex, "(", "x")));
    }

    [Fact]
    public void BatchRenameCatchesClashesAndBadNames()
    {
        var a = Write("clash/a.txt", "a");
        var b = Write("clash/b.txt", "b");
        Write("clash/taken.txt", "t");
        var items = Sources(a, b);

        // Both would end up with one name.
        Assert.All(BatchRename.Preview(items, new RenameRule(New: "same")), p => Assert.Contains("also be called", p.Problem));
        // A name already used by something that stays.
        var taken = BatchRename.Preview(items[..1], new RenameRule(New: "taken"));
        Assert.Contains("already something called", taken[0].Problem);
        // A name Windows won't take.
        Assert.NotNull(BatchRename.Preview(items[..1], new RenameRule(RenameMode.Replace, "a", "a:"))[0].Problem);
        // Swapping two names is fine: each leaves the other's name free.
        Assert.All(BatchRename.Preview(Sources(a, b), new RenameRule(RenameMode.Regex, "^(a|b)$", "${1}x")), p => Assert.Null(p.Problem));
        var swap = BatchRename.Preview(Sources(a, b), new RenameRule(RenameMode.Regex, "^.$", "x"));
        Assert.All(swap, p => Assert.NotNull(p.Problem));
    }

    [Fact]
    public void BatchRenameAppliesSwapsShiftsAndCaseChanges()
    {
        var one = Write("apply/1.txt", "one");
        var two = Write("apply/2.txt", "two");
        var three = Write("apply/3.txt", "three");
        var folder = Folder("apply/Photos");
        var root = Path.Combine(_root, "apply");

        // Shift every number up one: 1→2, 2→3, 3→4. Each new name is held by another until it moves.
        var shift = BatchRename.Preview(Sources(one, two, three), new RenameRule(New: "[#]", NumberFrom: 2));
        Assert.All(shift, p => Assert.Null(p.Problem));
        var done = BatchRename.Apply(shift, new Operation());
        Assert.Equal(3, done.Count);
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, "2.txt")));
        Assert.Equal("two", File.ReadAllText(Path.Combine(root, "3.txt")));
        Assert.Equal("three", File.ReadAllText(Path.Combine(root, "4.txt")));
        Assert.False(File.Exists(Path.Combine(root, "1.txt")));

        // A swap: 2 and 3 trade names.
        var trade = BatchRename.Preview(Sources(Path.Combine(root, "2.txt"), Path.Combine(root, "3.txt")), new RenameRule(New: "[#]", NumberFrom: 3, NumberStep: -1));
        BatchRename.Apply(trade, new Operation());
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, "3.txt")));
        Assert.Equal("two", File.ReadAllText(Path.Combine(root, "2.txt")));

        // Case alone, on a folder, which Windows won't do in one step.
        var upper = BatchRename.Preview(Sources(folder), new RenameRule(Case: RenameCase.Upper));
        BatchRename.Apply(upper, new Operation());
        Assert.Contains("PHOTOS", Directory.GetDirectories(root).Select(Path.GetFileName));
        Assert.Empty(Directory.GetFileSystemEntries(root, "*.sp-*"));
    }

    [Fact]
    public void ACancelledBatchRenamePutsAsideNamesBack()
    {
        var one = Write("undo/1.txt", "one");
        var two = Write("undo/2.txt", "two");
        var root = Path.Combine(_root, "undo");
        // 1→2 must step aside first. Cancelled once 2 has gone to 3, 1 comes back from its temporary name.
        var shift = BatchRename.Preview(Sources(one, two), new RenameRule(New: "[#]", NumberFrom: 2));
        using var cancel = new CancellationTokenSource();
        var op = new Operation(token: cancel.Token, progress: new SyncProgress<OperationProgress>(p => { if (p.Current == "2.txt") cancel.Cancel(); }));
        Assert.ThrowsAny<OperationCanceledException>(() => BatchRename.Apply(shift, op));
        Assert.Equal("one", File.ReadAllText(Path.Combine(root, "1.txt")));
        Assert.Equal("two", File.ReadAllText(Path.Combine(root, "3.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(root, "*.sp-*"));
    }

    [Fact]
    public void ARotationStoppedHalfWayLeavesNothingOnATemporaryName()
    {
        var a = Write("spin/a.txt", "A");
        var b = Write("spin/b.txt", "B");
        var c = Write("spin/c.txt", "C");
        var root = Path.Combine(_root, "spin");
        // A→B steps aside, C→A goes, then it stops before B→C: A's old and new names are both taken.
        RenamePlan Plan(string from, string to) => new(new RenameSource(from, false), to, null, true);
        using var cancel = new CancellationTokenSource();
        var op = new Operation(token: cancel.Token, progress: new SyncProgress<OperationProgress>(p => { if (p.Current == "c.txt") cancel.Cancel(); }));
        Assert.ThrowsAny<OperationCanceledException>(() => BatchRename.Apply([Plan(a, "b.txt"), Plan(c, "a.txt"), Plan(b, "c.txt")], op));
        Assert.Equal("C", File.ReadAllText(Path.Combine(root, "a.txt")));
        Assert.Equal("B", File.ReadAllText(Path.Combine(root, "b.txt")));
        Assert.Equal("A", File.ReadAllText(Path.Combine(root, "a (2).txt")));
        Assert.Empty(Directory.GetFileSystemEntries(root, "*.sp-*"));
    }

    [Fact]
    public void ARunawayPatternIsAnErrorNotACrash()
    {
        var slow = Write("slow/" + new string('a', 30) + "!.txt", "x");
        Assert.Throws<ArgumentException>(() => BatchRename.Preview(Sources(slow), new RenameRule(RenameMode.Regex, "^(a+)+$", "x")));
    }

    [Fact]
    public async Task APausedCopyWaitsAndCancelStillGetsThrough()
    {
        var file = Write("from/big.bin", new string('x', 3 << 20));
        var to = Folder("to");
        var op = new Operation();
        op.Pause();
        var token = TestContext.Current.CancellationToken;
        var copying = Task.Run(() => FileOperations.Copy([file], to, op), token);
        await Task.Delay(300, token);
        Assert.False(copying.IsCompleted);
        Assert.False(File.Exists(Path.Combine(to, "big.bin")));
        op.Resume();
        await copying.WaitAsync(TimeSpan.FromSeconds(10), token);
        Assert.True(File.Exists(Path.Combine(to, "big.bin")));

        using var cancel = new CancellationTokenSource();
        var stopped = new Operation(ConflictMode.Overwrite, token: cancel.Token);
        stopped.Pause();
        var waiting = Task.Run(() => FileOperations.Copy([file], to, stopped), token);
        await Task.Delay(200, token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(10), token));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string format);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr memory);

    [System.Runtime.InteropServices.DllImport("ole32.dll")]
    private static extern int CreateStreamOnHGlobal(IntPtr memory, bool release, out IntPtr stream);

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
