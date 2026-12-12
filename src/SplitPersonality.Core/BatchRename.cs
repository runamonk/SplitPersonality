using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SplitPersonality.Core;

public enum RenameMode { Wildcard, Replace, Regex }
public enum RenameCase { Keep, Lower, Upper, Title, Sentence }

// Old/New: in Wildcard mode * and ? in Old are picked up and fill the * and ? in New, in order.
// In Replace mode Old is plain text found anywhere; in Regex mode it's a .NET pattern and New can use $1.
// New can also hold [#] (a number, [###] padded to 3), [name], [ext], [date], [time] and [folder].
public sealed record RenameRule(RenameMode Mode = RenameMode.Wildcard, string Old = "*", string New = "*",
    bool MatchCase = false, bool IgnoreExtension = true, RenameCase Case = RenameCase.Keep, int NumberFrom = 1, int NumberStep = 1);

public sealed record RenameSource(string Path, bool IsFolder, DateTime? Modified = null);

public sealed record RenamePlan(RenameSource Source, string NewName, string? Problem, bool Matched)
{
    public string OldName => System.IO.Path.GetFileName(Source.Path);
    public string Target => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Source.Path)!, NewName);
    public bool Changes => Problem == null && NewName != OldName;
}

public static class BatchRename
{
    private static readonly Regex TokenPattern = new(@"\[(#+|name|ext|date|time|folder)\]", RegexOptions.IgnoreCase);

    // Works out every new name without touching anything. A bad regular expression throws ArgumentException.
    public static IReadOnlyList<RenamePlan> Preview(IReadOnlyList<RenameSource> items, RenameRule rule, Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        var match = Matcher(rule);
        var plans = new List<RenamePlan>();
        var number = rule.NumberFrom;
        foreach (var given in items)
        {
            // One spelling of each path, so clashes are found however it was written.
            var item = given with { Path = System.IO.Path.GetFullPath(given.Path) };
            var name = System.IO.Path.GetFileName(item.Path);
            var (stem, extension) = Split(name, item.IsFolder || !rule.IgnoreExtension);
            string renamed;
            try
            {
                if (!match.IsMatch(stem)) { plans.Add(new(item, name, null, false)); continue; }
                var replacement = Tokens(rule.New, item, number, rule.Mode == RenameMode.Regex);
                number += rule.NumberStep;
                renamed = rule.Mode switch
                {
                    RenameMode.Wildcard => Fill(match.Match(stem), replacement),
                    RenameMode.Replace => stem.Replace(rule.Old, replacement, rule.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase),
                    _ => match.Replace(stem, replacement),
                };
            }
            catch (RegexMatchTimeoutException) { throw new ArgumentException($"That pattern takes too long on {name}."); }
            var full = ChangeCase(renamed, rule.Case) + extension;
            try { plans.Add(new(item, FolderListing.ValidateName(full), null, true)); }
            catch (IOException e) { plans.Add(new(item, full, e.Message, true)); }
        }
        return Clashes(plans, exists);
    }

    // Renames the plans that change. One whose new name is still held by another in the set steps aside to a
    // temporary name first, so swaps and shifts (a→b, b→c) work. If it stops part way, those go back.
    public static IReadOnlyList<string> Apply(IReadOnlyList<RenamePlan> plans, Operation op)
    {
        var moves = plans.Where(p => p.Changes).ToList();
        op.FilesTotal = moves.Count;
        static string Full(string path) => System.IO.Path.GetFullPath(path);
        var held = new HashSet<string>(moves.Select(m => Full(m.Source.Path)), StringComparer.OrdinalIgnoreCase);
        var aside = new List<(string Temp, RenamePlan Plan)>();
        var done = new List<string>();
        try
        {
            foreach (var move in moves)
            {
                op.Starting(move.OldName);
                if (!PathRules.AreEqual(move.Target, move.Source.Path) && held.Contains(Full(move.Target)))
                {
                    var temp = FileOperations.Rename(move.Source.Path, move.OldName + ".sp-" + Guid.NewGuid().ToString("N")[..8]);
                    aside.Add((temp, move));
                }
                else
                {
                    done.Add(FileOperations.Rename(move.Source.Path, move.NewName));
                    op.FileDone();
                }
                held.Remove(Full(move.Source.Path));
            }
            while (aside.Count > 0)
            {
                var (temp, plan) = aside[0];
                done.Add(FileOperations.Rename(temp, plan.NewName));
                aside.RemoveAt(0);
                op.FileDone();
            }
            return done;
        }
        finally
        {
            // Stopped part way: anything still on a temporary name gets its old name back, or its new one,
            // or when both are taken (a rotation stopped half way) a free one next to its old name.
            foreach (var (temp, plan) in aside)
            {
                var folder = System.IO.Path.GetDirectoryName(temp)!;
                foreach (var name in new Func<string>[] { () => plan.OldName, () => plan.NewName, () => System.IO.Path.GetFileName(PathRules.FreeName(folder, plan.OldName)) })
                {
                    try { FileOperations.Rename(temp, name()); break; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
        }
    }

    private static Regex Matcher(RenameRule rule)
    {
        var options = rule.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase;
        var timeout = TimeSpan.FromSeconds(1);
        switch (rule.Mode)
        {
            case RenameMode.Wildcard:
                var pattern = new StringBuilder("^");
                foreach (var c in string.IsNullOrEmpty(rule.Old) ? "*" : rule.Old)
                    pattern.Append(c switch { '*' => "(.*)", '?' => "(.)", _ => Regex.Escape(c.ToString()) });
                return new Regex(pattern.Append('$').ToString(), options | RegexOptions.Singleline, timeout);
            case RenameMode.Replace:
                // Nothing to find matches nothing.
                return new Regex(rule.Old.Length == 0 ? "(?!)" : Regex.Escape(rule.Old), options, timeout);
            default:
                try { return new Regex(rule.Old.Length == 0 ? "(?!)" : rule.Old, options, timeout); }
                catch (ArgumentException e) { throw new ArgumentException("That regular expression doesn't work: " + e.Message, e); }
        }
    }

    // Each * and ? in the new name takes the next piece the old pattern picked up.
    private static string Fill(Match match, string replacement)
    {
        var text = new StringBuilder();
        var next = 1;
        foreach (var c in replacement)
        {
            if (c is '*' or '?') text.Append(next < match.Groups.Count ? match.Groups[next++].Value : "");
            else text.Append(c);
        }
        return text.ToString();
    }

    private static (string Stem, string Extension) Split(string name, bool whole)
    {
        if (whole) return (name, "");
        var extension = System.IO.Path.GetExtension(name);
        // ".gitignore" is all name.
        return extension.Length == 0 || extension.Length == name.Length ? (name, "") : (name[..^extension.Length], extension);
    }

    private static string Tokens(string text, RenameSource item, int number, bool regex)
    {
        var name = System.IO.Path.GetFileName(item.Path);
        var (stem, extension) = Split(name, item.IsFolder);
        return TokenPattern.Replace(text, m =>
        {
            var token = m.Groups[1].Value.ToLowerInvariant();
            var value = token switch
            {
                "name" => stem,
                "ext" => extension.TrimStart('.'),
                "date" => item.Modified?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                "time" => item.Modified?.ToString("HH-mm-ss", CultureInfo.InvariantCulture) ?? "",
                "folder" => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(item.Path)?.TrimEnd('\\') ?? ""),
                _ => number.ToString("D" + token.Length, CultureInfo.InvariantCulture),
            };
            return regex ? value.Replace("$", "$$") : value;
        });
    }

    private static string ChangeCase(string text, RenameCase change) => change switch
    {
        RenameCase.Lower => text.ToLower(CultureInfo.CurrentCulture),
        RenameCase.Upper => text.ToUpper(CultureInfo.CurrentCulture),
        RenameCase.Title => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text.ToLower(CultureInfo.CurrentCulture)),
        RenameCase.Sentence => text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..].ToLower(CultureInfo.CurrentCulture),
        _ => text,
    };

    // Two items can't end up with one name, and a new name can't land on something that stays.
    // A plan that can't go keeps its old name, which can block another, so this goes round until nothing changes.
    private static IReadOnlyList<RenamePlan> Clashes(List<RenamePlan> plans, Func<string, bool> exists)
    {
        for (var changed = true; changed;)
        {
            changed = false;
            var finals = plans.GroupBy(p => p.Changes ? p.Target : p.Source.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            var leaving = new HashSet<string>(plans.Where(p => p.Changes && !PathRules.AreEqual(p.Target, p.Source.Path)).Select(p => p.Source.Path),
                StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < plans.Count; i++)
            {
                var plan = plans[i];
                if (!plan.Changes) continue;
                string? problem = null;
                if (finals[plan.Target] > 1) problem = $"Another item would also be called {plan.NewName}.";
                else if (!PathRules.AreEqual(plan.Target, plan.Source.Path) && !leaving.Contains(plan.Target) && exists(plan.Target))
                    problem = $"There is already something called {plan.NewName} here.";
                if (problem == null) continue;
                plans[i] = plan with { Problem = problem };
                changed = true;
            }
        }
        return plans;
    }
}
