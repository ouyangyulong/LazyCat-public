using Avalonia.Media.Imaging;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private AnimatedImagePlayback? firstImageAnimation;
    private AnimatedImagePlayback? secondImageAnimation;
    private Bitmap? animatedFirstFrame;
    private Bitmap? animatedSecondFrame;
    private IDisposable? animatedFirstBudget;
    private IDisposable? animatedSecondBudget;

    private void StopAnimatedImages()
    {
        firstImageAnimation?.Dispose(); firstImageAnimation = null;
        secondImageAnimation?.Dispose(); secondImageAnimation = null;
    }

    private void ClearAnimatedFrames()
    {
        var first = animatedFirstFrame; var second = animatedSecondFrame;
        animatedFirstFrame = animatedSecondFrame = null;
        ApplyPageRotation();
        SecondPageImage.Source = secondBitmap;
        first?.Dispose(); second?.Dispose();
        animatedFirstBudget?.Dispose(); animatedFirstBudget = null;
        animatedSecondBudget?.Dispose(); animatedSecondBudget = null;
    }

    private void StartAnimatedImages(ContentItem[] spread)
    {
        var request = pageRequest;
        AnimatedImagePlayback? Start(ContentItem item, Bitmap? anchor, bool second)
        {
            if (!AnimatedImageInfo.IsAnimated(anchor) || anchor is null) return null;
            var stamp = AnimatedImageInfo.SourceVersion(anchor) ?? ContentDisplayIssues.Capture(item.Location);
            return new(sources, item.Location, anchor.PixelSize, frame =>
            {
                if (request != pageRequest || !ImageViewer.IsVisible || windowCancellation.IsCancellationRequested
                    || !ReferenceEquals(anchor, second ? secondBitmap : bitmap)) return false;
                var previous = second ? animatedSecondFrame : animatedFirstFrame;
                var reservation = ResourceBudget.Shared.Reserve("animation-display", checked((long)frame.PixelSize.Width * frame.PixelSize.Height * 4));
                var previousBudget = second ? animatedSecondBudget : animatedFirstBudget;
                if (second) animatedSecondBudget = reservation; else animatedFirstBudget = reservation;
                if (second) { animatedSecondFrame = frame; SecondPageImage.Source = frame; }
                else { animatedFirstFrame = frame; ApplyPageRotation(); }
                previous?.Dispose();
                previousBudget?.Dispose();
                return true;
            }, error =>
            {
                if (request == pageRequest && ImageViewer.IsVisible)
                {
                    if (error is ContentSourceChangedException)
                    {
                        StatusText.Text = error.Message;
                        PropertiesPanel.SetPageNotice(item.Location, error.Message);
                    }
                    else ContentDisplayIssues.Set(item.Location, ContentDisplayScope.Reading, ContentDisplayIssues.Reason(item.Location, error), stamp);
                }
            }, expectedSourceVersion: stamp);
        }
        firstImageAnimation = Start(spread[0], bitmap, false);
        if (spread.Length == 2) secondImageAnimation = Start(spread[1], secondBitmap, true);
    }
}
