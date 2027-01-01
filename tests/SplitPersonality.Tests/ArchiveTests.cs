using ICSharpCode.SharpZipLib.Zip;
using SplitPersonality.Core;

namespace SplitPersonality.Tests;

public sealed class ArchiveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SplitPersonality-archive-" + Guid.NewGuid().ToString("N"));

    public ArchiveTests()
    {
        Directory.CreateDirectory(_root);
        Write("src/readme.txt", "hello");
        Write("src/photos/june/beach.jpg", "sand");
        Write("src/photos/notes.txt", "list");
        Directory.CreateDirectory(Path.Combine(_root, "src", "empty"));
    }

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string[] Sources => [Path.Combine(_root, "src", "readme.txt"), Path.Combine(_root, "src", "photos"), Path.Combine(_root, "src", "empty")];

    private string Make(ArchiveOptions options)
    {
        var path = Path.Combine(_root, "made" + ArchiveFormats.Extension(options.Format));
        Archives.Create(path, Sources, options, new Operation());
        return path;
    }

    [Theory]
    [InlineData(ArchiveFormat.Zip)]
    [InlineData(ArchiveFormat.Tar)]
    [InlineData(ArchiveFormat.TarGz)]
    public void AnEmptyArchiveOpensAndTakesFiles(ArchiveFormat format)
    {
        var path = Path.Combine(_root, "empty" + ArchiveFormats.Extension(format));
        Archives.Create(path, [], new ArchiveOptions(format, null), new Operation());
        Assert.Empty(Archives.Read(path, token: TestContext.Current.CancellationToken).Items);
        Archives.Add(path, null, "", [Path.Combine(_root, "src", "readme.txt")], new Operation());
        Assert.Equal(["readme.txt"], Archives.Read(path, token: TestContext.Current.CancellationToken).Items.Select(i => i.Key));
    }

    public static TheoryData<ArchiveFormat, string?, ZipEncryption> Kinds => new()
    {
        { ArchiveFormat.Zip, null, ZipEncryption.Aes256 },
        { ArchiveFormat.Zip, "s3cret", ZipEncryption.Aes256 },
        { ArchiveFormat.Zip, "s3cret", ZipEncryption.ZipCrypto },
        { ArchiveFormat.Tar, null, ZipEncryption.Aes256 },
        { ArchiveFormat.TarGz, null, ZipEncryption.Aes256 },
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void WhatGoesInComesBackOut(ArchiveFormat format, string? password, ZipEncryption encryption)
    {
        var archive = Make(new ArchiveOptions(format, password, encryption));
        var index = Archives.Read(archive, token: TestContext.Current.CancellationToken);

        Assert.Equal(["empty", "photos", "readme.txt"], index.List("").Select(e => e.Name).Order());
        Assert.Equal(["june", "notes.txt"], index.List("photos").Select(e => e.Name).Order());
        Assert.True(index.List("").Single(e => e.Name == "photos").IsFolder);
        Assert.Equal(5, index.List("").Single(e => e.Name == "readme.txt").Size);
        Assert.Equal(password != null, index.HasEncrypted);

        var to = Path.Combine(_root, "out");
        Archives.CheckPassword(archive, password, index.Items);
        Archives.Extract(archive, password, index.Items, "", to, new Operation());
        Assert.Equal("hello", File.ReadAllText(Path.Combine(to, "readme.txt")));
        Assert.Equal("sand", File.ReadAllText(Path.Combine(to, "photos", "june", "beach.jpg")));
        Assert.True(Directory.Exists(Path.Combine(to, "empty")));
    }

    // Taking a folder out from inside the archive drops the folders above it.
    [Fact]
    public void ExtractingFromInsideKeepsOnlyTheFoldersBelow()
    {
        var archive = Make(new ArchiveOptions());
        var index = Archives.Read(archive, token: TestContext.Current.CancellationToken);
        var to = Path.Combine(_root, "out");
        Archives.Extract(archive, null, index.Select(["photos/june"]), "photos", to, new Operation());
        Assert.Equal(["june"], Directory.GetDirectories(to).Select(Path.GetFileName));
        Assert.Equal("sand", File.ReadAllText(Path.Combine(to, "june", "beach.jpg")));
        Assert.Empty(Directory.GetFiles(to));
    }

    [Theory]
    [InlineData(ZipEncryption.Aes256)]
    [InlineData(ZipEncryption.ZipCrypto)]
    public void PasswordsAreAskedForAndWrongOnesRefused(ZipEncryption encryption)
    {
        var archive = Make(new ArchiveOptions(Password: "right", Encryption: encryption));
        var index = Archives.Read(archive, token: TestContext.Current.CancellationToken);
        var none = Assert.Throws<ArchivePasswordException>(() => Archives.CheckPassword(archive, null, index.Items));
        Assert.False(none.WrongPassword);
        // ZipCrypto lets about 1 in 256 wrong passwords past its own check, and some of those then trip
        // the inflater instead of the checksum, so try plenty: enough that both happen on most runs.
        for (var i = 0; i < 5000; i++)
        {
            var wrong = Assert.Throws<ArchivePasswordException>(() => Archives.CheckPassword(archive, "wrong" + i, index.Items));
            Assert.True(wrong.WrongPassword);
        }
        Assert.Throws<ArchivePasswordException>(() => Archives.Extract(archive, null, index.Items, "", Path.Combine(_root, "out"), new Operation()));
        Archives.CheckPassword(archive, "right", index.Items);
    }

    [Fact]
    public void ConflictsWhenExtractingFollowTheMode()
    {
        var archive = Make(new ArchiveOptions());
        var index = Archives.Read(archive, token: TestContext.Current.CancellationToken);
        var to = Directory.CreateDirectory(Path.Combine(_root, "out")).FullName;
        File.WriteAllText(Path.Combine(to, "readme.txt"), "mine");
        Archives.Extract(archive, null, index.Select(["readme.txt"]), "", to, new Operation(ConflictMode.KeepBoth));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(to, "readme.txt")));
        Assert.Equal("hello", File.ReadAllText(Path.Combine(to, "readme (2).txt")));
    }

    // A name like ../../evil.txt must not land outside the chosen folder.
    [Fact]
    public void NamesThatClimbOutAreRefused()
    {
        var archive = Path.Combine(_root, "evil.zip");
        using (var stream = File.Create(archive))
        using (var zip = new ZipOutputStream(stream))
        {
            zip.PutNextEntry(new ZipEntry("../../evil.txt"));
            zip.Write("bad"u8.ToArray());
            zip.CloseEntry();
        }
        var index = Archives.Read(archive, token: TestContext.Current.CancellationToken);
        var to = Path.Combine(_root, "out");
        Archives.Extract(archive, null, index.Items, "", to, new Operation());
        // Cleaned to evil.txt inside the folder rather than written above it.
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
        Assert.True(File.Exists(Path.Combine(to, "evil.txt")));
    }

    [Fact]
    public void NotAnArchiveSaysSo()
    {
        var fake = Write("fake.7z", "not really");
        var error = Assert.Throws<IOException>(() => Archives.Read(fake, token: TestContext.Current.CancellationToken));
        Assert.IsNotType<ArchivePasswordException>(error);
    }

    [Fact]
    public void ACancelledArchiveLeavesNothingBehind()
    {
        var path = Path.Combine(_root, "cancelled.zip");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Archives.Create(path, Sources, new ArchiveOptions(), new Operation(token: cancel.Token)));
        Assert.Empty(Directory.GetFiles(_root, "cancelled*"));
    }

    private static string Read(string archive, string? password, string key)
    {
        var to = Path.Combine(Path.GetDirectoryName(archive)!, "check-" + Guid.NewGuid().ToString("N")[..6]);
        var items = Archives.Read(archive, password).Select([key]);
        Archives.Extract(archive, password, items, "", to, new Operation());
        return File.ReadAllText(Path.Combine(to, key.Replace('/', '\\')));
    }

    [Fact]
    public void AddingAnEmptyFileCountsItOnce()
    {
        var archive = Make(new ArchiveOptions());
        var op = new Operation();
        Archives.Add(archive, null, "", [Write("empty.txt", "")], op);
        Assert.Equal(1, op.FilesDone);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void FilesCanBeAddedAndDeleted(ArchiveFormat format, string? password, ZipEncryption encryption)
    {
        var archive = Make(new ArchiveOptions(format, password, encryption));
        var extra = Write("more/extra.txt", "added");
        Write("more/folder/deep.txt", "deeper");

        var op = new Operation();
        Archives.Add(archive, password, "photos", [extra, Path.Combine(_root, "more", "folder")], op);
        Assert.Equal(2, op.FilesDone);
        // Nothing keeps the added files open, so a move can delete them afterwards.
        File.Delete(extra);
        var index = Archives.Read(archive, password, TestContext.Current.CancellationToken);
        Assert.Equal(["extra.txt", "folder", "june", "notes.txt"], index.List("photos").Select(e => e.Name).Order());
        Assert.Equal("added", Read(archive, password, "photos/extra.txt"));
        Assert.Equal("deeper", Read(archive, password, "photos/folder/deep.txt"));
        // New files get the archive's password.
        Assert.Equal(password != null, index.Items.Single(i => i.Key == "photos/extra.txt").IsEncrypted);
        Assert.Equal("hello", Read(archive, password, "readme.txt"));

        Archives.Delete(archive, ["photos/june", "readme.txt"], new Operation());
        index = Archives.Read(archive, password, TestContext.Current.CancellationToken);
        Assert.Equal(["empty", "photos"], index.List("").Select(e => e.Name).Order());
        Assert.Equal(["extra.txt", "folder", "notes.txt"], index.List("photos").Select(e => e.Name).Order());
        Assert.Equal("list", Read(archive, password, "photos/notes.txt"));

        Archives.AddFolder(archive, "photos/new", new Operation());
        Assert.Contains("new", Archives.Read(archive, password, TestContext.Current.CancellationToken).List("photos").Where(e => e.IsFolder).Select(e => e.Name));
    }

    [Theory]
    [InlineData(ConflictMode.Overwrite, "newer", null)]
    [InlineData(ConflictMode.Skip, "hello", null)]
    [InlineData(ConflictMode.KeepBoth, "hello", "newer")]
    public void AddingANameThatIsThereFollowsTheMode(ConflictMode mode, string kept, string? second)
    {
        var archive = Make(new ArchiveOptions(ArchiveFormat.Zip));
        var newer = Write("other/readme.txt", "newer");
        Archives.Add(archive, null, "", [newer], new Operation(mode));
        Assert.Equal(kept, Read(archive, null, "readme.txt"));
        var names = Archives.Read(archive, token: TestContext.Current.CancellationToken).List("").Select(e => e.Name).ToList();
        Assert.Equal(second != null, names.Contains("readme (2).txt"));
        if (second != null) Assert.Equal(second, Read(archive, null, "readme (2).txt"));
    }

    [Fact]
    public void AddingToAProtectedArchiveNeedsThePassword()
    {
        var archive = Make(new ArchiveOptions(Password: "s3cret"));
        var extra = Write("extra.txt", "added");
        var error = Assert.Throws<ArchivePasswordException>(() => Archives.Add(archive, null, "", [extra], new Operation()));
        Assert.False(error.WrongPassword);
    }

    [Fact]
    public void ArchivesThatCantBeWrittenSaySo()
    {
        var single = Path.Combine(_root, "single.txt.gz");
        using (var file = File.Create(single))
        using (var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionLevel.Optimal)) gzip.Write("text"u8.ToArray());
        Assert.Null(Archives.WritableFormat(single));
        var error = Assert.Throws<IOException>(() => Archives.Add(single, null, "", [Write("x.txt", "x")], new Operation()));
        Assert.Contains("can be opened but not changed", error.Message);
        Assert.Throws<IOException>(() => Archives.Delete(single, ["single.txt"], new Operation()));
    }

    [Fact]
    public void AnArchiveCantGoInsideItself()
    {
        var archive = Path.Combine(_root, "src", "self.zip");
        Archives.Create(archive, [Path.Combine(_root, "src", "readme.txt")], new ArchiveOptions(), new Operation());
        Assert.Throws<IOException>(() => Archives.Add(archive, null, "", [Path.Combine(_root, "src")], new Operation()));
        Assert.Equal(["readme.txt"], Archives.Read(archive, token: TestContext.Current.CancellationToken).List("").Select(e => e.Name));
    }

    [Theory]
    [InlineData(ArchiveFormat.Zip, null)]
    [InlineData(ArchiveFormat.Zip, "s3cret")]
    [InlineData(ArchiveFormat.TarGz, null)]
    public void ACancelledAddLeavesTheArchiveAsItWas(ArchiveFormat format, string? password)
    {
        var archive = Make(new ArchiveOptions(format, password));
        var before = File.ReadAllBytes(archive);
        // Cancel as soon as the first bytes are written.
        using var cancel = new CancellationTokenSource();
        var op = new Operation(progress: new Now(p => { if (p.BytesDone > 0) cancel.Cancel(); }), token: cancel.Token);
        var big = new string('x', 100_000);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            Archives.Add(archive, password, "", [Write("big1.txt", big), Write("big2.txt", big)], op));
        Assert.Equal(before, File.ReadAllBytes(archive));
        Assert.Empty(Directory.GetFiles(_root, "*.partial"));
    }

    private sealed class Now(Action<OperationProgress> report) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => report(value);
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    // An ISO reads like an archive, long names and folders included, and its files come out; it can't be changed.
    [Fact]
    public void AnIsoReadsAndExtractsButCantBeChanged()
    {
        var iso = Path.Combine(_root, "disc.iso");
        var builder = new DiscUtils.Iso9660.CDBuilder { UseJoliet = true, VolumeIdentifier = "DISC" };
        builder.AddFile("A long file name.txt", System.Text.Encoding.UTF8.GetBytes("hello"));
        builder.AddFile(@"docs\inner\deep.md", System.Text.Encoding.UTF8.GetBytes("deep"));
        builder.AddDirectory("empty");
        builder.Build(iso);

        Assert.True(ArchiveFormats.IsArchive(iso));
        Assert.Null(Archives.WritableFormat(iso));
        var index = Archives.Read(iso, token: TestContext.Current.CancellationToken);
        Assert.Equal(["A long file name.txt", "docs", "docs/inner", "docs/inner/deep.md", "empty"], index.Items.Select(i => i.Key).Order(StringComparer.Ordinal));
        Assert.Equal(5, index.Items.Single(i => i.Key == "A long file name.txt").Size);
        Assert.True(index.Items.Single(i => i.Key == "docs").IsFolder);

        var outside = Path.Combine(_root, "out");
        Archives.Extract(iso, null, index.Items.Where(i => i.Key.StartsWith("docs")).ToList(), "", outside, new Operation());
        Assert.Equal("deep", File.ReadAllText(Path.Combine(outside, "docs", "inner", "deep.md")));
        Archives.Extract(iso, null, index.Items.Where(i => i.Key == "A long file name.txt").ToList(), "", outside, new Operation());
        Assert.Equal("hello", File.ReadAllText(Path.Combine(outside, "A long file name.txt")));
    }
}
