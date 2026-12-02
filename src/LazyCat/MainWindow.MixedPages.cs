using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private readonly SemaphoreSlim mixedMoveSlot = new(1);
    private CancellationTokenSource mixedNavigationCancellation = new();
    private bool displayedSideLeaf;
    private bool displayedDoublePage;
    private int mixedGroupDirection = 1;
    private int pendingMixedMoves;

    private void CancelMixedNavigation()
    {
        mixedNavigationCancellation.Cancel();
        mixedNavigationCancellation.Dispose();
        mixedNavigationCancellation = new();
    }

    private sealed class MixedPageReads : IDisposable
    {
        public Dictionary<int, PageBitmapLease> Pages { get; } = new();
        public PageBitmapLease? Take(int index) => Pages.Remove(index, out var page) ? page : null;
        public void Dispose() { foreach (var page in Pages.Values) page.Dispose(); Pages.Clear(); }
    }

    private Task<PageBitmapLease> ReadCachedPageAsync(ContentLocation location, PageDecodeSize size, CancellationToken token) =>
        pageTurnAnimationEnabled ? pageCache!.ReadAsync(location, size, token)
            : Task.Run(() => pageCache!.ReadAsync(location, size, token), token);

    private async Task ResolveMixedGroupAsync(int index, int direction, PageDecodeSize size,
        CancellationToken token, MixedPageReads? reads = null)
    {
        if (!reading.DoublePage || reading.MixedLayout is not { } layout) return;
        var pages = reading.Pages;
        await layout.ResolveAsync(index, direction, async (page, cancellation) =>
        {
            var location = pages[page].Location;
            if (location.IsLocal && FileFormats.IsMedia(pages[page].Name)) return ReadingPageKind.Placeholder;
            PageBitmapLease loaded;
            try
            {
                loaded = pageCache is null ? PageBitmapLease.Own(await decoder.DecodeAsync(location, cancellation, size))
                    : await ReadCachedPageAsync(location, size, cancellation);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            { loaded = PageBitmapLease.Own(await FilePlaceholderPages.FromFailureAsync(location, ex, cancellation)); }
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var kind = MixedReadingLayout.Classify(DecodedPageInfo.Size(loaded.Bitmap), FilePlaceholderPages.IsPlaceholder(loaded.Bitmap));
                if (reads is not null) { reads.Pages.Add(page, loaded); loaded = null!; }
                return kind;
            }
            finally { loaded?.Dispose(); }
        }, token);
    }

    private async Task MoveMixedAsync(int direction)
    {
        var version = reading.SequenceVersion;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(mixedNavigationCancellation.Token, windowCancellation.Token);
        var token = cancellation.Token;
        var entered = false;
        pendingMixedMoves++;
        try
        {
            await mixedMoveSlot.WaitAsync(token);
            entered = true;
            if (version != reading.SequenceVersion || !ImageViewer.IsVisible) return;
            var layout = reading.MixedLayout;
            // Resolve only the current group before crossing its boundary. Every input
            // remains one move; concurrent inputs cannot skip an unclassified partner.
            if (layout?.IsResolved(reading.Index) != true)
                await ResolveMixedGroupAsync(reading.Index, mixedGroupDirection, GetPageDecodeSize(), token);
            if (token.IsCancellationRequested || version != reading.SequenceVersion || layout != reading.MixedLayout || !ImageViewer.IsVisible) return;
            if (reading.MoveSpread(direction)) QueuePageTurn(direction);
        }
        catch (OperationCanceledException) { }
        finally { pendingMixedMoves--; if (entered) mixedMoveSlot.Release(); }
    }
}
