using Avalonia;
using Avalonia.Media;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class TextReadingSurface
{
    private static readonly IPen ScrollPaperEdge = new Pen(new SolidColorBrush(Color.Parse("#55777777")));
    private readonly LatestOperationScope pageScrollOperations = new();
    private Spread? precedingScrollSpread;
    private readonly List<Spread> followingScrollSpreads = [];
    private Task scrollWork = Task.CompletedTask;
    private Size scrollPaperSize;
    private double pageScrollOffset, pendingPageScroll;
    internal bool ScrollPages { get; private set; }
    internal bool ScrollHorizontally { get; private set; }
    internal bool PreferPageLeft { get; private set; }
    private bool ScrollLeft => ScrollHorizontally && (Appearance.Vertical || PreferPageLeft);
    internal double ScrollStride => (ScrollHorizontally ? scrollPaperSize.Width : LeftPaper.Height) + ReadingScrollWindow.PaperGap;

    internal void SetScrollPaperSize(Size size)
    {
        if (scrollPaperSize == size) return;
        scrollPaperSize = size;
        if (ScrollPages) QueuePagedReflow();
    }

    internal void SetScrollPages(bool enabled, bool horizontal, bool preferLeft)
    {
        if (ScrollPages == enabled && ScrollHorizontally == horizontal && PreferPageLeft == preferLeft) return;
        var keepOffset = ScrollPages && enabled && ScrollHorizontally == horizontal;
        ScrollPages = enabled;
        ScrollHorizontally = horizontal;
        PreferPageLeft = preferLeft;
        ResetPagedScroll(keepOffset);
        InvalidateVisual();
        if (enabled) StartPageScroll();
    }

    private void ResetPagedScroll(bool keepOffset = false)
    {
        pageScrollOperations.Cancel();
        precedingScrollSpread?.Dispose();
        precedingScrollSpread = null;
        foreach (var spread in followingScrollSpreads) spread.Dispose();
        followingScrollSpreads.Clear();
        if (!keepOffset) pageScrollOffset = 0;
        pendingPageScroll = 0;
        scrollWork = Task.CompletedTask;
    }

    internal Task ScrollPagedAsync(double pixels)
    {
        if (!ScrollPages || !double.IsFinite(pixels) || pixels == 0 || sourceInvalid || !SpreadMatchesLayout)
            return Task.CompletedTask;
        pendingPageScroll = Math.Clamp(pendingPageScroll + pixels, -8 * ScrollStride, 8 * ScrollStride);
        StartPageScroll();
        return scrollWork;
    }

    private void StartPageScroll()
    {
        if (ScrollPages && scrollWork.IsCompleted && Document is { } document && SpreadMatchesLayout && !sourceInvalid)
            scrollWork = UpdatePageStripAsync(document);
    }

    private async Task UpdatePageStripAsync(TextDocument document)
    {
        var operation = pageScrollOperations.Begin();
        // Publish the work task before loading or raising ViewChanged.
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(static () => { }, Avalonia.Threading.DispatcherPriority.Background);
        try
        {
            while (pageScrollOperations.CanPublish(operation) && SpreadMatchesLayout && pagedSpread is { } spread)
            {
                var stride = ScrollStride;
                var target = pageScrollOffset + pendingPageScroll;
                var hasNext = spread.End < document.Length;
                var hasPrevious = spread.Left.Start > document.PreambleBytes;
                if (target >= stride && hasNext && followingScrollSpreads.Count > 0)
                {
                    var next = followingScrollSpreads[0];
                    followingScrollSpreads.RemoveAt(0);
                    precedingScrollSpread?.Dispose();
                    precedingScrollSpread = spread;
                    pageScrollOffset = 0;
                    pendingPageScroll = target - stride;
                    PublishSpread(next, document, scroll: true);
                    continue;
                }
                if (target < 0 && hasPrevious && precedingScrollSpread is { } previous)
                {
                    if (DoublePage && followingScrollSpreads.Count > 0)
                    {
                        followingScrollSpreads[0].Dispose();
                        followingScrollSpreads.Clear();
                    }
                    followingScrollSpreads.Insert(0, spread);
                    precedingScrollSpread = null;
                    pageScrollOffset = stride;
                    pendingPageScroll = target;
                    PublishSpread(previous, document, scroll: true);
                    continue;
                }

                pageScrollOffset = hasNext ? Math.Clamp(target, 0, stride) : 0;
                pendingPageScroll = target >= stride && hasNext || target < 0 && hasPrevious ? target - pageScrollOffset : 0;
                RefreshFindCursor();
                InvalidateVisual();
                var loadPrevious = hasPrevious && precedingScrollSpread is null && (target < 0 || !hasNext || followingScrollSpreads.Count > 0);
                var end = followingScrollSpreads.Count > 0 ? followingScrollSpreads[^1].End : spread.End;
                var total = 1 + followingScrollSpreads.Count + (precedingScrollSpread is null ? 0 : 1);
                if (total >= ReadingPrefetchWindow.MaximumPages / (DoublePage ? 2 : 1) || ResourceBudget.Shared.UnderPressure)
                {
                    if (pendingPageScroll == 0) break;
                    if (loadPrevious && followingScrollSpreads.Count > 0)
                    {
                        followingScrollSpreads[^1].Dispose();
                        followingScrollSpreads.RemoveAt(followingScrollSpreads.Count - 1);
                    }
                    else if (!loadPrevious && precedingScrollSpread is { } spare) { spare.Dispose(); precedingScrollSpread = null; }
                    else if (total > 1) break;
                }
                if (!loadPrevious && (end >= document.Length || DoublePage && followingScrollSpreads.Count > 0)) break;

                var token = operation.Token;
                var backwards = ValidPageIndex is { Count: > 0 } index
                    ? index.Start(Math.Max(0, index.PageAt(spread.Left.Start) - (DoublePage ? 2 : 1))) : (long?)null;
                var adjacent = loadPrevious
                    ? backwards is { } start ? await ForwardSpread(document, start, token) : await BackwardSpread(document, spread.Left.Start, token)
                    : await ForwardSpread(document, end, token);
                if (!pageScrollOperations.CanPublish(operation) || !SpreadMatchesLayout)
                {
                    adjacent.Dispose();
                    return;
                }
                if (loadPrevious) precedingScrollSpread = adjacent;
                else followingScrollSpreads.Add(adjacent);
                RefreshFindCursor();
                InvalidateVisual();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (pageScrollOperations.CanPublish(operation))
        {
            pendingPageScroll = 0;
            if (error is ContentSourceChangedException) InvalidateTextSource();
            Notice?.Invoke("相邻页加载失败：" + error.Message);
        }
        catch (Exception) when (!pageScrollOperations.CanPublish(operation)) { }
        finally { pageScrollOperations.Complete(operation); }
    }

    private void RenderPageStrip(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (resourceError is not null) { RenderPaged(context); return; }
        foreach (var (spread, offset) in VisiblePageStrip()) DrawSpread(context, spread, offset, true);
    }

    private IEnumerable<(Spread Spread, Vector Offset)> VisiblePageStrip()
    {
        var leading = ReadingScrollWindow.PaperGap - pageScrollOffset;
        var viewportLength = ScrollHorizontally ? Bounds.Width : Bounds.Height;
        if (pagedSpread is { } current) yield return (current, PaperOffset(leading));
        foreach (var next in followingScrollSpreads)
        {
            leading += ScrollStride;
            if (leading >= viewportLength) break;
            yield return (next, PaperOffset(leading));
        }
    }

    private Vector PaperOffset(double leading)
    {
        if (!ScrollHorizontally) return new(0, leading);
        var x = ScrollLeft ? Bounds.Width - scrollPaperSize.Width - leading : leading;
        return new(x, (Bounds.Height - LeftPaper.Height) / 2);
    }
}
