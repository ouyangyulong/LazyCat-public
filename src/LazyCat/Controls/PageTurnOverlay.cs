using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LazyCat.Controls;

public readonly record struct PageTurnSurface(IImage? Image, Rect Bounds, Rect SourceRegion);

// Borrow the displayed and prepared bitmaps. Static pages and the two sides of
// a perspective leaf are drawn separately, without full-size bitmap snapshots.
public sealed class PageTurnOverlay : Control
{
    public static readonly StyledProperty<IBrush> BlankPageBrushProperty =
        AvaloniaProperty.Register<PageTurnOverlay, IBrush>(nameof(BlankPageBrush), Brushes.White);

    static PageTurnOverlay() => AffectsRender<PageTurnOverlay>(BlankPageBrushProperty);

    public const int DurationMilliseconds=LazyCat.Core.PageTurnController.DurationMilliseconds;
    private double progress;
    public double Progress { get => progress; set { progress = Math.Clamp(value, 0, 1); InvalidateVisual(); } }
    public bool ContentReady { get; set; }
    public bool TurnsLeft { get; set; }
    public bool RightBound { get; set; }
    public bool UseCurrentImageForPreview { get; set; } = true;
    public PageTurnSurface CurrentLeft { get; set; }
    public PageTurnSurface? CurrentRight { get; set; }
    public IBrush PageBackground { get; set; } = new SolidColorBrush(Color.Parse("#707070"));
    public IBrush BlankPageBrush { get => GetValue(BlankPageBrushProperty); set => SetValue(BlankPageBrushProperty, value); }
    public IImage? IncomingLeft { get; set; }
    public IImage? IncomingRight { get; set; }
    public Rect IncomingLeftBounds { get; set; }
    public Rect IncomingRightBounds { get; set; }
    public Rect? IncomingLeftRegion { get; set; }
    public Rect? IncomingRightRegion { get; set; }
    public bool IncomingTwoLeaves { get; set; }
    public bool FixedGeometry { get; set; }
    public double Spine { get; set; }

    public void ClearImages()
    {
        CurrentLeft = default; CurrentRight = null;
        IncomingLeft = IncomingRight = null;
        IncomingLeftRegion = IncomingRightRegion = null;
        IncomingTwoLeaves = false;
        ContentReady = false;
        UseCurrentImageForPreview = true;
        Progress = 0;
    }

    private static PageTurnSurface Target(IImage? image, Rect bounds, Rect? region = null) =>
        new(image, bounds, region ?? (image is null ? default : new Rect(image.Size)));
    private void Image(DrawingContext context, PageTurnSurface page)
    {
        if (page.Image is null && page.Bounds.Width > 0 && page.Bounds.Height > 0)
        { context.DrawRectangle(BlankPageBrush, null, page.Bounds); return; }
        if (page.Image is not null && page.Bounds.Width > 0 && page.Bounds.Height > 0 && page.SourceRegion.Width > 0 && page.SourceRegion.Height > 0)
            context.DrawImage(page.Image, page.SourceRegion, page.Bounds);
    }
    public static PageTurnSurface HalfSurface(PageTurnSurface page, bool left)
    {
        if (page.Bounds.Width <= 0) return page;
        var half = page.Bounds.Width / 2;
        return new(page.Image, new Rect(page.Bounds.Left + (left ? 0 : half), page.Bounds.Top, half, page.Bounds.Height),
            new Rect(page.SourceRegion.Left + (left ? 0 : page.SourceRegion.Width / 2), page.SourceRegion.Top, page.SourceRegion.Width / 2, page.SourceRegion.Height));
    }
    private static IEnumerable<Rect> Outside(Rect area, Rect cover)
    {
        var overlap = area.Intersect(cover);
        if (overlap.Width <= 0 || overlap.Height <= 0) { yield return area; yield break; }
        if (overlap.Top > area.Top) yield return new Rect(area.Left, area.Top, area.Width, overlap.Top - area.Top);
        if (overlap.Bottom < area.Bottom) yield return new Rect(area.Left, overlap.Bottom, area.Width, area.Bottom - overlap.Bottom);
        if (overlap.Left > area.Left) yield return new Rect(area.Left, overlap.Top, overlap.Left - area.Left, overlap.Height);
        if (overlap.Right < area.Right) yield return new Rect(overlap.Right, overlap.Top, area.Right - overlap.Right, overlap.Height);
    }
    private void RetireMargins(DrawingContext context, Rect area, Rect target, double amount)
    {
        if (amount <= 0) return;
        using var opacity = context.PushOpacity(Math.Min(1, amount));
        foreach (var margin in Outside(area, target)) context.DrawRectangle(PageBackground, null, margin);
    }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        // Animation advances independently of decoding. The themed blank sheet
        // stays visible through the final frame while a slow read finishes.
        if (Progress <= 0 && (ContentReady || UseCurrentImageForPreview)) return;
        var viewport = new Rect(Bounds.Size);
        using var clip = context.PushClip(viewport);
        var currentLeft = CurrentLeft.Bounds.Width > 0 ? CurrentLeft
            : new PageTurnSurface(null, viewport.Deflate(12), default);
        var nextLeft = ContentReady ? Target(IncomingLeft, IncomingLeftBounds, IncomingLeftRegion) : new PageTurnSurface(null, currentLeft.Bounds, default);
        var nextRight = ContentReady ? Target(IncomingRight, IncomingRightBounds, IncomingRightRegion)
            : new PageTurnSurface(null, CurrentRight?.Bounds ?? default, default);
        if (!ContentReady && !UseCurrentImageForPreview)
        {
            context.DrawRectangle(PageBackground, null, viewport);
            Image(context, nextLeft); Image(context, nextRight);
        }
        if (Progress >= 1)
        {
            context.DrawRectangle(PageBackground, null, viewport);
            Image(context, nextLeft);
            if (ContentReady ? IncomingTwoLeaves || IncomingRight is not null : CurrentRight.HasValue) Image(context, nextRight);
            return;
        }
        var paired = CurrentRight.HasValue || ContentReady && (IncomingTwoLeaves || IncomingRight is not null);
        if (paired)
        {
            var oldLeft = CurrentRight.HasValue ? currentLeft : HalfSurface(currentLeft, true);
            var oldRight = CurrentRight ?? HalfSurface(currentLeft, false);
            if (ContentReady && !IncomingTwoLeaves && IncomingRight is null) { nextRight = HalfSurface(nextLeft, false); nextLeft = HalfSurface(nextLeft, true); }
            var oldHinge = (oldLeft.Bounds.Right + oldRight.Bounds.Left) / 2;
            var newHinge = (nextLeft.Bounds.Right + nextRight.Bounds.Left) / 2;
            var hinge = FixedGeometry ? Spine : Lerp(oldHinge, newHinge, Progress);
            var side = TurnsLeft ? new Rect(hinge, 0, Math.Max(0, viewport.Width - hinge), viewport.Height)
                : new Rect(0, 0, Math.Max(0, hinge), viewport.Height);
            using (context.PushClip(side))
            {
                // 1 | 4 stays underneath the turning 2 / 3 leaf (mirrored for a right turn).
                context.DrawRectangle(PageBackground, null, viewport);
                Image(context, TurnsLeft ? nextRight : nextLeft);
            }
            var opposite = TurnsLeft ? new Rect(0, 0, Math.Max(0, hinge), viewport.Height)
                : new Rect(hinge, 0, Math.Max(0, viewport.Width - hinge), viewport.Height);
            using (context.PushClip(opposite))
                RetireMargins(context, viewport, TurnsLeft ? nextLeft.Bounds : nextRight.Bounds, (Progress - 0.5) * 2);
            var front = TurnsLeft ? oldRight : oldLeft;
            if (!ContentReady && !UseCurrentImageForPreview) front = front with { Image = null };
            var back = TurnsLeft ? nextLeft : nextRight;
            var oldGap = Math.Abs((TurnsLeft ? front.Bounds.Left : front.Bounds.Right) - oldHinge);
            var newGap = Math.Abs((TurnsLeft ? back.Bounds.Right : back.Bounds.Left) - newHinge);
            Leaf(context, front, back, hinge, TurnsLeft ? 1 : -1, Math.PI * Progress,
                FixedGeometry ? Progress < 0.5 ? oldGap : newGap : Lerp(oldGap, newGap, Progress));
        }
        else
        {
            // Binding and motion are separate: a right-bound flowing page lifts
            // toward the right on forward turns, while source order stays intact.
            var oldPage = !ContentReady && !UseCurrentImageForPreview ? currentLeft with { Image = null } : currentLeft;
            var forward = TurnsLeft != RightBound;
            context.DrawRectangle(PageBackground, null, viewport);
            Image(context, forward ? nextLeft : oldPage);
            var hinge = RightBound ? FixedGeometry ? Spine : Lerp(currentLeft.Bounds.Right, nextLeft.Bounds.Right, Progress)
                : Lerp(currentLeft.Bounds.Left, nextLeft.Bounds.Left, Progress);
            var phase = forward ? Progress : 1 - Progress;
            Leaf(context, forward ? oldPage : nextLeft, forward ? nextLeft : oldPage,
                hinge, RightBound ? -1 : 1, Math.PI * phase, 0, phase);
        }
    }
    private static double Lerp(double a, double b, double amount) => a + (b - a) * amount;
    private void Leaf(DrawingContext context, PageTurnSurface front, PageTurnSurface back, double hinge, int sign, double angle, double gap,
        double? geometryProgress = null)
    {
        var cosine = Math.Cos(angle); var sine = Math.Sin(angle);
        var amount = geometryProgress ?? Progress;
        var faceBounds = angle < Math.PI / 2 ? front.Bounds : back.Bounds;
        var width = FixedGeometry ? faceBounds.Width : Lerp(front.Bounds.Width, back.Bounds.Width, amount);
        var height = FixedGeometry ? faceBounds.Height : Lerp(front.Bounds.Height, back.Bounds.Height, amount);
        var centerY = FixedGeometry ? faceBounds.Center.Y : Lerp(front.Bounds.Center.Y, back.Bounds.Center.Y, amount);
        if (width < 1 || height < 1) return;
        Point Top(double u)
        {
            var perspective = 1 / (1 - 0.23 * sine * u);
            return new(hinge + sign * cosine * (gap + width * u * perspective), centerY - height / 2 * perspective);
        }
        Point Bottom(double u) { var top = Top(u); return new(top.X, centerY * 2 - top.Y); }
        var shadowWidth = Math.Min(width * 0.2, Math.Abs(Top(1).X - hinge) + 18) * sine;
        var shadow = new LinearGradientBrush
        {
            StartPoint = new(sign > 0 ? 1 : 0, 0, RelativeUnit.Relative), EndPoint = new(sign > 0 ? 0 : 1, 0, RelativeUnit.Relative),
            GradientStops = new() { new(Color.FromArgb((byte)(70 * sine), 0, 0, 0), 0), new(Colors.Transparent, 1) }
        };
        context.DrawRectangle(shadow, null, new Rect(sign > 0 ? hinge - shadowWidth : hinge, centerY - height / 2, shadowWidth, height));
        var face = new StreamGeometry();
        using (var path = face.Open())
        { path.BeginFigure(Top(0), true); path.LineTo(Top(1)); path.LineTo(Bottom(1)); path.LineTo(Bottom(0)); path.EndFigure(true); }
        var page = cosine < 0 ? back : front;
        context.DrawGeometry(page.Image is null ? BlankPageBrush : PageBackground, null, face);
        if (page.Image is not null && page.SourceRegion.Width > 0 && page.SourceRegion.Height > 0)
        {
            using var faceClip = context.PushGeometryClip(face);
            var reversed = cosine * sign < 0;
            const int strips = 48;
            for (var i = 0; i < strips; i++)
            {
                var u0 = (double)i / strips; var u1 = (double)(i + 1) / strips;
                var a = Top(u0); var b = Top(u1);
                var left = a.X <= b.X ? a : b; var right = a.X <= b.X ? b : a;
                var bottom = a.X <= b.X ? Bottom(u0) : Bottom(u1);
                var stripWidth = right.X - left.X;
                if (stripWidth < 0.015) continue;
                using var transform = context.PushTransform(new Matrix(1, (right.Y - left.Y) / stripWidth, 0,
                    (bottom.Y - left.Y) / height, left.X, left.Y));
                var region = page.SourceRegion;
                var sourceLeft = region.Left + region.Width * (reversed ? 1 - u1 : u0);
                var sourceWidth = Math.Min(region.Right - sourceLeft, region.Width / strips * (1 + 0.65 / stripWidth));
                var destinationWidth = sourceWidth / (region.Width / strips) * stripWidth;
                context.DrawImage(page.Image, new Rect(sourceLeft, region.Top, sourceWidth, region.Height), new Rect(0, 0, destinationWidth, height));
            }
        }
        context.DrawGeometry(new SolidColorBrush(Color.FromArgb((byte)(45 * sine), 0, 0, 0)), null, face);
        context.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb((byte)(100 * sine), 0, 0, 0)), 1),
            new Point(hinge, centerY - height / 2), new Point(hinge, centerY + height / 2));
    }
}
