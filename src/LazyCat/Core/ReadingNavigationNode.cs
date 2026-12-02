namespace LazyCat.Core;

// Describes a target without coercing chapter links or text anchors into page numbers.
public abstract record ReadingDestination
{
    public sealed record Page(int Index) : ReadingDestination;
    public sealed record Resource(string Path) : ReadingDestination;
}
public sealed class ReadingNavigationNode<TTarget>(string title, TTarget? target, IReadOnlyList<ReadingNavigationNode<TTarget>> children)
{
    public string Title { get; } = string.Join(" ",title.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
    public TTarget? Target { get; } = target;
    public IReadOnlyList<ReadingNavigationNode<TTarget>> Children { get; } = children.ToArray();
    public bool IsExpanded { get; set; } = true;
}
