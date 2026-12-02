using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private PageTextSelectionOverlay pageTextOverlay = null!;
    private readonly LatestWorkQueue pageTextPrepare = new();
    private PdfWorkerSession? pageTextWorker;
    private readonly Dictionary<int, ResourceLease<PdfPageText>> pageTextPages = [];
    private IReadOnlyList<int> pageTextScope = [];
    private IReadOnlyList<int> pageTextWindow = [];
    private SourceVersion pageTextSource;
    private int? preparingTextPage;
    private (int Page, int Offset)? pageSelectStart, pageSelectEnd;
    private IPointer? pageSelectPointer;
    private Point pageSelectOrigin;
    private bool pageSelectDragged;
    private bool reportedPageTextError;
    private Point? pageTextPointer;
    private static readonly Cursor pageTextCursor = new(StandardCursorType.Ibeam);
    private static readonly IBrush pageSelectionBrush = new SolidColorBrush(Color.Parse("#8657A9F5"));

    private void InitializePageTextSelection()
    {
        pageTextOverlay = new(DrawPageTextSelection) { Name = "PageTextSelectionOverlay", IsHitTestVisible = false, ClipToBounds = true, IsVisible = false };
        ReaderArea.Children.Insert(ReaderArea.Children.IndexOf(PageTurnEffect), pageTextOverlay);
        ReaderArea.PointerCaptureLost += (_, _) => pageSelectPointer = null;
        ReaderArea.PointerExited += (_, _) =>
        {
            pageTextPointer = null;
            if (pageTextOverlay.IsVisible) RefreshPageTextCursor();
        };
    }

    private void ClosePageTextSelection()
    {
        if (!pageTextOverlay.IsVisible) return;
        pageTextPrepare.Cancel();
        pageTextScope = [];
        if (imageTextTarget is not null)
        {
            imageTextTarget = null;
            FloatingNotice.Dismiss(ReaderArea);
        }
        reportedPageTextError = false;
        pageTextPointer = null;
        ClearPageSelection();
        foreach (var page in pageTextPages.Values) page.Dispose();
        pageTextPages.Clear();
        pageTextWorker?.Dispose();
        pageTextWorker = null;
        SetPageTextSelectionOverlayVisible(false);
        RefreshPageTextCursor();
    }

    private void SetPageTextSelectionOverlayVisible(bool visible)
    {
        if (pageTextOverlay.IsVisible == visible) return;
        pageTextOverlay.IsVisible = visible;
        if (visible)
        {
            ReaderArea.LayoutUpdated += PageTextGeometryChanged;
            ImageViewer.ScrollChanged += PageTextGeometryChanged;
            PageStrip.ScrollChanged += PageTextGeometryChanged;
            PageStrip.PageVisualsChanged += UpdatePageTextLayout;
            if (pageCache is { } cache) cache.DocumentPagesChanged += QueuePageTextLayout;
        }
        else
        {
            ReaderArea.LayoutUpdated -= PageTextGeometryChanged;
            ImageViewer.ScrollChanged -= PageTextGeometryChanged;
            PageStrip.ScrollChanged -= PageTextGeometryChanged;
            PageStrip.PageVisualsChanged -= UpdatePageTextLayout;
            if (pageCache is { } cache) cache.DocumentPagesChanged -= QueuePageTextLayout;
        }
    }

    private void PageTextGeometryChanged(object? sender, EventArgs e) => UpdatePageTextLayout();

    private bool CanSelectPageText => ImageViewer.IsVisible && !IsSpreadsheet
        && (officePages is not null || imageTextTarget is not null || FindImageTextPage(null) is not null);

    private void TogglePageTextSelection(Point? anchor)
    {
        if (pageTextOverlay.IsVisible) { ClosePageTextSelection(); return; }
        if (!CanSelectPageText) return;
        if (officePages is not { } document) { StartImageTextRecognition(anchor); return; }
        SetPageTextSelectionOverlayVisible(true);
        RefreshPageTextWindow(document, restart: true);
        UpdatePageTextLayout();
        ReaderArea.Focus();
    }

    private void QueuePageTextLayout() => Dispatcher.UIThread.Post(UpdatePageTextLayout, DispatcherPriority.Background);

    private void RefreshPageTextWindow(OfficeDocumentPages document, bool restart = false)
    {
        var visible = VisibleTextPages().Where(item => item.Bounds.Intersects(new Rect(ReaderArea.Bounds.Size)))
            .Select(item => item.Page).ToArray();
        var prepared = IsFixedPageStrip ? PageStrip.PageImages.Select(item => item.Page)
            : pageTextWindow.Intersect(pageCache?.PreparedDocumentPages(document.SourcePath, requestedPageSize) ?? []);
        var wanted = visible.Concat(prepared).Distinct().Where(page => page >= 0 && page < document.Sizes.Count)
            .Take(ReadingPrefetchWindow.MaximumPages).ToArray();
        if (!restart && pageTextScope.SequenceEqual(wanted)) return;
        pageTextScope = wanted;
        foreach (var page in pageTextPages.Keys.Where(page => !wanted.Contains(page)).ToArray())
        {
            pageTextPages[page].Dispose();
            pageTextPages.Remove(page);
        }
        if (pageSelectStart is { } start && !wanted.Contains(start.Page)
            || pageSelectEnd is { } end && !wanted.Contains(end.Page)) ClearPageSelection();
        var priorityChanged = document.IsPdf && preparingTextPage is { } active &&
            (!wanted.Contains(active) || !visible.Contains(active) && visible.Any(page => !pageTextPages.ContainsKey(page)));
        if (restart || pageTextPrepare.WhenIdle.IsCompleted || priorityChanged)
            _ = pageTextPrepare.Replace(token => PreparePageTextAsync(document, token));
    }

    private async Task PreparePageTextAsync(OfficeDocumentPages document, CancellationToken token)
    {
        var sizes = document.Sizes;
        try
        {
            while (!token.IsCancellationRequested && ReferenceEquals(officePages, document)
                && ReferenceEquals(sizes, document.Sizes) && pageTextOverlay.IsVisible)
            {
                var page = pageTextScope.FirstOrDefault(index => !pageTextPages.ContainsKey(index), -1);
                if (page < 0) break;
                preparingTextPage = page;
                var text = new PdfPageText("", []);
                try
                {
                    var worker = document.IsPdf ? pageTextWorker ??= document.CreatePdfTextSession() : null;
                    var original = document.OriginalPageIndex(page);
                    // Office keeps its existing converted pages in this worker. Let an
                    // accepted text read finish without terminating that conversion.
                    text = await document.ReadPageTextAsync(original, false, document.IsPdf ? token : default, worker);
                    if (document.IsPdf && text.NeedsRecognition && pageTextScope.Contains(page))
                        text = await document.ReadPageTextAsync(original, true, token, worker);
                }
                catch (PdfDocumentReadException error) when (!token.IsCancellationRequested)
                {
                    ReportPageTextError(error.Message);
                }
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(officePages, document) || !ReferenceEquals(sizes, document.Sizes) || !pageTextOverlay.IsVisible) break;
                if (!pageTextScope.Contains(page)) continue;
                pageTextPages.Add(page, ResourceLease<PdfPageText>.Create(() => text, _ => { },
                    "page-text-selection", checked(64L + text.Text.Length * 2L + text.Bounds.Length)));
                ReportVisiblePageTextResult();
                pageTextOverlay.InvalidateVisual();
                RefreshPageTextCursor();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(officePages, document))
                ReportPageTextError(error is ContentSourceChangedException ? "文档已改变，请重新打开。" : error.Message);
        }
        finally { preparingTextPage = null; }
    }

    private void ReportPageTextError(string message)
    {
        if (reportedPageTextError) return;
        reportedPageTextError = true;
        FloatingNotice.Show(ReaderArea, message, TimeSpan.FromSeconds(4), inverse: true);
    }

    private void ReportVisiblePageTextResult()
    {
        if (reportedPageTextError || officePages?.IsPdf != true) return;
        var viewport = new Rect(ReaderArea.Bounds.Size);
        foreach (var (page, bounds, _) in VisibleTextPages())
        {
            if (!bounds.Intersects(viewport) || !pageTextPages.TryGetValue(page, out var lease)) continue;
            if (lease.Value.RecognitionUnavailable) ReportPageTextError("此设备缺少扫描页文字识别支持。");
            else if (lease.Value.NeedsRecognition) ReportPageTextError("本页未识别到可选正文。");
            if (reportedPageTextError) return;
        }
    }

    private IEnumerable<(int Page, Image Image, Bitmap? Bitmap, int Rotation)> DisplayedTextImages()
    {
        if (!ImageViewer.IsVisible || IsSpreadsheet || !PageSpread.IsVisible && !IsFixedPageStrip) yield break;
        if (IsFixedPageStrip)
        {
            foreach (var (page, image) in PageStrip.PageImages)
                yield return (page, image, image.Source as Bitmap, 0);
        }
        else if (displayedPageNumbers is { } visible)
        {
            yield return (visible.Start, PageImage, bitmap, displayedRotation);
            if (SecondPageImage.IsVisible) yield return (visible.End, SecondPageImage, secondBitmap, 0);
        }
    }

    private IEnumerable<(int Page, Rect Bounds, Matrix Transform)> VisibleTextPages()
    {
        if (officePages is null && imageTextTarget is null) yield break;
        foreach (var surface in DisplayedTextImages())
        {
            if (imageTextTarget is { } target && (surface.Page != target.Page || surface.Rotation != target.Rotation)) continue;
            if (PageTextImageBounds(surface.Image) is not { } bounds) continue;
            var rotation = (imageTextTarget is null ? surface.Rotation : 0) switch
            {
                90 => new Matrix(0, 1, -1, 0, 1, 0),
                180 => new Matrix(-1, 0, 0, -1, 1, 1),
                270 => new Matrix(0, -1, 1, 0, 0, 1),
                _ => Matrix.Identity
            };
            var flip = ReferenceEquals(surface.Image, PageImage)
                ? new Matrix(pageFlipHorizontal ? -1 : 1, 0, 0, pageFlipVertical ? -1 : 1,
                    pageFlipHorizontal ? 1 : 0, pageFlipVertical ? 1 : 0) : Matrix.Identity;
            yield return (surface.Page, bounds, rotation * flip);
        }
    }

    private Rect? PageTextImageBounds(Image image)
    {
        if (image.Source is not { Size.Width: > 0, Size.Height: > 0 } source || image.TranslatePoint(default, ReaderArea) is not { } origin
            || image.Bounds.Width <= 0 || image.Bounds.Height <= 0
            || FilePlaceholderPages.IsPlaceholder(image.Source as Avalonia.Media.Imaging.Bitmap)) return null;
        var width = image.Bounds.Width;
        var height = image.Bounds.Height;
        var ratio = image.Stretch == Stretch.None ? 1 : Math.Min(width / source.Size.Width, height / source.Size.Height);
        var scaled = source.Size * ratio;
        return new Rect(origin.X + (width - scaled.Width) / 2, origin.Y + (height - scaled.Height) / 2, scaled.Width, scaled.Height);
    }

    private static Rect PageTextDisplayBox(Rect box, Rect page, Matrix transform)
    {
        box = box.TransformToAABB(transform);
        return new(page.X + box.X * page.Width, page.Y + box.Y * page.Height, box.Width * page.Width, box.Height * page.Height);
    }

    private void UpdatePageTextLayout()
    {
        if (!pageTextOverlay.IsVisible) return;
        if (imageTextTarget is { } target && !TryGetImageTextBitmap(target, out _))
        {
            ClosePageTextSelection();
            return;
        }
        pageTextOverlay.InvalidateVisual();
        RefreshPageTextCursor();
        if (officePages is { } document) RefreshPageTextWindow(document);
        ReportVisiblePageTextResult();
    }

    private void DrawPageTextSelection(DrawingContext context)
    {
        foreach (var (page, bounds, transform) in VisibleTextPages())
        {
            if (!pageTextPages.TryGetValue(page, out var text)) continue;
            using var clip = context.PushClip(bounds);
            var (start, length) = PageSelectionRange(page, text.Value.Text.Length);
            foreach (var box in text.Value.BoxesFor(start, length))
                context.FillRectangle(pageSelectionBrush, PageTextDisplayBox(box, bounds, transform));
        }
    }

    private (int Page, int Offset)? PageTextAt(Point point, bool nearest)
    {
        if (!pageTextOverlay.IsVisible || !ReaderInteraction.CanTurn) return null;
        foreach (var (page, bounds, transform) in VisibleTextPages())
        {
            if (!bounds.Contains(point) || !pageTextPages.TryGetValue(page, out var text)) continue;
            var unit = new Point((point.X - bounds.X) / bounds.Width, (point.Y - bounds.Y) / bounds.Height);
            var source = unit.Transform(transform.Invert());
            var distance = double.PositiveInfinity;
            var best = -1;
            for (var i = 0; i < text.Value.Text.Length; i++)
            {
                var box = text.Value.BoxAt(i);
                if (box.Width <= 0 || char.IsLowSurrogate(text.Value.Text[i])) continue;
                if (box.Contains(source)) return (page, i);
                if (!nearest) continue;
                var dx = Math.Max(0, Math.Max(box.Left - source.X, source.X - box.Right)) * bounds.Width;
                var dy = Math.Max(0, Math.Max(box.Top - source.Y, source.Y - box.Bottom)) * bounds.Height;
                var candidate = dx * dx + dy * dy;
                if (candidate < distance) { best = i; distance = candidate; }
            }
            if (best >= 0) return (page, best);
        }
        return null;
    }

    private bool BeginPageSelection(PointerPressedEventArgs e)
    {
        if (fileOperationBusy || fileOperationDialogOpen || activeContextMenu?.IsOpen == true
            || PageTextAt(e.GetPosition(ReaderArea), false) is not { } point) return false;
        ClearPageSelection();
        pageSelectStart = pageSelectEnd = point;
        pageSelectOrigin = e.GetPosition(ReaderArea);
        pageSelectPointer = e.Pointer;
        ReaderArea.Focus();
        e.Pointer.Capture(ReaderArea);
        return true;
    }

    private bool MovePageSelection(PointerEventArgs e)
    {
        if (!pageTextOverlay.IsVisible) return false;
        var position = e.GetPosition(ReaderArea);
        pageTextPointer = position;
        var dragging = e.Pointer == pageSelectPointer;
        RefreshPageTextCursor();
        if (!dragging) return false;
        pageSelectDragged |= PagePointerMoved(pageSelectOrigin, position);
        if (pageSelectDragged && PageTextAt(position, true) is { } point) pageSelectEnd = point;
        pageTextOverlay.InvalidateVisual();
        return true;
    }

    private void RefreshPageTextCursor()
    {
        var text = pageSelectPointer is not null || pageTextPointer is { } point && PageTextAt(point, false) is not null;
        ReaderArea.Cursor = PageStrip.Cursor = text ? pageTextCursor : null;
        if (text) PageSpread.Cursor = pageTextCursor;
        else UpdateReadingHand();
    }

    private bool EndPageSelection(PointerReleasedEventArgs e)
    {
        if (e.Pointer != pageSelectPointer) return false;
        var position = e.GetPosition(ReaderArea);
        var drag = pageSelectDragged || PagePointerMoved(pageSelectOrigin, position);
        pageSelectPointer = null;
        e.Pointer.Capture(null);
        if (drag)
        {
            pageSelectDragged = true;
            pageSelectEnd = PageTextAt(position, true) ?? pageSelectEnd;
            pageTextOverlay.InvalidateVisual();
        }
        else
        {
            ClearPageSelection();
            if (BeginReadingPointer(position, MouseButton.Left)) EndReadingPointer(position, MouseButton.Left);
        }
        return true;
    }

    private void ClearPageSelection()
    {
        var pointer = pageSelectPointer;
        pageSelectPointer = null;
        if (pointer?.Captured == ReaderArea) pointer.Capture(null);
        pageSelectStart = pageSelectEnd = null;
        pageSelectDragged = false;
        pageTextOverlay.InvalidateVisual();
    }

    private (int Start, int Length) PageSelectionRange(int page, int length)
    {
        if (!pageSelectDragged || pageSelectStart is not { } start || pageSelectEnd is not { } end) return (0, 0);
        if (start.CompareTo(end) > 0) (start, end) = (end, start);
        if (page < start.Page || page > end.Page) return (0, 0);
        var from = page == start.Page ? Math.Min(length, start.Offset) : 0;
        var to = length;
        if (page == end.Page && pageTextPages.TryGetValue(page, out var text) && end.Offset < length)
        {
            to = Math.Min(length, end.Offset + (char.IsHighSurrogate(text.Value.Text[end.Offset]) ? 2 : 1));
            var box = text.Value.BoxAt(end.Offset);
            if (text.Value.Recognized && box.Width > 0)
                while (to < length && text.Value.BoxAt(to) == box) to++;
        }
        return (from, Math.Max(0, to - from));
    }

    private async Task CopyPageSelectionAsync()
    {
        if (Clipboard is not { } clipboard) return;
        var source = imageTextTarget?.Location.FilePath ?? officePages?.SourcePath;
        if (source is null) return;
        if (imageTextTarget is { } target && !TryGetImageTextBitmap(target, out _)) { ClosePageTextSelection(); return; }
        if (SourceVersion.Capture(source) != (imageTextTarget?.Version ?? pageTextSource))
        {
            ClosePageTextSelection();
            FloatingNotice.Show(ReaderArea, "文件已改变，请重新打开。", TimeSpan.FromSeconds(4), inverse: true);
            return;
        }
        var selection = new List<string>();
        foreach (var page in pageTextPages.Keys.Order())
        {
            var text = pageTextPages[page].Value.Text;
            var (start, length) = PageSelectionRange(page, text.Length);
            if (length > 0) selection.Add(text.Substring(start, length));
        }
        if (selection.Count > 0) await clipboard.SetTextAsync(string.Join("\n", selection));
    }
}
