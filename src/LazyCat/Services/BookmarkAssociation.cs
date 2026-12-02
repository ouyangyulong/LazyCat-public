using LazyCat.Core;

namespace LazyCat.Services;

internal sealed record PdfAssociationDetails(string OldPath, string NewPath, int PageCount, int BookmarkCount);

internal static class BookmarkAssociation
{
    internal static async Task<bool> AssociateAsync(EpubBookmarksStore store, string oldPath, string newPath, CancellationToken token)
    {
        RequireFormat(newPath, FileFamily.Ebook, "电子书");
        var bookmarks = await ReadMissingBookAsync(store, oldPath, token).ConfigureAwait(false);
        using var document = await EpubDocument.OpenAsync(newPath, token).ConfigureAwait(false);
        var source = new SourceVersion(true, document.SourceLength, document.SourceModifiedUtc);
        if (!await document.VerifyBookmarkPositionsAsync(bookmarks.Select(bookmark => bookmark.Anchor.Position), token).ConfigureAwait(false))
            throw new InvalidDataException("无法确认所选文件是原来的书，或有书签位置无法验证。");

        await CommitAsync(store, oldPath, newPath, bookmarks, source,
            bookmark => bookmark with { Anchor = bookmark.Anchor with { Source = source } }, token).ConfigureAwait(false);
        return true;
    }

    internal static async Task<bool> AssociateAsync(TextBookmarksStore store, string oldPath, string newPath, CancellationToken token)
    {
        RequireFormat(newPath, FileFamily.Text, "TXT");
        var bookmarks = await ReadMissingBookAsync(store, oldPath, token).ConfigureAwait(false);
        var source = SourceVersion.Capture(newPath);
        var verified = new Dictionary<Guid, TextBookmarkAnchor>();
        foreach (var encoding in bookmarks.GroupBy(bookmark => bookmark.Anchor.CodePage))
        {
            using var document = await TextDocument.OpenInEncodingAsync(newPath, encoding.Key, token).ConfigureAwait(false);
            if (document.Version != source) throw new IOException("所选文件在核对期间已变化，请重试。");
            foreach (var bookmark in encoding)
            {
                var anchor = await document.MatchBookmarkAtSavedOffsetAsync(bookmark.Anchor, token).ConfigureAwait(false);
                if (anchor is null) throw new InvalidDataException("所选 TXT 的原文与书签不符，请选择原文件。");
                verified.Add(bookmark.Id, anchor);
            }
        }
        await CommitAsync(store, oldPath, newPath, bookmarks, source,
            bookmark => bookmark with { Anchor = verified[bookmark.Id] }, token).ConfigureAwait(false);
        return true;
    }

    internal static async Task<bool> AssociateAsync(PdfBookmarksStore store, string oldPath, string newPath,
        Func<string, CancellationToken, Task<OfficeDocumentPages?>> open,
        Func<PdfAssociationDetails, CancellationToken, Task<bool>> confirm, CancellationToken token)
    {
        RequireFormat(newPath, FileFamily.Pdf, "PDF");
        var bookmarks = await ReadMissingBookAsync(store, oldPath, token);
        var source = SourceVersion.Capture(newPath);
        if (!source.Exists || bookmarks.Any(bookmark => bookmark.Anchor.Source.Length != source.Length))
            throw new InvalidDataException("所选 PDF 的文件大小与原记录不符，请选择原文件。");

        int count;
        await using (var document = await open(newPath, token))
        {
            if (document is null) return false;
            count = document.OriginalPageCount;
            if (bookmarks.Any(bookmark => bookmark.Anchor.PageCount > 0 && bookmark.Anchor.PageCount != count))
                throw new InvalidDataException("所选 PDF 的总页数与原记录不符。");
            foreach (var page in bookmarks.Select(bookmark => bookmark.Anchor.PageIndex).Distinct())
            {
                token.ThrowIfCancellationRequested();
                if (!await document.VerifyOriginalPageAsync(page, token))
                    throw new InvalidDataException($"所选 PDF 的第 {page + 1} 页无法对应原书签。");
            }
        }
        if (SourceVersion.Capture(newPath) != source) throw new IOException("所选文件在核对期间已变化，请重试。");
        if (!await confirm(new(oldPath, newPath, count, bookmarks.Count), token)) return false;
        await CommitAsync(store, oldPath, newPath, bookmarks, source,
            bookmark => bookmark with { Anchor = bookmark.Anchor with { Source = source, PageCount = count } }, token);
        return true;
    }

    private static void RequireFormat(string path, FileFamily expected, string label)
    {
        if (FileFormats.Classify(path) != expected) throw new InvalidDataException($"请选择原来的{label}文件。");
    }

    private static async Task<IReadOnlyList<TBookmark>> ReadMissingBookAsync<TBookmark,TAnchor>(
        ReadingBookmarksStore<TBookmark,TAnchor> store, string path, CancellationToken token)
        where TBookmark : ReadingBookmark<TAnchor>
    {
        if (await Task.Run(() => BookmarkBookLocation.Probe(path, token), token).ConfigureAwait(false) != ReadingTargetStatus.Invalid)
            throw new IOException("原路径已恢复或暂时无法确认，请重新检查。");

        var bookmarks = await store.ReadAsync(path, token).ConfigureAwait(false);
        if (bookmarks.Count == 0) throw new IOException("原书签记录已变化，请重新打开书签管理。");
        return bookmarks;
    }

    private static async Task CommitAsync<TBookmark,TAnchor>(ReadingBookmarksStore<TBookmark,TAnchor> store,
        string oldPath, string newPath, IReadOnlyList<TBookmark> verified, SourceVersion source,
        Func<TBookmark,TBookmark> associate, CancellationToken token) where TBookmark : ReadingBookmark<TAnchor>
    {
        if (!await store.AssociateBookAsync(oldPath, newPath, verified,
            () => BookmarkBookLocation.Probe(oldPath, token) == ReadingTargetStatus.Invalid && SourceVersion.Capture(newPath) == source,
            associate, token).ConfigureAwait(false))
            throw new IOException("书籍或书签记录在核对期间已变化，请重试。");
    }
}
