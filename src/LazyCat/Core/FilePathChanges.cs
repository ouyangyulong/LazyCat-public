namespace LazyCat.Core;

public static class FilePathChanges
{
    public static string? Rewrite(string path, string before, string? after, bool directory)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(path, before, comparison)) return after;
        var prefix = Path.TrimEndingDirectorySeparator(before) + Path.DirectorySeparatorChar;
        if (directory && path.StartsWith(prefix, comparison)) return after is null ? null : Path.Combine(after, path[prefix.Length..]);
        return path;
    }
    public static ContentLocation? Rewrite(ContentLocation? location, string before, string? after, bool directory)
    {
        if (location is null) return null;
        var path = Rewrite(location.FilePath, before, after, directory);
        return path is null ? null : location with { FilePath = path };
    }
}
