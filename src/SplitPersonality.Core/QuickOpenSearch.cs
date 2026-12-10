namespace SplitPersonality.Core;

// Ctrl+Shift+O: favorites, recent folders and drives from here, and every other folder from Everything when it runs.
public static class QuickOpenSearch
{
    // Asked of Everything in one go and ranked here: Everything sorts by name, so asking for a few would get the
    // alphabetically first ones, not the best.
    public const int Fetch = 500;

    // System clutter that buries real folders. A whole path or just part of one; %variables% work.
    public static readonly string[] DefaultExcluded = [@"%SystemRoot%\WinSxS", "$Recycle.Bin", @"AppData\Local\Temp"];

    // A \ means a path is being typed, so Everything matches against whole paths.
    public static bool MatchPath(string term) => term.Contains('\\');

    // In Everything's own syntax: !path:"..." leaves a folder out, folder: leaves files out.
    public static string BuildQuery(string term, bool includeFiles, IEnumerable<string> excluded) =>
        term + string.Concat(excluded.Select(e => Environment.ExpandEnvironmentVariables(e.Trim().Replace("\"", "")))
                .Where(e => e.Length > 0).Select(e => $" !path:\"{e}\""))
            + (includeFiles ? "" : " folder:");

    // Higher is better, -1 for no match. The name counts most; a match only in the path still counts, lower down.
    public static int Score(string term, string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (name.Length == 0) name = path;
        var best = FuzzyMatch.Score(term, name);
        if (best < 0 && term.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => path.Contains(w, StringComparison.OrdinalIgnoreCase)))
            best = 200;
        return best;
    }

    // Everything's matches always stay in, even where FuzzyMatch disagrees; shorter paths win ties.
    public static List<EverythingItem> Rank(string term, IEnumerable<EverythingItem> items) =>
        items.Select(i => (Item: i, Score: Math.Max(Score(term, i.Path), 0)))
            .OrderByDescending(r => r.Score).ThenBy(r => r.Item.Path.Length).ThenBy(r => r.Item.Path, StringComparer.OrdinalIgnoreCase)
            .Select(r => r.Item).ToList();
}
