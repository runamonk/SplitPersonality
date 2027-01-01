using System.Text;
using SplitPersonality.Core;

namespace SplitPersonality.Tests;

public sealed class EverythingTests
{
    [Fact]
    public void RejectsDamagedReplies()
    {
        Assert.Throws<IOException>(() => Everything.Parse([]));
        var reply = new byte[40];
        BitConverter.GetBytes(int.MaxValue).CopyTo(reply, 4);
        Assert.Throws<IOException>(() => Everything.Parse(reply));
        BitConverter.GetBytes(1).CopyTo(reply, 4);
        BitConverter.GetBytes(int.MaxValue).CopyTo(reply, 24);
        Assert.Throws<IOException>(() => Everything.Parse(reply));
        BitConverter.GetBytes(28).CopyTo(reply, 24);
        BitConverter.GetBytes(int.MaxValue).CopyTo(reply, 28);
        Assert.Throws<IOException>(() => Everything.Parse(reply));
    }

    // Built by hand the way Everything lays out EVERYTHING_IPC_LIST2.
    [Fact]
    public void ReadsEverythingsAnswer()
    {
        string[] paths = [@"C:\Windows\notepad.exe", @"C:\Tools"];
        var data = new MemoryStream();
        var writer = new BinaryWriter(data);
        writer.Write(2); writer.Write(2); writer.Write(0); writer.Write(4); writer.Write(1);
        var offset = 20 + paths.Length * 8;
        for (var i = 0; i < paths.Length; i++)
        {
            writer.Write(i == 1 ? 1 : 0);
            writer.Write(offset);
            offset += 4 + (paths[i].Length + 1) * 2;
        }
        foreach (var path in paths)
        {
            writer.Write(path.Length);
            writer.Write(Encoding.Unicode.GetBytes(path + "\0"));
        }
        var items = Everything.Parse(data.ToArray());
        Assert.Equal([new EverythingItem(paths[0], false), new EverythingItem(paths[1], true)], items);
    }

    // With size and date asked for: they follow each path, and -1 means Everything doesn't know.
    [Fact]
    public void ReadsSizesAndDates()
    {
        var modified = new DateTime(2026, 10, 30, 14, 30, 31, DateTimeKind.Utc);
        (string Path, long Size, long Date)[] rows = [(@"C:\Windows\notepad.exe", 360448, modified.ToFileTimeUtc()), (@"C:\Tools", -1, -1)];
        var data = new MemoryStream();
        var writer = new BinaryWriter(data);
        writer.Write(2); writer.Write(2); writer.Write(0); writer.Write(0x54); writer.Write(1);
        var offset = 20 + rows.Length * 8;
        for (var i = 0; i < rows.Length; i++)
        {
            writer.Write(i == 1 ? 1 : 0);
            writer.Write(offset);
            offset += 4 + (rows[i].Path.Length + 1) * 2 + 16;
        }
        foreach (var row in rows)
        {
            writer.Write(row.Path.Length);
            writer.Write(Encoding.Unicode.GetBytes(row.Path + "\0"));
            writer.Write(row.Size);
            writer.Write(row.Date);
        }
        Assert.Equal([new EverythingItem(rows[0].Path, false, 360448, modified), new EverythingItem(rows[1].Path, true)], Everything.Parse(data.ToArray()));
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1, "1 byte")]
    [InlineData(1023, "1023 bytes")]
    [InlineData(1024, "1 KB")]
    [InlineData(360448, "352 KB")]
    [InlineData(1290000, "1.23 MB")]
    [InlineData(12900000, "12.3 MB")]
    [InlineData(963284808, "919 MB")]
    [InlineData(1073741824L * 5, "5 GB")]
    public void SizesReadLikeExplorer(long bytes, string text) =>
        Assert.Equal(text, SizeText.Short(bytes).Replace(',', '.'));

    [Fact]
    public void LeftOutFoldersAndFilesOnlyUseEverythingsSyntax()
    {
        var windows = Environment.ExpandEnvironmentVariables("%SystemRoot%");
        Assert.Equal($"report !path:\"{windows}\\WinSxS\" !path:\"node_modules\" folder:",
            QuickOpenSearch.BuildQuery("report", includeFiles: false, [@"%SystemRoot%\WinSxS", " node_modules ", "", "\"\""]));
        Assert.Equal("report", QuickOpenSearch.BuildQuery("report", includeFiles: true, []));
    }

    [Fact]
    public void ClosestFolderNamesComeFirstAndPathMatchesStay()
    {
        var ranked = QuickOpenSearch.Rank("report",
        [
            new(@"C:\Work\old reports\summary", true),
            new(@"C:\Work\annual-report", true),
            new(@"D:\report", true),
            new(@"C:\Work\report", true),
        ]);
        Assert.Equal([@"D:\report", @"C:\Work\report", @"C:\Work\annual-report", @"C:\Work\old reports\summary"], ranked.Select(r => r.Path));
    }

    [Fact]
    public void EverythingsWindowNamesTellItsInstance()
    {
        Assert.Equal("EVERYTHING_TASKBAR_NOTIFICATION", Everything.ClassFor(""));
        Assert.Equal("EVERYTHING_TASKBAR_NOTIFICATION_(1.5a)", Everything.ClassFor("1.5a"));
        Assert.Equal("", Everything.InstanceOf("EVERYTHING_TASKBAR_NOTIFICATION"));
        Assert.Equal("1.5a", Everything.InstanceOf("EVERYTHING_TASKBAR_NOTIFICATION_(1.5a)"));
        Assert.Equal("work", Everything.InstanceOf(Everything.ClassFor("work")));
        Assert.Null(Everything.InstanceOf("EVERYTHING"));
        Assert.Null(Everything.InstanceOf("Notepad"));
        Assert.True(Everything.IsTooOld(new Version(1, 3, 4, 686)));
        Assert.False(Everything.IsTooOld(new Version(1, 4, 1, 1026)));
        Assert.False(Everything.IsTooOld(new Version(1, 5, 0, 1383)));
    }

    [Fact]
    public void ARunningEverythingSaysWhichVersionItIs()
    {
        Assert.SkipUnless(Everything.IsRunning, "Everything isn't running.");
        var running = Everything.Running();
        Assert.NotEmpty(running);
        Assert.All(running, r => Assert.True(r.Version is { } v && !Everything.IsTooOld(v), $"{r.Instance}: {r.Version}"));
        var current = Everything.Current(null);
        Assert.NotNull(current);
        Assert.Contains(running, r => r.Instance == current.Value.Instance && r.Version == current.Value.Version);
    }

    // Only where Everything runs, so not on the build server.
    [Fact]
    public async Task FindsNotepadWhenEverythingRuns()
    {
        Assert.SkipUnless(Everything.IsRunning, "Everything isn't running.");
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        var items = await Everything.SearchAsync("notepad.exe", false, 50, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var found = Assert.Single(items!, i => i.Path.Equals(notepad, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(new FileInfo(notepad).Length, found.Size);
        Assert.Equal(File.GetLastWriteTimeUtc(notepad), found.Modified);
        var byPath = await Everything.SearchAsync(@"windows\notepad.exe", true, 50, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Contains(byPath!, i => i.Path.Equals(notepad, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task EverythingLeavesOutWhatItIsTold()
    {
        Assert.SkipUnless(Everything.IsRunning, "Everything isn't running.");
        var token = TestContext.Current.CancellationToken;
        var system = Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32");
        var excluded = await Everything.SearchAsync(QuickOpenSearch.BuildQuery("comctl32.dll", true, [@"%SystemRoot%\System32"]), false, 1000, TimeSpan.FromSeconds(5), token);
        Assert.DoesNotContain(excluded!, i => i.Path.StartsWith(system + @"\", StringComparison.OrdinalIgnoreCase));
        var folders = await Everything.SearchAsync(QuickOpenSearch.BuildQuery("windows", false, []), false, 200, TimeSpan.FromSeconds(5), token);
        Assert.NotEmpty(folders!);
        Assert.All(folders!, i => Assert.True(i.IsFolder));
    }

    [Fact]
    public async Task ACancelledSearchStops()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Everything.SearchAsync("x", false, 10, TimeSpan.FromSeconds(5), cancelled.Token));
    }
}
