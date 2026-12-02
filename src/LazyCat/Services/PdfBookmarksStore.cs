using LazyCat.Core;

namespace LazyCat.Services;

// PDF anchors refer to physical source pages, independent of spread layout or zoom.
public sealed record PdfBookmarkAnchor(int PageIndex, SourceVersion Source, int PageCount = 0)
{
    public double? PercentAt(int fallbackCount = 0)
    {
        var count = PageCount > 0 ? PageCount : fallbackCount;
        return PageIndex >= 0 && PageIndex < count ? PageIndex * 100d / count : null;
    }
}
public sealed record PdfBookmark(Guid Id, string Name, PdfBookmarkAnchor Anchor, DateTimeOffset CreatedAt, bool? CustomName = null)
    : ReadingBookmark<PdfBookmarkAnchor>(Id, Name, Anchor, CreatedAt, CustomName);

public sealed class PdfBookmarksStore(string? path) : ReadingBookmarksStore<PdfBookmark, PdfBookmarkAnchor>(path,
    a => new(Guid.NewGuid(), $"第 {a.PageIndex + 1} 页", a, DateTimeOffset.UtcNow, false),
    (a, b) => a.PageIndex == b.PageIndex && a.Source == b.Source,
    b => b.Anchor is { PageIndex: >= 0, Source.Exists: true },
    b => b, (b, name) => b with { Name = name, CustomName = true },
    (b, a) => b with { Anchor = a.PageCount == 0 && a.Source == b.Anchor.Source ? a with { PageCount = b.Anchor.PageCount } : a })
{
    private const string FileName = "pdf-bookmarks.json";
    public static PdfBookmarksStore ForCurrentUser() => new(Path.Combine(ReadingBookmarkStorage.DirectoryPath, FileName))
        { LegacyPath = ReadingBookmarkStorage.LegacyFilePath(FileName), PreviousPath = ReadingBookmarkStorage.PreviousFilePath(FileName) };
}
