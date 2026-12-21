using System.Text.Json;
using SplitPersonality.Core;

namespace SplitPersonality;

// Keep large result lists out of settings and never save the surrounding file contents.
internal sealed record SavedSearch(bool Stopped, SavedSearch.Result[] Items)
{
    internal sealed record Result(string Path, bool IsFolder, long? Size, DateTime? Modified, FileAttributes Attributes, int Row, int Column);

    public SearchRun Restore(SearchQuery query, Guid id) => new(query, id, Items.Select(item =>
        new FileEntry(Path.GetFileName(item.Path), item.Path, item.IsFolder, item.Size, item.Modified, item.Attributes,
            Hit: item.Row > 0 ? new SearchHit(item.Row, item.Column, 0, [], 0, 0) : null)), Stopped);

    public static Dictionary<Guid, SavedSearch> Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var stream = File.OpenRead(path);
            var searches = JsonSerializer.Deserialize<Dictionary<Guid, SavedSearch>>(stream);
            if (searches == null || searches.Values.Any(s => s?.Items == null ||
                s.Items.Any(i => i == null || !Path.IsPathFullyQualified(i.Path)))) return [];
            return searches;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return []; }
    }

    public static void Save(string path, IEnumerable<SearchRun> runs)
    {
        var saved = runs.DistinctBy(run => run.Id).ToDictionary(run => run.Id, run =>
            new SavedSearch(!run.Done || run.Stopped, run.Snapshot().Select(e =>
                new Result(e.Path, e.IsFolder, e.Size, e.Modified, e.Attributes, e.Hit?.Row ?? 0, e.Hit?.Column ?? 0)).ToArray()));
        if (saved.Count == 0) File.Delete(path);
        else AtomicFile.WriteAllText(path, JsonSerializer.Serialize(saved));
    }
}
