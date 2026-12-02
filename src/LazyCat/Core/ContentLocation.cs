namespace LazyCat.Core;

// Archive members have a separate path: never pass them to local filesystem APIs.
public sealed record ContentLocation(string FilePath, string? MemberPath = null)
{
    // Document pages keep the original file identity; they are never temporary files.
    public int? DocumentPageIndex { get; init; }
    public bool IsLocal => MemberPath is null;
    public string DisplayPath => IsLocal ? FilePath : $"{FilePath} › {(MemberPath!.Length == 0 ? "/" : MemberPath)}";
    public static ContentLocation Local(string path) => new(System.IO.Path.GetFullPath(path));
    public bool Matches(ContentLocation other) => FileOrdering.PathComparer.Equals(FilePath, other.FilePath)
        && StringComparer.Ordinal.Equals(MemberPath, other.MemberPath) && DocumentPageIndex == other.DocumentPageIndex;
}

public sealed record ContentItem(ContentLocation Location, string Name, bool IsDirectory, long? Size,
    DateTime? ModifiedUtc = null, bool IsPackage = false)
{
    internal string? FolderDisplayName { get; init; }
    public string DisplayName => FolderDisplayName ?? Name;
}

public sealed record ReadingPosition(ContentLocation Source, ContentLocation Page, int PageIndex,
    string? Chapter = null, string? TextAnchor = null);

public sealed record Bookmark(string Name, ReadingPosition Position);
