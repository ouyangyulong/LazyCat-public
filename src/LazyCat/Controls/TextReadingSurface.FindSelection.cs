using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class TextReadingSurface
{
    private static readonly IBrush findSelectionBrush = new SolidColorBrush(Color.Parse("#8657A9F5"));
    private static readonly Cursor findTextCursor = new(StandardCursorType.Ibeam);
    private readonly LatestOperationScope findPageWork = new();
    private readonly LatestOperationScope findCopyWork = new();
    private (long Position, int Direction)? findSelectionTarget;
    internal bool TextSelectionActive { get; private set; }
    private (TextPageLayout Layout, bool Continuous, bool Wide, bool Indexed)? findSelectionLayout;
    private (long Start, long End)? findSelectableBytes;
    private (long Anchor, long Caret)? findSelection;
    private IPointer? findPointer;
    private Point findPress;
    private bool findDragStarted;
    private Point? findPointerInWindow;
    internal Func<bool>? FindSelectionInputAllowed { get; set; }
    internal event Action<Point>? FindTextClicked;

    private void InitializeFindSelection()
    {
        ViewChanged += () =>
        {
            if (TextSelectionActive) FollowTextSelection();
            else PrepareFindPages();
            if (!IsLoading && SelectedFindBytes() is { } selected && !FindSelectionOnScreen(selected)) ClearFindDrag();
            RefreshFindCursor();
        };
        PointerEntered += (_, e) => UpdateFindPointer(e);
        PointerMoved += (_, e) =>
        {
            UpdateFindPointer(e);
            if (!ReferenceEquals(e.Pointer, findPointer)) return;
            UpdateFindDrag(e.GetPosition(this));
            e.Handled = true;
        };
        PointerExited += (_, _) => { findPointerInWindow = null; RefreshFindCursor(); };
        PointerReleased += (_, e) =>
        {
            if (!ReferenceEquals(e.Pointer, findPointer) || e.InitialPressMouseButton != MouseButton.Left) return;
            UpdateFindPointer(e);
            var point = e.GetPosition(this);
            UpdateFindDrag(point);
            var click = !findDragStarted && CanHitFindText && e.KeyModifiers == KeyModifiers.None && new Rect(Bounds.Size).Contains(point);
            ReleaseFindPointer();
            e.Handled = true;
            if (click)
            {
                findSelection = null;
                FindTextClicked?.Invoke(point);
            }
        };
        PointerCaptureLost += (_, e) =>
        {
            if (ReferenceEquals(e.Pointer, findPointer)) ReleaseFindPointer();
        };
    }

    internal void EnableFindSelection(long position, int direction)
    {
        if (TextSelectionActive) return;
        ClearFindSelection();
        findSelectionTarget = (position, direction);
        PrepareFindPages();
    }

    internal void ClearFindSelection()
    {
        TextSelectionActive = false;
        findSelectionTarget = null;
        findSelectionLayout = null;
        findSelectableBytes = null;
        findPageWork.Cancel();
        ClearFindDrag();
        RefreshFindCursor();
    }

    internal void SetTextSelection(bool enabled)
    {
        ClearFindSelection();
        TextSelectionActive = enabled;
        if (enabled) FollowTextSelection();
    }

    private void FollowTextSelection()
    {
        if (!HasReadablePage || IsLoading) return;
        var index = ValidPageIndex is { Count: > 0 } ready ? ready : null;
        var position = VisibleSourceRange?.Start ?? Position;
        // Continuous reading can move by a few characters while retaining the same pages.
        var anchor = index is not null ? index.Start(index.PageAt(position)) : position;
        if (findSelectionTarget?.Position != anchor) findSelectionLayout = null;
        var direction = findSelectionTarget is { } previous
            ? anchor == previous.Position ? previous.Direction : Math.Sign(anchor - previous.Position) : 1;
        findSelectionTarget = (anchor, direction);
        PrepareFindPages();
    }

    private void ClearFindDrag()
    {
        ReleaseFindPointer();
        findCopyWork.Cancel();
        findSelection = null;
        InvalidateVisual();
    }

    private void PrepareFindPages()
    {
        if (findSelectionTarget is not { } target || Document is not { } document || sourceInvalid) return;
        var spec = Continuous ? ScrollGeometry with { Height = ScrollHeight } : PageSpec;
        var index = ValidPageIndex is { Count: > 0 } ready ? ready : null;
        var layout = (spec, Continuous, DoublePage, index is not null);
        if (findSelectionLayout == layout || !HasReadablePage || IsLoading) return;
        findSelectionLayout = layout;
        findPageWork.Cancel();
        ClearFindDrag();
        findSelectableBytes = null;

        if (index is not null)
        {
            var first = index.PageAt(target.Position);
            if (DoublePage) first -= first % 2;
            var last = DoublePage ? Math.Min(first + 1, index.Count - 1) : first;
            var pages = ReadingPrefetchWindow.Select(index.Count, first, last, target.Direction);
            var next = pages.Max() + 1;
            SetFindPageRange(index.Start(pages.Min()), next < index.Count ? index.Start(next) : document.Length);
            return;
        }

        (long Start, long End)? current = VisibleSourceRange is { } visible
            && target.Position >= visible.Start && target.Position < visible.End ? visible : null;
        if (current is { } shown) SetFindPageRange(shown.Start, shown.End);
        var count = current is not null && pagedSpread?.Right is not null ? 2 : 1;
        _ = PrepareNearbyFindPagesAsync(document, target, spec, current, count, findPageWork.Begin());
    }

    private async Task PrepareNearbyFindPagesAsync(TextDocument document, (long Position, int Direction) target,
        TextPageLayout spec, (long Start, long End)? current, int count, LatestOperationScope.Operation operation)
    {
        var token = operation.Token;
        try
        {
            using var urgency = ContentWorkScheduler.Use(ContentWorkPriority.Background);
            if (current is null)
            {
                var page = await ForwardPage(document, target.Position, token, spec);
                using (page.Owner) current = (page.Start, page.End);
            }
            findPageWork.ThrowIfNotCurrent(operation);
            var (start, end) = current.Value;
            const int center = ReadingPrefetchWindow.MaximumPages;
            var last = center + count - 1;
            var pages = ReadingPrefetchWindow.Select(2 * center + count, center, last, target.Direction);
            foreach (var page in pages)
            {
                if (ResourceBudget.Shared.UnderPressure) break;
                if (page < center && start > document.PreambleBytes)
                {
                    using var preceding = await BackwardSpread(document, start, token, spec, doublePage: false);
                    start = preceding.Left.Start;
                }
                else if (page > last && end < document.Length)
                {
                    var following = await ForwardPage(document, end, token, spec);
                    using (following.Owner) end = following.End;
                }
                findPageWork.ThrowIfNotCurrent(operation);
                SetFindPageRange(start, end);
            }
        }
        catch (OperationCanceledException) { }
        catch (ContentSourceChangedException) when (findPageWork.CanPublish(operation))
        { InvalidateTextSource(); ClearFindSelection(); }
        catch (Exception error)
        { System.Diagnostics.Trace.WriteLine("TXT search page preparation: " + error.Message); }
        finally { findPageWork.Complete(operation); }
    }

    private void SetFindPageRange(long start, long end)
    {
        findSelectableBytes = (start, end);
        RefreshFindCursor();
    }

    internal void RefreshFindCursor()
    {
        var point = CanHitFindText && findPointerInWindow is { } position ? TopLevel.GetTopLevel(this)?.TranslatePoint(position, this) : null;
        Cursor = point is { } local && FindTextAt(local) is not null ? findTextCursor : null;
    }

    private void UpdateFindPointer(PointerEventArgs e)
    {
        // Resizing moves the centered paper within the window.
        findPointerInWindow = TopLevel.GetTopLevel(this) is { } root ? e.GetPosition(root) : null;
        RefreshFindCursor();
    }

    private bool CanHitFindText => findSelectableBytes is not null && !sourceInvalid && !IsLoading
        && (FindSelectionInputAllowed?.Invoke() ?? true);

    internal bool TryBeginFindSelection(PointerPressedEventArgs e)
    {
        UpdateFindPointer(e);
        var point = e.GetPosition(this);
        if (!BeginFindSelection(point)) return false;
        Focus();
        findPointer = e.Pointer;
        findPress = point;
        e.Pointer.Capture(this);
        RefreshFindCursor();
        return true;
    }

    private bool BeginFindSelection(Point point)
    {
        if (findSelection is not null || findPointer is not null) ClearFindDrag();
        if (FindTextAt(point) is not { } start) return false;
        findSelection = (start, start);
        return true;
    }

    private void UpdateFindDrag(Point point)
    {
        const double dragThreshold = 4;
        var movement = point - findPress;
        findDragStarted |= Math.Abs(movement.X) > dragThreshold || Math.Abs(movement.Y) > dragThreshold;
        if (!findDragStarted || findSelection is not { } selection || FindTextAt(point) is not { } end || selection.Caret == end) return;
        findCopyWork.Cancel();
        findSelection = (selection.Anchor, end);
        InvalidateVisual();
    }

    private void ReleaseFindPointer()
    {
        var pointer = findPointer;
        findPointer = null;
        findDragStarted = false;
        if (pointer?.Captured == this) pointer.Capture(null);
        RefreshFindCursor();
    }

    private long? FindTextAt(Point point)
    {
        if (!CanHitFindText || findSelectableBytes is not { } bounds || !new Rect(Bounds.Size).Contains(point)) return null;
        if (Continuous)
        {
            if (scrollWindow is not { } window || scrollLayout?.Value is not { } layout
                || !new Rect(MarginSize, MarginSize, PageWidth, ScrollHeight).Contains(point)) return null;
            return Horizontal(window, layout.TextLines, 0, layout.TextLines.Count, MarginSize, MarginSize - scrollTop, 0, window.Text.Length);
        }

        if (pagedSpread is not { } spread) return null;
        if (!ScrollPages) return InSpread(spread, default);
        foreach (var (candidate, offset) in VisiblePageStrip())
            if (InSpread(candidate, offset) is { } hit) return hit;
        return null;

        long? InSpread(Spread candidate, Vector offset)
        {
            var firstOnRight = FirstOnRight(candidate.Left.Owner.Geometry.Vertical);
            return InPage(candidate.Left, (firstOnRight ? RightPaper : LeftPaper).Translate(offset))
                ?? (candidate.Right is { } right ? InPage(right, (firstOnRight ? LeftPaper : RightPaper).Translate(offset)) : null);
        }

        long? InPage(Page page, Rect paper)
        {
            var area = paper.Deflate(MarginSize);
            if (!area.Contains(point) || page.Start >= bounds.End || page.End <= bounds.Start) return null;
            var window = page.Owner.Window;
            if (page.Owner.Vertical is { } vertical)
            {
                foreach (var (cell, box) in vertical.Cells(page.First, page.Count, area))
                    if (box.Contains(point)) return SelectableCaret(window, cell.Start, cell.Start + cell.Length,
                        point.Y >= box.Center.Y ? cell.Start + cell.Length : cell.Start);
                return null;
            }
            return Horizontal(window, page.Owner.Layout.TextLines, page.First, page.Count, area.Left, area.Top, page.Begin, page.Finish);
        }

        long? Horizontal(TextWindow window, IReadOnlyList<TextLine> lines, int first, int count,
            double x, double y, int begin, int finish)
        {
            for (var i = first; i < first + count; i++)
            {
                var line = lines[i];
                var bottom = y + line.Height;
                if (point.Y >= y && point.Y < bottom)
                {
                    var lineStart = Math.Max(begin, line.FirstTextSourceIndex);
                    var lineEnd = Math.Min(finish, line.FirstTextSourceIndex + line.Length - line.NewLineLength);
                    if (lineEnd <= lineStart) return null;
                    var hit = line.GetCharacterHitFromDistance(point.X - x);
                    return SelectableCaret(window, lineStart, lineEnd, hit.FirstCharacterIndex + hit.TrailingLength);
                }
                y = bottom;
            }
            return null;
        }

        long? SelectableCaret(TextWindow window, int first, int last, int caret)
        {
            var start = Math.Max(window.ByteAt(first), bounds.Start);
            var end = Math.Min(window.ByteAt(last), bounds.End);
            return start < end ? Math.Clamp(window.ByteAt(caret), start, end) : null;
        }
    }

    private (int Start, int Length) SelectionIn(TextWindow window)
    {
        if (SelectedFindBytes() is not { } selected || selected.Start >= window.ByteAt(window.Text.Length)
            || selected.End <= window.StartByte) return default;
        var start = window.CharacterAt(selected.Start);
        return (start, window.CharacterAt(selected.End) - start);
    }

    private (long Start, long End)? SelectedFindBytes() => findSelection is { } selection && selection.Anchor != selection.Caret
        ? (Math.Min(selection.Anchor, selection.Caret), Math.Max(selection.Anchor, selection.Caret)) : null;

    private bool FindSelectionOnScreen((long Start, long End) selection) => ScrollPages
        ? VisiblePageStrip().Any(page => page.Spread.Left.Start < selection.End && page.Spread.End > selection.Start)
        : VisibleSourceRange is { } visible && visible.Start < selection.End && visible.End > selection.Start;

    internal bool CanCopyFindSelection => CanHitFindText && SelectedFindBytes() is { } selection && FindSelectionOnScreen(selection);

    internal bool TryCopyFindSelection()
    {
        if (!CanHitFindText || SelectedFindBytes() is not { } selection || !FindSelectionOnScreen(selection) || Document is not { } document
            || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
        _ = CopyFindSelectionAsync(document, selection, clipboard, findCopyWork.Begin());
        return true;
    }

    private async Task CopyFindSelectionAsync(TextDocument document, (long Start, long End) selection,
        Avalonia.Input.Platform.IClipboard clipboard, LatestOperationScope.Operation operation)
    {
        try
        {
            var result = await ReadSelectedFindTextAsync(document, selection, operation.Token);
            findCopyWork.ThrowIfNotCurrent(operation);
            await clipboard.SetTextAsync(result);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (findCopyWork.CanPublish(operation)) { Notice?.Invoke("无法复制所选文字：" + error.Message); }
        catch (Exception) when (!findCopyWork.CanPublish(operation)) { }
        finally { findCopyWork.Complete(operation); }
    }

    private static async Task<string> ReadSelectedFindTextAsync(TextDocument document, (long Start, long End) selection,
        CancellationToken token)
    {
        var result = new StringBuilder();
        for (var position = selection.Start; position < selection.End;)
        {
            var window = await document.ReadPageWindowAsync(position, 8192, false, token);
            var end = window.CharacterAt(selection.End);
            var next = window.ByteAt(end);
            if (next <= position) throw new InvalidDataException("所选文字已无法定位。");
            result.Append(window.Text.AsSpan(0, end));
            position = next;
        }
        return result.ToString();
    }
}
