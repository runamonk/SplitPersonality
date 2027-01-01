using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace SplitPersonality.Core;

public sealed record SearchHit(int Row, int Column, int FirstRow, IReadOnlyList<string> Lines, int HighlightStart, int HighlightLength);

// What Ctrl+F looks for. Name works like the panel filter ("*.pdf report", "!thumb*"); empty matches everything.
// Text, when set, has to be in the file. Sizes are bytes; dates are local and After/Before are inclusive days.
public sealed record SearchQuery(string Root, string Name = "", string? Text = null, bool MatchCase = false, bool WholeWord = false,
    bool UseRegex = false, bool Subfolders = true, bool IncludeFolders = true, long? MinSize = null, long? MaxSize = null,
    DateTime? After = null, DateTime? Before = null, IReadOnlyList<string>? Excluded = null, long MaxTextBytes = 50L << 20,
    bool UseEverything = true)
{
    // Text and sizes only make sense for files, so either leaves folders out.
    public bool FilesOnly => !IncludeFolders || Text is { Length: > 0 } || MinSize != null || MaxSize != null;

    // "*.pdf containing "invoice"": the tab's title.
    public string Describe()
    {
        var name = Name.Trim().Length > 0 ? Name.Trim() : Text is { Length: > 0 } ? "" : "everything";
        var text = Text is { Length: > 0 } ? $"\"{Text}\"" : "";
        return name.Length == 0 ? text : text.Length == 0 ? name : $"{name} with {text}";
    }

    // Throws ArgumentException for a regex that doesn't parse, so the dialog can say so before searching.
    public Regex? TextMatcher()
    {
        if (Text is not { Length: > 0 } text) return null;
        var pattern = UseRegex ? text : Regex.Escape(text);
        if (WholeWord) pattern = $@"\b(?:{pattern})\b";
        return new Regex(pattern, (MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
    }
}

// One search, running or done. Its results stay with it, so a tab or Back can show them again without searching.
// Changed is raised from the search's thread, a few times a second while it runs and once at the end.
public sealed class SearchRun
{
    // Folders a search skips unless it starts inside one: system clutter and build output nobody means to search.
    public static readonly string[] DefaultExcluded =
        ["$Recycle.Bin", "System Volume Information", @"%SystemRoot%\WinSxS", @"AppData\Local\Temp", "node_modules", ".git"];

    // Everything is asked for at most this many; past it the folders are walked instead. A text search
    // asks for more, since each one only costs a file read, which walking would need anyway.
    public const int EverythingLimit = 20000, EverythingTextLimit = 500000;

    // Files read at once when looking for text.
    private static readonly int Readers = Math.Clamp(Environment.ProcessorCount, 2, 8);
    private int _read;

    private readonly List<FileEntry> _found = [];
    private readonly CancellationTokenSource _stop = new();
    private long _lastRaised;

    public SearchRun(SearchQuery query) => Query = query;

    public Guid Id { get; } = Guid.NewGuid();
    public bool Restored { get; }

    public SearchRun(SearchQuery query, Guid id, IEnumerable<FileEntry> results, bool stopped) : this(query)
    {
        Id = id;
        _found.AddRange(results);
        Stopped = stopped;
        Done = Restored = true;
    }

    public SearchQuery Query { get; }
    public bool Done { get; private set; }
    public bool Stopped { get; private set; }
    public bool ViaEverything { get; private set; }
    public string? Error { get; private set; }
    public string? Looking { get; private set; }
    public int Count { get { lock (_found) return _found.Count; } }
    // Files read so far, when looking for text.
    public int Read => _read;
    public TimeSpan Took { get; private set; }
    public event Action? Changed;

    public List<FileEntry> Snapshot(int start = 0, int limit = int.MaxValue)
    {
        lock (_found) return _found.GetRange(start, Math.Min(limit, _found.Count - start));
    }

    public Task Start() => Task.Run(Run);

    public void Stop()
    {
        if (Done) return;
        Stopped = true;
        _stop.Cancel();
    }

    // Takes out results that are gone, after a delete or move.
    public void Prune()
    {
        lock (_found) _found.RemoveAll(e => e.IsFolder ? !Directory.Exists(e.Path) : !File.Exists(e.Path));
    }

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        try
        {
            var text = Query.TextMatcher();
            // Everything lists what to look at in a moment; walking the folders finds the same, slowly.
            var candidates = (Query.UseEverything ? FromEverything(text == null ? EverythingLimit : EverythingTextLimit) : null) ?? Walk();
            if (text == null)
                foreach (var entry in candidates) Add(entry);
            else
                Parallel.ForEach(candidates, new ParallelOptions { MaxDegreeOfParallelism = Readers, CancellationToken = _stop.Token }, entry =>
                {
                    if (entry.Size > Query.MaxTextBytes) return;
                    Interlocked.Increment(ref _read);
                    if (ViaEverything) Looking = Path.GetDirectoryName(entry.Path);
                    if (FindText(entry.Path, text, _stop.Token) is { } hit) Add(entry with { Hit = hit });
                    else Tick();
                });
        }
        catch (OperationCanceledException) { }
        catch (AggregateException e) when (e.InnerExceptions.All(i => i is OperationCanceledException)) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Error = e.Message; }
        Took = clock.Elapsed;
        Looking = null;
        Done = true;
        Changed?.Invoke();
    }

    internal void Add(FileEntry entry)
    {
        lock (_found) _found.Add(entry);
        Tick();
    }

    // A few times a second, so the panel can show what's been found and how far it's got.
    private void Tick()
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastRaised);
        if (now - last < 250 || Interlocked.CompareExchange(ref _lastRaised, now, last) != last) return;
        Changed?.Invoke();
    }

    private bool Keeps(string name, bool folder, long? size, DateTime? modified, NameFilter filter)
    {
        if (folder && Query.FilesOnly) return false;
        if (!filter.Matches(name)) return false;
        if (!folder && (size < Query.MinSize || size > Query.MaxSize)) return false;
        if (Query.After is { } after && !(modified >= after.Date)) return false;
        if (Query.Before is { } before && !(modified < before.Date.AddDays(1))) return false;
        return true;
    }

    // Excluded folders match by whole names along the path ("node_modules", "AppData\Local\Temp"), or a
    // full path from its start. One the search starts inside of doesn't count: searching there was asked for.
    private List<string> Exclusions()
    {
        var root = Query.Root;
        return (Query.Excluded ?? []).Select(e => Environment.ExpandEnvironmentVariables(e.Trim()).Trim('"').TrimEnd('\\'))
            .Where(e => e.Length > 0 && !IsExcluded(root, [e])).ToList();
    }

    public static bool IsExcluded(string folder, IReadOnlyList<string> excluded)
    {
        var path = "\\" + folder.TrimEnd('\\') + "\\";
        foreach (var e in excluded)
        {
            if (Path.IsPathRooted(e) && e.Contains(':') ? folder.StartsWith(e, StringComparison.OrdinalIgnoreCase)
                    && (folder.Length == e.Length || folder[e.Length] == '\\')
                : path.Contains("\\" + e.Trim('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // What fits the name, size and date, folder by folder. Text is looked for afterwards.
    private IEnumerable<FileEntry> Walk()
    {
        var token = _stop.Token;
        var filter = new NameFilter(Query.Name);
        var excluded = Exclusions();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        var folders = new Stack<string>();
        folders.Push(Query.Root);
        while (folders.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var folder = folders.Pop();
            Looking = folder;
            Tick();
            IEnumerable<FileSystemInfo> items;
            try { items = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
            var below = new List<string>();
            foreach (var info in items)
            {
                token.ThrowIfCancellationRequested();
                var isFolder = (info.Attributes & FileAttributes.Directory) != 0;
                DateTime? modified = null;
                try { modified = info.LastWriteTime; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                long? size = isFolder ? null : ((FileInfo)info).Length;
                // Junctions and links aren't followed, so a loop can't trap the search.
                if (isFolder && Query.Subfolders && (info.Attributes & FileAttributes.ReparsePoint) == 0 && !IsExcluded(info.FullName, excluded))
                    below.Add(info.FullName);
                if (Keeps(info.Name, isFolder, size, modified, filter))
                    yield return new FileEntry(info.Name, info.FullName, isFolder, size, modified, info.Attributes);
            }
            // Pushed backwards so folders are searched in name order.
            below.Sort(StringComparer.OrdinalIgnoreCase);
            for (var i = below.Count - 1; i >= 0; i--) folders.Push(below[i]);
        }
    }

    // Only the selected result needs every occurrence.
    public static List<(int Row, int Column, int Length)> FindMatches(string file, Regex text, CancellationToken token)
    {
        var matches = new List<(int, int, int)>();
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        if (LooksBinary(stream)) return matches;
        stream.Position = 0;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var row = 0;
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            row++;
            foreach (var match in text.EnumerateMatches(line))
            {
                token.ThrowIfCancellationRequested();
                matches.Add((row, match.Index + 1, match.Length));
            }
        }
        return matches;
    }

    // Editor positions are one-based. Only the preview is clipped.
    public static SearchHit? FindText(string file, Regex text, CancellationToken token = default, int? savedRow = null,
        int previewLines = 7, int savedColumn = 1)
    {
        const int context = 3;
        ArgumentOutOfRangeException.ThrowIfLessThan(previewLines, 1);
        const int width = 200;
        static string Clip(string line, int start = 0) =>
            line.Length - start > width ? line.Substring(start, width) + "…" : line[start..];
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            if (LooksBinary(stream)) return null;
            stream.Position = 0;
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var previous = new Queue<string>();
            var expanded = savedRow == null ? null : new List<string>();
            var number = 0;
            while ((savedRow == null || number < savedRow) && reader.ReadLine() is { } line)
            {
                number++;
                if ((number & 1023) == 0) token.ThrowIfCancellationRequested();
                if (savedRow != null && number < savedRow)
                {
                    if (number > savedRow - previewLines) expanded!.Add(line);
                    continue;
                }
                if (savedRow != null && savedColumn > line.Length + 1) return null;
                var match = text.Match(line, savedRow == null ? 0 : savedColumn - 1);
                if (!match.Success)
                {
                    if (previous.Count == context) previous.Dequeue();
                    previous.Enqueue(line);
                    continue;
                }
                if (expanded != null)
                {
                    // Keep extra lines above the match in case we run out below it.
                    var first = number - expanded.Count;
                    expanded.Add(line);
                    var after = Math.Max(previewLines / 2, previewLines - expanded.Count);
                    while (after-- > 0 && reader.ReadLine() is { } following)
                    {
                        token.ThrowIfCancellationRequested();
                        expanded.Add(following);
                    }
                    var skip = Math.Max(0, expanded.Count - previewLines);
                    if (skip > 0) expanded.RemoveRange(0, skip);
                    return new SearchHit(number, match.Index + 1, first + skip, expanded, match.Index, match.Length);
                }
                var lines = previous.Select(s => Clip(s)).ToList();
                var start = Math.Max(0, match.Index - 32);
                var prefix = start > 0 ? "…" : "";
                lines.Add(prefix + Clip(line, start));
                for (var i = 0; i < context && reader.ReadLine() is { } next; i++) lines.Add(Clip(next));
                var offset = match.Index - start;
                return new SearchHit(number, match.Index + 1, number - previous.Count, lines,
                    prefix.Length + offset, Math.Min(match.Length, width - offset));
            }
        }
        catch (RegexMatchTimeoutException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    // A zero byte early on means a program, picture or the like, unless a byte order mark says it's UTF-16.
    private static bool LooksBinary(Stream stream)
    {
        var start = new byte[8192];
        var read = stream.Read(start, 0, start.Length);
        if (read >= 2 && (start[0] == 0xFF && start[1] == 0xFE || start[0] == 0xFE && start[1] == 0xFF)) return false;
        return Array.IndexOf(start, (byte)0, 0, read) >= 0;
    }

    // What fits the name, size and date, from Everything when it's running. Null to walk the folders instead.
    private List<FileEntry>? FromEverything(int limit)
    {
        if (!Everything.IsRunning) return null;
        var root = Query.Root.TrimEnd('\\');
        // A term with a \ matches whole paths in Everything, so the folder and the excluded ones can be given that way.
        var search = new StringBuilder(Query.Subfolders ? $"\"{root}\\\"" : $"parent:\"{root}\"");
        // The panel filter's "a b" means either; Everything's means both, so they go in a <a|b> group.
        var terms = Query.Name.Split([';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var keep = terms.Where(t => !t.StartsWith('!')).Select(t => t.Replace("\"", "")).Where(t => t.Length > 0).ToList();
        if (keep.Count > 0) search.Append(" <").Append(string.Join("|", keep.Select(t => $"\"{t}\""))).Append('>');
        foreach (var drop in terms.Where(t => t.StartsWith('!') && t.Length > 1)) search.Append($" !\"{drop[1..].Replace("\"", "")}\"");
        foreach (var e in Exclusions())
            search.Append(Path.IsPathRooted(e) && e.Contains(':') ? $" !path:\"{e}\"" : $" !\"\\{e.Trim('\\')}\\\"");
        if (Query.FilesOnly) search.Append(" file:");
        IReadOnlyList<EverythingItem>? items;
        try { items = Everything.SearchAsync(search.ToString(), false, limit, TimeSpan.FromSeconds(30), _stop.Token).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is TimeoutException or IOException or System.ComponentModel.Win32Exception) { return null; }
        if (items == null || items.Count >= limit) return null;
        ViaEverything = true;
        var filter = new NameFilter(Query.Name);
        var found = new List<FileEntry>();
        foreach (var item in items)
        {
            var name = Path.GetFileName(item.Path.TrimEnd('\\'));
            var modified = item.Modified?.ToLocalTime();
            // Everything matched the path too; the name still has to fit, the same as walking.
            if (PathRules.AreEqual(item.Path, Query.Root) || !Keeps(name, item.IsFolder, item.Size, modified, filter)) continue;
            found.Add(new FileEntry(name, item.Path, item.IsFolder, item.IsFolder ? null : item.Size, modified));
        }
        return found;
    }
}
