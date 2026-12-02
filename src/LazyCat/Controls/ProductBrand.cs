using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace LazyCat.Controls;

public sealed class ProductBrand : Grid
{
    // Both brand views share the same small decoded application asset.
    private static readonly Lazy<Bitmap> Icon = new(() =>
    {
        using var stream = AssetLoader.Open(new Uri("avares://LazyCat/Assets/LazyCatIcon.png"));
        return Bitmap.DecodeToWidth(stream, 256);
    });

    public ProductBrand()
    {
        const double iconSize = 64;
        Height = iconSize;
        ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto");
        ColumnSpacing = 12;

        var mark = new Border
        {
            Width = iconSize,
            OpacityMask = new ImageBrush(Icon.Value)
            {
                SourceRect = new RelativeRect(.075, .075, .85, .85, RelativeUnit.Relative),
                Stretch = Stretch.Uniform
            }
        };
        var textBrush = this.GetResourceObservable("LazyCatTextBrush");
        mark.Bind(Border.BackgroundProperty, textBrush);

        var divider = new Border { Width = 1 };
        divider.Bind(Border.BackgroundProperty, this.GetResourceObservable("LazyCatSeparatorBrush"));
        divider.LayoutUpdated += (_, _) =>
        {
            if (TopLevel.GetTopLevel(divider) is { } topLevel)
                divider.Width = 1 / topLevel.RenderScaling;
        };

        var name = new TextBlock { Text = ProductIdentity.Name, FontSize = 28, FontWeight = FontWeight.SemiBold };
        var caption = new TextBlock { Text = ProductIdentity.VersionCaption, FontSize = 15, VerticalAlignment = VerticalAlignment.Bottom };
        name.Bind(TextBlock.ForegroundProperty, textBrush);
        caption.Bind(TextBlock.ForegroundProperty, textBrush);
        var labels = new Grid { RowDefinitions = new RowDefinitions("3*,2*"), Children = { name, caption } };
        SetRow(caption, 1);
        SetColumn(divider, 1);
        SetColumn(labels, 2);
        Children.Add(mark);
        Children.Add(divider);
        Children.Add(labels);
    }
}
