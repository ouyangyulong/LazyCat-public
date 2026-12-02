using Avalonia.Controls;
using Avalonia.Media;

namespace LazyCat.Controls;

internal sealed class PageTextSelectionOverlay(Action<DrawingContext> draw) : Control
{
    public override void Render(DrawingContext context) => draw(context);
}
