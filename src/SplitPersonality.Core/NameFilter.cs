using System.Text.RegularExpressions;

namespace SplitPersonality.Core;

// A panel's filter box. "report" keeps names containing it; "*.txt" and "img_??" are wildcards;
// several terms separated by ; or spaces keep anything matching one of them; a leading ! leaves matches out.
// "*.jpg *.png !thumb*" keeps pictures except thumbnails.
public sealed class NameFilter
{
    private readonly List<Regex> _keep = [], _drop = [];

    public NameFilter(string? text)
    {
        foreach (var raw in (text ?? "").Split([';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var exclude = raw.StartsWith('!');
            var term = exclude ? raw[1..] : raw;
            if (term.Length == 0) continue;
            (exclude ? _drop : _keep).Add(ToRegex(term));
        }
    }

    public bool IsEmpty => _keep.Count == 0 && _drop.Count == 0;

    public bool Matches(string name) =>
        (_keep.Count == 0 || _keep.Any(r => r.IsMatch(name))) && !_drop.Any(r => r.IsMatch(name));

    // Wildcards match the whole name, like a command prompt; plain text matches anywhere in it.
    private static Regex ToRegex(string term)
    {
        var wild = term.Contains('*') || term.Contains('?');
        var pattern = Regex.Escape(term).Replace(@"\*", ".*").Replace(@"\?", ".");
        return new Regex(wild ? "^" + pattern + "$" : pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
