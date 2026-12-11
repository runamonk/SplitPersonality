namespace SplitPersonality.Core;

public static class PathRules
{
    private static readonly StringComparison Comparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static StringComparer Comparer { get; } = StringComparer.FromComparison(Comparison);

    public static bool AreEqual(string? left, string? right) => Comparer.Equals(left, right);

    // Callers normalize paths first.
    public static bool IsSameOrDescendant(string? path, string directory)
    {
        if (path == null) return false;
        var prefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        return AreEqual(path, directory) || path.StartsWith(prefix, Comparison);
    }

    // "\\server" on its own: no share yet, so Windows has no folder there; the panel lists its shares.
    public static bool IsServer(string path)
    {
        var trimmed = path.Trim().Trim('"').TrimEnd('\\', '/');
        return trimmed.Length > 2 && trimmed.StartsWith(@"\\", StringComparison.Ordinal) && trimmed[2] is not ('?' or '.') && trimmed.IndexOfAny(['\\', '/'], 2) < 0;
    }

    // Full path without a trailing separator, except on a drive root ("C:\").
    public static string Normalize(string path)
    {
        if (IsServer(path)) return path.Trim().Trim('"').TrimEnd('\\', '/');
        path = path.Trim().Trim('"');
        // "C:" alone means Windows' current folder on C, which is wherever SP was started; people mean the drive.
        if (path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0]) && (path.Length == 2 || path[2] is not ('\\' or '/')))
            path = path[..2] + "\\" + path[2..];
        var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(KnownFolders.Resolve(path)));
        return Path.GetPathRoot(full) == full ? full : Path.TrimEndingDirectorySeparator(full);
    }

    // "name (2).txt", "name (3).txt"… until one is free.
    public static string FreeName(string folder, string name, Func<string, bool>? exists = null)
    {
        exists ??= p => File.Exists(p) || Directory.Exists(p);
        var candidate = Path.Combine(folder, name);
        if (!exists(candidate)) return candidate;
        var isFolder = Directory.Exists(candidate);
        var stem = isFolder ? name : Path.GetFileNameWithoutExtension(name);
        var extension = isFolder ? "" : Path.GetExtension(name);
        for (var n = 2; ; n++)
        {
            candidate = Path.Combine(folder, $"{stem} ({n}){extension}");
            if (!exists(candidate)) return candidate;
        }
    }
}
