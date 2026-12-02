using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace LazyCat.Controls;

// Avalonia 11.3 panel replacement detaches visuals without retiring generated
// containers. Release their scroll and logical/inheritance ownership first.
public sealed class FileGridRowsPanel : VirtualizingStackPanel
{
    internal void RetireContainers()
    {
        var anchors = this.FindAncestorOfType<IScrollAnchorProvider>();
        var generator = ItemContainerGenerator;
        foreach (var child in Children.ToArray())
        {
            anchors?.UnregisterAnchorCandidate(child);
            generator?.ClearItemContainer(child);
            RemoveInternalChild(child);
        }
    }
}
