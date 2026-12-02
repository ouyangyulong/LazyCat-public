using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class TextReadingSurface
{
    public bool Continuous { get; private set; }
    private ResourceLease<TextLayout>? scrollLayout;
    private TextWindow? scrollWindow;
    private TextPageLayout? scrollGeometry;
    private double scrollTop;
    private double queuedScroll;
    private long scrollVisibleEnd;

    internal (long Start, long End)? VisibleSourceRange => Continuous
        ? scrollWindow is null ? null : (Position, scrollVisibleEnd)
        : PageRanges is { } pages ? (pages.LeftStart, pages.RightEnd) : null;

    private double ScrollHeight => Math.Max(1, Bounds.Height - 2 * MarginSize);
    private double MaxScrollTop => Math.Max(0, (scrollLayout?.Value.Height ?? 0) - ScrollHeight);
    private TextPageLayout ScrollGeometry => PageSpec with { Height = 0, Vertical = false };

    private ResourceLease<TextLayout> CreateScrollLayout(TextWindow window, TextPageLayout geometry)
    {
        var range = PageHighlight(window);
        return ResourceLease<TextLayout>.Create(
            () => geometry.Create(window.Text, DarkPaper ? darkInk : Brushes.Black, range.Start, range.Length, 0),
            value => value.Dispose(), "text-scroll-layout", 4096L + window.Text.Length * 128L);
    }

    private void RebuildScrollHighlight()
    {
        if (scrollWindow is not { } window || scrollGeometry is not { } geometry) return;
        try
        {
            var next = CreateScrollLayout(window, geometry);
            scrollLayout?.Dispose();
            scrollLayout = next;
        }
        catch (ResourceLimitException error) { Notice?.Invoke(error.Message); }
    }

    internal bool SetContinuous(bool continuous)
    {
        if (Continuous == continuous) return false;
        Continuous = continuous;
        pagedReflows.Cancel();
        if (pageIndex is null) ClearPageNumbers();
        ClearPaged();
        ClearScrollWindow();
        return true;
    }

    internal Task RestoreReadingModeAsync() => NavigateAsync(Position, atTail);

    private void ClearScrollWindow()
    {
        scrollLayout?.Dispose();
        scrollLayout = null;
        scrollWindow = null;
        scrollGeometry = null;
        scrollTop = queuedScroll = 0;
        scrollVisibleEnd = 0;
    }

    private async Task LoadScrollWindowAsync(long position, bool tail, CancellationToken token, double offset = 0)
    {
        if (Document is not { } document) return;
        loading?.Cancel(); loading?.Dispose();
        loading = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = loading.Token;
        var version = ++request;
        var geometry = ScrollGeometry;
        isLoading = true;
        queuedScroll = 0;
        try
        {
            var window = await document.ReadWindowAsync(position, pending);
            if (pending.IsCancellationRequested || version != request || !Continuous || !ReferenceEquals(Document, document)) return;
            var next = CreateScrollLayout(window, geometry);
            var previousStart = scrollWindow?.StartByte;
            scrollLayout?.Dispose();
            scrollLayout = next;
            scrollWindow = window;
            scrollGeometry = geometry;
            var anchor = next.Value.HitTestTextPosition(window.AnchorCharacter).Y;
            var target = tail && window.AtEnd ? MaxScrollTop : anchor + offset;
            scrollTop = Math.Clamp(target, 0, MaxScrollTop);
            if ((target > scrollTop && !window.AtEnd || target < scrollTop && window.StartByte > document.PreambleBytes)
                && previousStart != window.StartByte && offset != 0)
                queuedScroll += target - scrollTop;
            resourceError = null;
            PublishScrollPosition();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (pending.IsCancellationRequested || version != request) return;
            resourceError = error.Message;
            if (error is ContentSourceChangedException) InvalidateTextSource();
            InvalidateVisual();
            Notice?.Invoke("无法读取 TXT：" + error.Message);
        }
        finally
        {
            if (version == request)
            {
                isLoading = false;
                var remaining = queuedScroll;
                queuedScroll = 0;
                if (!pending.IsCancellationRequested && remaining != 0) ScrollContinuous(remaining);
                ViewChanged?.Invoke();
            }
        }
    }

    private void PublishScrollPosition()
    {
        if (scrollLayout?.Value is not { } layout || scrollWindow is not { } window || Document is not { } document) return;
        var y = 0d;
        var foundTop = false;
        Position = window.StartByte;
        scrollVisibleEnd = Position;
        foreach (var line in layout.TextLines)
        {
            if (y >= scrollTop + ScrollHeight) break;
            if (!foundTop && y + line.Height > scrollTop)
            {
                Position = window.ByteAt(line.FirstTextSourceIndex);
                foundTop = true;
            }
            scrollVisibleEnd = window.ByteAt(line.FirstTextSourceIndex + line.Length);
            y += line.Height;
        }
        atTail = document.BodyLength > 0 && window.AtEnd && scrollTop >= MaxScrollTop - .5;
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    private void ScrollContinuous(double pixels)
    {
        if (!double.IsFinite(pixels) || pixels == 0) return;
        if (isLoading) { queuedScroll += pixels; return; }
        if (scrollLayout?.Value is not { } layout || scrollWindow is not { } window || Document is not { } document || sourceInvalid) return;

        var target = scrollTop + pixels;
        if (target < 0 && window.StartByte > document.PreambleBytes)
        {
            navigationTask = LoadScrollWindowAsync(window.StartByte, false, default, target);
            return;
        }
        if (target > MaxScrollTop && !window.AtEnd && layout.TextLines.LastOrDefault() is { } last)
        {
            var anchor = Math.Min(window.Text.Length, last.FirstTextSourceIndex);
            navigationTask = LoadScrollWindowAsync(window.ByteAt(anchor), false, default, target - layout.HitTestTextPosition(anchor).Y);
            return;
        }
        scrollTop = Math.Clamp(target, 0, MaxScrollTop);
        PublishScrollPosition();
    }

    private void RenderContinuous(DrawingContext context)
    {
        context.FillRectangle(CurrentPaperBrush, new Rect(Bounds.Size));
        if (scrollLayout?.Value is not { } layout || scrollWindow is not { } window) return;
        using var clip = context.PushClip(new Rect(MarginSize, MarginSize, PageWidth, ScrollHeight));
        var range = PageHighlight(window);
        var selection = SelectionIn(window);
        var y = MarginSize - scrollTop;
        foreach (TextLine line in layout.TextLines)
        {
            if (y >= Bounds.Height - MarginSize) break;
            if (y + line.Height > MarginSize) DrawSearchTextLine(context, line, new Point(MarginSize, y), range, selection);
            y += line.Height;
        }
    }
}
