using LazyCat.Core;

namespace LazyCat.Services;

// The archive permit includes the prepared buffer's lifetime. Acquire it before
// Pixels so solid replay never blocks unrelated image decoding.
internal static class ArchiveReadGate
{
    public static ValueTask<IDisposable> EnterPreviewAsync(ContentItem item, bool bufferedReplay, CancellationToken token)
    {
        if (bufferedReplay) return EnterAsync(token, foreground: false);
        var large = item.Size >= PreviewWorkPolicy.LargeSourceBytes
            || item.Size is null && FileFormats.IsReadableArchive(item.Location.FilePath)
                && new FileInfo(item.Location.FilePath).Length >= PreviewWorkPolicy.LargeSourceBytes;
        return large ? EnterAsync(token, foreground: false)
            : ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.PreviewArchive, token, ContentWorkPriority.Visible);
    }
    public static ValueTask<IDisposable> EnterAsync(CancellationToken token, bool foreground) =>
        ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Archive, token,
            foreground ? ContentWorkPriority.Reading : ContentWorkPriority.Visible);
}
