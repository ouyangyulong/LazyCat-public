using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System.Text.Json;

namespace LazyCat.Controls;

public sealed class ReadingHoldIndicator : Control
{
    public const double DisplaySize = 20;
    internal const double DesignSize = 28;
    internal const double Radius = 10;
    internal const double OutlineWidth = 7;
    internal const double TrackWidth = 5;
    internal const double ProgressOutlineWidth = 3.5;
    internal const double ProgressWidth = 2;
    internal static readonly Color DefaultTrackColor = Color.Parse("#B32578D4");
    internal static readonly Color OutlineColor = Color.Parse("#CC152238");
    internal static readonly Color ProgressOutlineColor = Color.Parse("#DD152238");
    internal static readonly Color ProgressColor = Colors.White;

    private double progress;
    public static readonly StyledProperty<IBrush> RingBrushProperty =
        AvaloniaProperty.Register<ReadingHoldIndicator, IBrush>(nameof(RingBrush), new SolidColorBrush(DefaultTrackColor));
    public IBrush RingBrush { get => GetValue(RingBrushProperty); set => SetValue(RingBrushProperty, value); }
    static ReadingHoldIndicator() => AffectsRender<ReadingHoldIndicator>(RingBrushProperty);
    private static readonly Pen OutlinePen = new(new SolidColorBrush(OutlineColor), OutlineWidth);
    private static readonly Pen ProgressOutlinePen = new(new SolidColorBrush(ProgressOutlineColor), ProgressOutlineWidth);
    private static readonly Pen ProgressPen = new(new SolidColorBrush(ProgressColor), ProgressWidth);

    internal static Point ClampPosition(Point position, Size bounds) =>
        new(Math.Clamp(position.X, 0, Math.Max(0, bounds.Width - DisplaySize)),
            Math.Clamp(position.Y, 0, Math.Max(0, bounds.Height - DisplaySize)));

    internal static string CssColor(Color color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}{color.A:x2}";

    internal static readonly string WebStyle = JsonSerializer.Serialize(new
    {
        size = DisplaySize, designSize = DesignSize, radius = Radius,
        outline = CssColor(OutlineColor), outlineWidth = OutlineWidth, trackWidth = TrackWidth,
        elapsedOutline = CssColor(ProgressOutlineColor), elapsedOutlineWidth = ProgressOutlineWidth,
        elapsed = CssColor(ProgressColor), elapsedWidth = ProgressWidth
    });

    public double Progress
    {
        get => progress;
        set { progress = Math.Clamp(value, 0, 1); InvalidateVisual(); }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var scale=Math.Min(Bounds.Width,Bounds.Height)/DesignSize;
        if(scale<=0)return;
        using var transform=context.PushTransform(Matrix.CreateScale(scale,scale));
        var center = new Point(Bounds.Width / scale / 2, Bounds.Height / scale / 2);
        context.DrawEllipse(null, OutlinePen, center, Radius, Radius);
        context.DrawEllipse(null, new Pen(RingBrush, TrackWidth), center, Radius, Radius);
        if (progress <= 0) return;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(center.X, center.Y - Radius), false);
            var steps = Math.Max(1, (int)Math.Ceiling(progress * 64));
            for (var step = 1; step <= steps; step++)
            {
                var angle = progress * step / steps * Math.Tau - Math.PI / 2;
                path.LineTo(new Point(center.X + Radius * Math.Cos(angle), center.Y + Radius * Math.Sin(angle)));
            }
            path.EndFigure(false);
        }
        context.DrawGeometry(null, ProgressOutlinePen, geometry);
        context.DrawGeometry(null, ProgressPen, geometry);
    }
}
