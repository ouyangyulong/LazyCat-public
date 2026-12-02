using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace LazyCat.Controls;

// Stretch the gaps, not the glyphs. Both ends share the longest label's bounds.
internal sealed class DistributedSettingsLabel : Grid
{
    internal const int FieldHeight = 40;
    internal const int FieldSpacing = 14;

    public static double MeasureWidth(IEnumerable<string> labels, double fontSize = 15, Avalonia.Media.FontWeight? fontWeight = null) => labels.Max(label =>
    {
        var text = new TextBlock { Text = label, FontSize = fontSize, FontWeight = fontWeight ?? Avalonia.Media.FontWeight.Normal };
        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return text.DesiredSize.Width;
    });
    public static void AlignRows(StackPanel panel, double labelWidth)
    {
        panel.Spacing = FieldSpacing;
        foreach (var row in panel.Children.OfType<Grid>())
        {
            row.MinHeight = FieldHeight;
            var label = row.Children.OfType<TextBlock>().First();
            row.Children.Remove(label);
            row.Children.Insert(0, new DistributedSettingsLabel(label.Text!, labelWidth)
            {
                VerticalAlignment = label.VerticalAlignment,
                Height = label.VerticalAlignment == VerticalAlignment.Top ? FieldHeight : double.NaN
            });
            row.ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(labelWidth + 24, GridUnitType.Pixel),
                new ColumnDefinition(1, GridUnitType.Star)
            };
        }
    }

    public DistributedSettingsLabel(string label, double width)
    {
        Width = width; HorizontalAlignment = HorizontalAlignment.Left; VerticalAlignment = VerticalAlignment.Center;
        var parts = Regex.Matches(label, "[A-Za-z]+|[^\\s]").Select(match => match.Value).ToArray();
        ColumnDefinitions = new ColumnDefinitions(string.Join(',', Enumerable.Range(0, parts.Length * 2 - 1).Select(i => i % 2 == 0 ? "Auto" : "*")));
        for (var i = 0; i < parts.Length; i++)
        {
            var text = new TextBlock { Text = parts[i], FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
            text.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("LazyCatTextBrush"));
            SetColumn(text, i * 2); Children.Add(text);
        }
        Avalonia.Automation.AutomationProperties.SetName(this, label);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arrangedSize = base.ArrangeOverride(finalSize);
        // Font fallback can give Latin and CJK parts different ascents.
        var parts = Children.OfType<TextBlock>().ToArray();
        var ascent = parts.Max(part => part.TextLayout.Baseline);
        var descent = parts.Max(part => part.Bounds.Height - part.TextLayout.Baseline);
        var baseline = (finalSize.Height + ascent - descent) / 2;
        foreach (var part in parts)
        {
            var bounds = part.Bounds;
            part.Arrange(new Rect(bounds.X, baseline - part.TextLayout.Baseline, bounds.Width, bounds.Height));
        }
        return arrangedSize;
    }
}
