using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private sealed record ImageTextTarget(long Sequence, int Page, ContentLocation Location, SourceVersion Version, int Rotation);
    private ImageTextTarget? imageTextTarget;

    private (int Page, int Rotation)? FindImageTextPage(Point? anchor)
    {
        if ((!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) || officeOriginal is not null
            || ReadingLoadingIndicator.IsVisible || !ReaderInteraction.CanNavigate) return null;

        var viewport = new Rect(ReaderArea.Bounds.Size);
        (int Page, int Rotation)? fallback = null;
        foreach (var surface in DisplayedTextImages())
        {
            if (PageTextImageBounds(surface.Image) is not { } bounds || !bounds.Intersects(viewport)) continue;
            var eligible = IsImageTextSource(surface.Page, surface.Bitmap);
            var page = (surface.Page, surface.Rotation);
            if (anchor is { } point && bounds.Contains(point)) return eligible ? page : null;
            if (eligible && (fallback is null || page.Page == reading.Index)) fallback = page;
        }
        return fallback;
    }

    private bool IsImageTextSource(int page, Bitmap? pixels) => (uint)page < (uint)reading.Pages.Count
        && FileFormats.CanReadInternally(reading.Pages[page].Name)
        && pixels is not null && !FilePlaceholderPages.IsPlaceholder(pixels)
        && !(IsFixedPageStrip ? PageStrip.IsAnimatedPage(page) : AnimatedImageInfo.IsAnimated(pixels));

    private bool TryGetImageTextBitmap(ImageTextTarget target, out Bitmap bitmap)
    {
        bitmap = null!;
        if (officeOriginal is not null || target.Sequence != reading.SequenceVersion || (uint)target.Page >= (uint)reading.Pages.Count
            || !target.Location.Matches(reading.Pages[target.Page].Location)) return false;
        var viewport = new Rect(ReaderArea.Bounds.Size);
        foreach (var surface in DisplayedTextImages())
        {
            if (surface.Page != target.Page || surface.Rotation != target.Rotation || !IsImageTextSource(surface.Page, surface.Bitmap)
                || PageTextImageBounds(surface.Image) is not { } bounds || !bounds.Intersects(viewport)) continue;
            bitmap = surface.Bitmap!;
            return true;
        }
        return false;
    }

    private void StartImageTextRecognition(Point? anchor)
    {
        if (FindImageTextPage(anchor) is not { } page) return;
        var location = reading.Pages[page.Page].Location;
        var version = SourceVersion.Capture(location.FilePath);
        if (!version.Exists) return;
        var target = new ImageTextTarget(reading.SequenceVersion, page.Page, location, version, page.Rotation);
        PausePlayback();
        imageTextTarget = target;
        SetPageTextSelectionOverlayVisible(true);
        ReaderArea.Focus();
        FloatingNotice.Show(ReaderArea, "正在识别图中文字…", TimeSpan.FromSeconds(50), inverse: true);
        _ = pageTextPrepare.Replace(token => RecognizeImageTextAsync(target, token));
    }

    private async Task RecognizeImageTextAsync(ImageTextTarget target, CancellationToken token)
    {
        try
        {
            using var permit = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Text, token);
            if (!ReferenceEquals(imageTextTarget, target) || !TryGetImageTextBitmap(target, out var bitmap)) return;
            if (SourceVersion.Capture(target.Location.FilePath) != target.Version) throw new ContentSourceChangedException();
            using var raster = CaptureImageTextInput(bitmap, target.Rotation);
            var result = await Task.Run(() => PageTextRecognition.IsAvailable
                ? PageTextRecognition.Read(raster.Value, token) : new PdfPageText("", [], RecognitionUnavailable: true), token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(imageTextTarget, target) || !TryGetImageTextBitmap(target, out _)) return;
            if (SourceVersion.Capture(target.Location.FilePath) != target.Version) throw new ContentSourceChangedException();
            FloatingNotice.Dismiss(ReaderArea);
            if (result.RecognitionUnavailable) { ReportPageTextError("此设备缺少图片文字识别支持。"); return; }
            if (!result.HasSelectableText) { ReportPageTextError("此图片未识别到可选文字。"); return; }
            pageTextPages.Add(target.Page, ResourceLease<PdfPageText>.Create(() => result, _ => { },
                "page-text-selection", checked(64L + result.Text.Length * 2L + result.Bounds.Length)));
            UpdatePageTextLayout();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(imageTextTarget, target))
                ReportPageTextError(error is ContentSourceChangedException ? "图片已改变，请重新打开。" : "图片文字识别失败。" + error.Message);
        }
    }

    private ResourceLease<RenderTargetBitmap> CaptureImageTextInput(Bitmap source, int rotation)
    {
        const int maximumSide = 2300;
        var original = source.PixelSize;
        var scale = Math.Min(1, (double)maximumSide / Math.Max(original.Width, original.Height));
        var width = Math.Max(1, (int)Math.Round(original.Width * scale));
        var height = Math.Max(1, (int)Math.Round(original.Height * scale));
        var size = rotation is 90 or 270 ? new PixelSize(height, width) : new PixelSize(width, height);
        var lease = ResourceLease<RenderTargetBitmap>.Create(() => new RenderTargetBitmap(size, new Vector(96, 96)),
            bitmap => bitmap.Dispose(), "image-ocr-input", checked((long)size.Width * size.Height * 4));
        try
        {
            using var context = lease.Value.CreateDrawingContext();
            var destination = new Rect(size.ToSize(1));
            context.FillRectangle(ReaderArea.Background ?? Brushes.White, destination);
            // Normalize the reading rotation so a photograph turned upright can be
            // recognized. Reflection is applied later to the selection rectangles.
            context.DrawImage(rotation == 0 ? source : new RotatedPageImage(source, rotation), destination);
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }
}
