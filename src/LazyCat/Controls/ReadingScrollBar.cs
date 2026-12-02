using Avalonia;
using Avalonia.Controls.Primitives;

namespace LazyCat.Controls;

internal sealed class ReadingScrollBar : ScrollBar
{
    private bool synchronizing;

    internal double ReservedWidth => Width + Margin.Left + Margin.Right;
    protected override Type StyleKeyOverride => typeof(ScrollBar);
    internal event Action<double>? NavigationRequested;

    internal ReadingScrollBar()
    {
        Width = 16;
        Margin = new Thickness(4, 8, 4, 8);
        ValueChanged += (_, _) =>
        {
            if (!synchronizing) NavigationRequested?.Invoke(Value);
        };
    }

    internal void Synchronize(double? position, double? maximum = null, double? viewport = null)
    {
        synchronizing = true;
        try
        {
            if (maximum is { } limit) Maximum = limit;
            if (viewport is { } length) ViewportSize = length;
            if (position is { } value) Value = value;
        }
        finally { synchronizing = false; }
    }
}
