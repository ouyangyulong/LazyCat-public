using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LazyCat.Controls;

// Keep the rail tab's end curves in logical pixels; only its straight edges grow.
public sealed class SettingsTabOutline : Control
{
    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<SettingsTabOutline, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<SettingsTabOutline, IBrush?>(nameof(Stroke));
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    static SettingsTabOutline() => AffectsRender<SettingsTabOutline>(FillProperty, StrokeProperty, BoundsProperty);

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width < 52 || height < 46) return;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new Point(width, 0), true);
            path.CubicBezierTo(new Point(width - 6, 9), new Point(width - 13, 5), new Point(width - 22, 5));
            path.LineTo(new Point(20, 5));
            path.CubicBezierTo(new Point(9, 5), new Point(4, 13), new Point(4, 23));
            path.LineTo(new Point(4, height - 23));
            path.CubicBezierTo(new Point(4, height - 12), new Point(12, height - 6), new Point(23, height - 6));
            path.LineTo(new Point(width - 14, height - 6));
            path.CubicBezierTo(new Point(width - 6, height - 6), new Point(width - 4, height - 3), new Point(width, height));
            path.EndFigure(false);
        }
        context.DrawGeometry(Fill, Stroke is null ? null : new Pen(Stroke, 1), geometry);
    }
}
