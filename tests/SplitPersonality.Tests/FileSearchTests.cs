using System.Text;
using SplitPersonality.Core;

namespace SplitPersonality.Tests;

public class FileSearchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sp-search-" + Guid.NewGuid().ToString("N"));

    public FileSearchTests()
    {
        Write(@"notes\todo.txt", "buy milk\nInvoice 42 is due\n");
        Write(@"notes\old\invoice.pdf", "%PDF");
        Write(@"notes\wide.txt", "", Encoding.Unicode, "line one\r\nthe Invoice here\r\n");
        Write(@"bin.dat", "x\0\0invoice");
        Write(@"node_modules\lib\invoice.js", "invoice");
        Write(@"big.log", new string('a', 4000));
        Directory.CreateDirectory(Path.Combine(_root, "invoices"));
    }

    public void Dispose() => Directory.Delete(_root, true);

    private void Write(string name, string text, Encoding? encoding = null, string? encoded = null)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (encoding != null) File.WriteAllText(path, encoded, encoding);
        else File.WriteAllText(path, text);
    }

    private async Task<List<string>> Find(SearchQuery query)
    {
        var run = new SearchRun(query with { UseEverything = false });
        await run.Start();
        Assert.True(run.Done);
        Assert.Null(run.Error);
        return run.Snapshot().Select(e => Path.GetRelativePath(_root, e.Path)).Order().ToList();
    }

    private SearchQuery Query(string name = "", string? text = null) =>
        new(_root, name, text, Excluded: ["node_modules", "$Recycle.Bin"]);

    [Fact]
    public async Task NamesAreFoundInSubfoldersButNotInExcludedOnes()
    {
        Assert.Equal(["invoices", @"notes\old\invoice.pdf"], await Find(Query("invoice")));
        Assert.Equal([@"notes\old\invoice.pdf"], await Find(Query("*.pdf")));
        Assert.Equal(["invoices"], await Find(Query("invoice") with { Subfolders = false }));
        Assert.Equal([@"notes\old\invoice.pdf"], await Find(Query("invoice") with { IncludeFolders = false }));
    }

    [Fact]
    public async Task AnExcludedFolderStillSearchesWhenTheSearchStartsInIt()
    {
        var run = new SearchRun(Query("invoice") with { Root = Path.Combine(_root, "node_modules"), UseEverything = false });
        await run.Start();
        Assert.Single(run.Snapshot());
        Assert.True(SearchRun.IsExcluded(@"C:\a\node_modules\b", ["node_modules"]));
        Assert.False(SearchRun.IsExcluded(@"C:\a\node_modules_old", ["node_modules"]));
        Assert.True(SearchRun.IsExcluded(@"C:\Windows\WinSxS\x", [@"C:\Windows\WinSxS"]));
        Assert.False(SearchRun.IsExcluded(@"C:\Windows\WinSxSold", [@"C:\Windows\WinSxS"]));
    }

    [Fact]
    public async Task TextIsFoundWithItsLineAndBinaryFilesAreSkipped()
    {
        var run = new SearchRun(Query(text: "invoice") with { UseEverything = false });
        await run.Start();
        var found = run.Snapshot().ToDictionary(e => Path.GetRelativePath(_root, e.Path), e => e.Hit!);
        // The UTF-16 file counts; bin.dat has zero bytes and the folder can't hold text.
        Assert.Equal([@"notes\todo.txt", @"notes\wide.txt"], found.Keys.Order());
        Assert.Equal(["buy milk", "Invoice 42 is due"], found[@"notes\todo.txt"].Lines);
        var wide = found[@"notes\wide.txt"];
        Assert.Equal((2, 5), (wide.Row, wide.Column));
        Assert.Equal(["line one", "the Invoice here"], wide.Lines);
    }

    [Fact]
    public void PreviewKeepsTheFirstMatchInViewAndItsOriginalColumn()
    {
        Write("long.txt", "0\n1\n2\n3\n" + new string(' ', 500) + "abc42 abc43\n5\n6\n7\n8");
        var hit = SearchRun.FindText(Path.Combine(_root, "long.txt"), new(@"abc\d+"), TestContext.Current.CancellationToken)!;
        Assert.Equal((5, 501, 2), (hit.Row, hit.Column, hit.FirstRow));
        Assert.Equal(7, hit.Lines.Count);
        Assert.Equal("1", hit.Lines[0]);
        Assert.Equal("7", hit.Lines[^1]);
        Assert.Equal("abc42", hit.Lines[3].Substring(hit.HighlightStart, hit.HighlightLength));
    }

    [Fact]
    public async Task TextOptionsNarrowTheMatch()
    {
        Assert.Equal([@"notes\wide.txt"], await Find(Query(text: "Invoice here") with { MatchCase = true }));
        Assert.Empty(await Find(Query(text: "invoice here") with { MatchCase = true }));
        Assert.Empty(await Find(Query(text: "Invoic") with { WholeWord = true }));
        Assert.Equal([@"notes\todo.txt"], await Find(Query(text: @"Invoice \d+") with { UseRegex = true }));
        Assert.ThrowsAny<ArgumentException>(() => (Query(text: "(") with { UseRegex = true }).TextMatcher());
        // Too big to read is skipped.
        Assert.Empty(await Find(Query("big.log", "aaa") with { MaxTextBytes = 100 }));
    }

    [Fact]
    public async Task SizeAndDateFiltersApplyToFiles()
    {
        Assert.Equal(["big.log"], await Find(Query() with { MinSize = 1000 }));
        var old = Path.Combine(_root, @"notes\todo.txt");
        File.SetLastWriteTime(old, new DateTime(2020, 5, 1, 12, 0, 0));
        Assert.Equal([@"notes\todo.txt"], await Find(Query("*.txt") with { Before = new DateTime(2020, 5, 1) }));
        Assert.Equal([@"notes\wide.txt"], await Find(Query("*.txt") with { After = new DateTime(2020, 5, 2) }));
    }

    [Fact]
    public async Task GoneResultsCanBePrunedAndTheQueryDescribesItself()
    {
        var run = new SearchRun(Query("*.txt") with { UseEverything = false });
        await run.Start();
        File.Delete(Path.Combine(_root, @"notes\todo.txt"));
        run.Prune();
        Assert.Equal([@"notes\wide.txt"], run.Snapshot().Select(e => Path.GetRelativePath(_root, e.Path)));
        Assert.Equal("*.txt", Query("*.txt").Describe());
        Assert.Equal("*.txt with \"due\"", Query("*.txt", "due").Describe());
        Assert.Equal("\"due\"", Query(text: "due").Describe());
        Assert.Equal("everything", Query().Describe());
    }

    [Fact]
    public async Task EverythingFindsTheSameAsWalking()
    {
        Assert.SkipUnless(Everything.IsRunning, "Everything isn't running.");
        foreach (var query in new[] { Query("invoice"), Query("*.txt !wide*"), Query("invoice") with { Subfolders = false }, Query() with { MinSize = 1000 },
            Query(text: "invoice"), Query("*.txt", "due") })
        {
            var walked = await Find(query);
            List<string> found = [];
            // Everything sees new files within moments; give it a few tries.
            for (var i = 0; i < 20; i++)
            {
                var run = new SearchRun(query);
                await run.Start();
                Assert.True(run.ViaEverything);
                found = run.Snapshot().Select(e => Path.GetRelativePath(_root, e.Path)).Order().ToList();
                if (found.SequenceEqual(walked)) break;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.Equal(walked, found);
        }
    }
}
