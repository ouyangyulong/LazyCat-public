using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;

namespace LazyCat.Controls;

internal sealed class FloatingNotice : Grid
{
    private readonly OverlayLayer layer;
    private readonly Border border;
    private readonly TextBlock label = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly DispatcherTimer timer = new();

    private FloatingNotice(OverlayLayer layer)
    {
        this.layer = layer;
        IsHitTestVisible = false;
        // The overlay arranges children at its origin, so keep the sized grid anchored there.
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        border = new Border
        {
            Child = label,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(16),
            MaxWidth = 480,
            Padding = new Thickness(12, 7),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1)
        };
        Children.Add(border);
        timer.Tick += (_, _) => layer.Children.Remove(this);
        layer.SizeChanged += LayerSizeChanged;
        UpdateSize();
    }

    internal static void Show(Visual anchor, string message, TimeSpan duration, bool inverse = false)
    {
        if (OverlayLayer.GetOverlayLayer(anchor) is not { } layer) return;
        var notice = layer.Children.OfType<FloatingNotice>().FirstOrDefault();
        if (notice is null)
        {
            notice = new FloatingNotice(layer);
            layer.Children.Add(notice);
        }
        notice.border.BorderThickness = inverse ? default : new Thickness(1);
        notice.border[!Border.BackgroundProperty] = new DynamicResourceExtension(inverse ? "LazyCatFloatingNoticeBrush" : "LazyCatInspectorBrush");
        notice.border[!Border.BorderBrushProperty] = new DynamicResourceExtension("LazyCatSeparatorBrush");
        notice.label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(inverse ? "LazyCatFloatingNoticeTextBrush" : "LazyCatTextBrush");
        notice.label.Text = message;
        notice.timer.Stop();
        notice.timer.Interval = duration;
        notice.timer.Start();
    }

    internal static void Dismiss(Visual anchor)
    {
        if (OverlayLayer.GetOverlayLayer(anchor) is { } layer
            && layer.Children.OfType<FloatingNotice>().FirstOrDefault() is { } notice)
            layer.Children.Remove(notice);
    }

    private void LayerSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateSize();

    private void UpdateSize()
    {
        Width = layer.Bounds.Width;
        Height = layer.Bounds.Height;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        timer.Stop();
        layer.SizeChanged -= LayerSizeChanged;
        base.OnDetachedFromVisualTree(e);
    }
}
