using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace LazyCat.Controls;

// Directory data remains hierarchical; only expanded rows participate in one virtualized list.
public sealed class VirtualFolderTree : ListBox, IDisposable
{
    protected override Type StyleKeyOverride => typeof(ListBox);
    private readonly AvaloniaList<FolderNode> rows = new();
    private readonly HashSet<FolderNode> observed = new();
    private IEnumerable? roots;
    private FolderNode? selected;
    private bool applying;
    private bool queued;
    private bool disposed;
    public event Action<FolderNode>? ExpansionRequested;
    public event EventHandler<SelectionChangedEventArgs>? NodeSelectionChanged;
    public new IEnumerable Items => roots ?? Array.Empty<FolderNode>();
    public int VisibleRowCount => rows.Count;
    private long lastResourceScan = -1;
    private bool lastResourcePressure;
    public void TrimResources()
    {
        var pressure = LazyCat.Core.ResourceBudget.Shared.UnderPressure;
        var estimate = LazyCat.Core.ResourceBudget.Shared.Snapshot().GetValueOrDefault("tree-nodes");
        if (!pressure && estimate < 4096L * 768) return;
        if (pressure == lastResourcePressure && Math.Abs(estimate - lastResourceScan) < 256L * 768) return;
        lastResourcePressure = pressure; lastResourceScan = estimate;
        var pending = new Stack<FolderNode>(Items.OfType<FolderNode>());
        while (pending.TryPop(out var node))
        {
            if (node.ReleaseCollapsedChildren(selected)) continue;
            foreach (var child in node.Children) if (!child.IsPlaceholder) pending.Push(child);
        }
    }
    public new IEnumerable? ItemsSource
    {
        get => roots;
        set
        {
            if (disposed || ReferenceEquals(roots, value)) return;
            if (roots is INotifyCollectionChanged old) old.CollectionChanged -= RootsChanged;
            roots = value;
            if (roots is INotifyCollectionChanged current) current.CollectionChanged += RootsChanged;
            QueueRows();
        }
    }
    public new object? SelectedItem
    {
        get => selected;
        set
        {
            if (disposed) return;
            var next = value as FolderNode;
            if (ReferenceEquals(selected, next)) return;
            var previous = selected;
            selected = next;
            ApplySelection();
            RaiseSelection(previous, next);
        }
    }

    public VirtualFolderTree()
    {
        Classes.Add("folder-tree");
        Classes.Add("selection-list");
        Focusable = false;
        AutoScrollToSelectedItem = false;
        base.ItemsSource = rows;
        base.SelectionChanged += (_, _) =>
        {
            if (applying || disposed) return;
            var previous = selected;
            selected = base.SelectedItem as FolderNode;
            if (!ReferenceEquals(previous, selected)) RaiseSelection(previous, selected);
        };
    }

    private void RaiseSelection(FolderNode? previous, FolderNode? next) => NodeSelectionChanged?.Invoke(this,
        new SelectionChangedEventArgs(SelectingItemsControl.SelectionChangedEvent,
            previous is null ? Array.Empty<FolderNode>() : new[] { previous },
            next is null ? Array.Empty<FolderNode>() : new[] { next }));
    private void ApplySelection()
    {
        applying = true;
        try { base.SelectedItem = selected is not null && rows.Contains(selected) ? selected : null; }
        finally { applying = false; }
    }
    private void RootsChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueRows();
    private void NodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (disposed || sender is not FolderNode node) return;
        if (e.PropertyName == nameof(FolderNode.IsExpanded))
        {
            if (node.IsExpanded && !node.IsSection && !node.IsPlaceholder) ExpansionRequested?.Invoke(node);
            else if (!node.IsExpanded) node.CancelPendingExpansion();
            QueueRows();
        }
        else if (e.PropertyName == nameof(FolderNode.Children)) QueueRows();
    }
    private void QueueRows()
    {
        if (disposed || queued) return;
        queued = true;
        Dispatcher.UIThread.Post(() => { if (queued && !disposed) RebuildRows(); }, DispatcherPriority.Background);
    }
    private void RebuildRows()
    {
        queued = false;
        var next = new List<FolderNode>();
        var pending = new Stack<(FolderNode Node, int Depth)>();
        foreach (var root in Items.OfType<FolderNode>().Reverse()) pending.Push((root, 0));
        while (pending.TryPop(out var item))
        {
            item.Node.TreeDepth = item.Depth;
            next.Add(item.Node);
            if (item.Node.IsExpanded)
                foreach (var child in item.Node.Children.Reverse())
                    pending.Push((child, item.Depth + (item.Node.IsSection ? 0 : 1)));
        }
        var visible = next.ToHashSet();
        foreach (var node in observed.Where(node => !visible.Contains(node)).ToArray())
        { node.PropertyChanged -= NodeChanged; node.CancelPendingExpansion(); observed.Remove(node); }
        foreach (var node in next)
            if (observed.Add(node))
            {
                node.PropertyChanged += NodeChanged;
                if (node.IsExpanded && !node.HasLoaded && !node.IsSection && !node.IsPlaceholder)
                    ExpansionRequested?.Invoke(node);
            }

        // One range change preserves unaffected row identities and avoids thousands of UI notifications.
        var prefix = 0;
        while (prefix < rows.Count && prefix < next.Count && ReferenceEquals(rows[prefix], next[prefix])) prefix++;
        var suffix = 0;
        while (suffix < rows.Count - prefix && suffix < next.Count - prefix
            && ReferenceEquals(rows[rows.Count - suffix - 1], next[next.Count - suffix - 1])) suffix++;
        applying = true;
        try
        {
            rows.RemoveRange(prefix, rows.Count - prefix - suffix);
            rows.InsertRange(prefix, next.Skip(prefix).Take(next.Count - prefix - suffix));
            base.SelectedItem = selected is not null && visible.Contains(selected) ? selected : null;
        }
        finally { applying = false; }
    }

    public void Reveal(FolderNode node)
    {
        if (disposed) return;
        if (queued) RebuildRows();
        if (rows.Contains(node)) ScrollIntoView(node);
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; queued = false;
        if (roots is INotifyCollectionChanged collection) collection.CollectionChanged -= RootsChanged;
        foreach (var node in observed) { node.PropertyChanged -= NodeChanged; node.CancelPendingExpansion(); }
        observed.Clear(); roots = null; selected = null;
        applying = true;
        rows.Clear(); base.SelectedItem = null;
    }
}
