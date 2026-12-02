using System.ComponentModel;
using LazyCat.Core;
using LazyCat.Services;
using Avalonia.Media;
using Avalonia;

namespace LazyCat;

public sealed class FolderNode : INotifyPropertyChanged
{
    private readonly ContentSources sources;
    private readonly CancellationToken lifetime;
    private readonly FolderTreeIcon treeIcon;
    private Task? loadTask;
    private CancellationTokenSource? expansionCancellation;
    private int treeDepth;
    public int TreeDepth
    {
        get => treeDepth;
        internal set
        {
            if (treeDepth == value) return;
            treeDepth = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TreeIndent)));
        }
    }
    public Thickness TreeIndent => new(TreeDepth * 16, 0, 0, 0);
    public bool HasExpander => !IsSection && !IsPlaceholder && Children.Count > 0;
    public string ExpansionGlyph => IsExpanded ? "⌄" : "›";
    private int generation;
    public int LoadAttempt => generation;
    public bool HasLoaded => loaded;
    public Exception? LoadException { get; private set; }
    private bool isExpanded;
    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (isExpanded == value) return;
            isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ExpansionGlyph)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name { get; }
    public bool IsPlaceholder { get; }
    public bool IsSection { get; }
    public ContentLocation Location { get; }
    public Geometry? IconData => OperatingSystem.IsWindows() && IsDriveRoot ? null : treeIcon.Data;
    public bool IsArchiveRoot => Location.MemberPath == "";
    public bool IsDriveRoot => Location.IsLocal && FileOrdering.PathComparer.Equals(
        Path.TrimEndingDirectorySeparator(Location.FilePath),
        Path.TrimEndingDirectorySeparator(Path.GetPathRoot(Location.FilePath) ?? ""));
    public double SystemIconOpacity => OperatingSystem.IsMacOS() ? 0 : 1;
    public double IconMaskOpacity => OperatingSystem.IsMacOS() ? 1 : 0;
    public string? TreeToolTip => LoadError ?? (OperatingSystem.IsMacOS() && Location.IsLocal && !IsSection && !IsPlaceholder
        ? $"{treeIcon.Description}\n{Location.FilePath}" : null);
    public string? LoadError { get; private set; }
    public IReadOnlyList<FolderNode> Children { get; private set; } = Array.Empty<FolderNode>();
    private bool loaded;
    public FolderNode(string name, ContentLocation location, ContentSources sources,
        CancellationToken lifetime = default, bool placeholder = false, bool section = false)
    {
        Name = name;
        IsPlaceholder = placeholder;
        IsSection = section;
        Location = location;
        if (!placeholder) ResourceBudget.Shared.Track(this, "tree-nodes", 768L + name.Length * 2L + location.FilePath.Length * 2L);
        treeIcon = IsArchiveRoot ? FolderTreeIcons.Archive
            : IsDriveRoot ? FolderTreeIcons.Disk
            : OperatingSystem.IsMacOS() && location.IsLocal && !section && !placeholder
            ? FolderTreeIcons.ForMacPath(location.FilePath, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            : FolderTreeIcons.Folder;
        this.sources = sources;
        this.lifetime = lifetime;
        if (section) { loaded = true; isExpanded = true; }
        else if (!placeholder) Children = new[] { new FolderNode("加载中…", location, sources, lifetime, true) };
    }
    public void SetSectionChildren(IReadOnlyList<FolderNode> children)
    {
        if (!IsSection) throw new InvalidOperationException("Only sidebar sections have fixed children.");
        if (Children.SequenceEqual(children)) return;
        Children = children;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Children)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasExpander)));
    }
    public Task LoadChildrenAsync()
    {
        if (IsSection || IsPlaceholder || loaded || lifetime.IsCancellationRequested) return Task.CompletedTask;
        if (loadTask is { IsCompleted: false } && expansionCancellation?.IsCancellationRequested != true) return loadTask;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        expansionCancellation = cancellation;
        return loadTask = LoadExpansionAsync(++generation, cancellation);
    }
    private async Task LoadExpansionAsync(int attempt, CancellationTokenSource cancellation)
    {
        try { await LoadChildrenCoreAsync(attempt, cancellation.Token); }
        finally
        {
            if (ReferenceEquals(expansionCancellation, cancellation)) expansionCancellation = null;
            cancellation.Dispose();
        }
    }
    public void CancelPendingExpansion() => expansionCancellation?.Cancel();
    public bool ReleaseCollapsedChildren(FolderNode? selection)
    {
        if (IsSection || IsPlaceholder || IsExpanded || !loaded) return false;
        var pending = new Stack<FolderNode>(Children);
        var descendants = new List<FolderNode>();
        while (pending.TryPop(out var child))
        {
            if (ReferenceEquals(child, selection)) return false;
            descendants.Add(child);
            foreach (var nested in child.Children) if (!nested.IsPlaceholder) pending.Push(nested);
        }
        CancelPendingExpansion(); generation++;
        foreach (var child in descendants) { child.CancelPendingExpansion(); child.generation++; }
        loaded = false;
        SetPlaceholder("加载中…");
        return true;
    }
    public Task RefreshLoadedAsync(CancellationToken token) => RefreshRootsAsync([this], token);

    public static async Task RefreshRootsAsync(IEnumerable<FolderNode> roots, CancellationToken token)
    {
        // Four consumers for the entire traversal, rather than one Task per
        // loaded branch at every depth. Waiting I/O still counts as in flight.
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var queue = System.Threading.Channels.Channel.CreateUnbounded<FolderNode>();
        var pending = 0;
        foreach (var root in roots) { pending++; queue.Writer.TryWrite(root); }
        if (pending == 0) queue.Writer.TryComplete();
        async Task RefreshWorker()
        {
            try
            {
                await foreach (var node in queue.Reader.ReadAllAsync(cancellation.Token))
                {
                    if (node.IsSection || node.loaded || node.IsExpanded)
                    {
                        if (!node.IsSection)
                        {
                            node.CancelPendingExpansion(); node.loaded = false;
                            var attempt = ++node.generation;
                            node.loadTask = node.LoadChildrenCoreAsync(attempt, cancellation.Token);
                            await node.loadTask;
                        }
                        cancellation.Token.ThrowIfCancellationRequested();
                        foreach (var child in node.Children)
                        {
                            if (!node.IsSection && !child.HasLoaded && !child.IsExpanded) continue;
                            Interlocked.Increment(ref pending); queue.Writer.TryWrite(child);
                        }
                    }
                    if (Interlocked.Decrement(ref pending) == 0) queue.Writer.TryComplete();
                }
            }
            catch
            {
                cancellation.Cancel(); queue.Writer.TryComplete(); throw;
            }
        }
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RefreshWorker()));
    }
    public async Task<FolderNode> GetNavigationChildAsync(ContentLocation location)
    {
        await LoadChildrenAsync();
        var child = Children.FirstOrDefault(node => node.Location.Matches(location));
        if (child is not null) return child;
        // A picker can explicitly open a hidden/new folder not present in the cached listing.
        child = new FolderNode(location.IsLocal ? Path.GetFileName(Path.TrimEndingDirectorySeparator(location.FilePath))
            : ZipContentSource.Name(location), location, sources, lifetime);
        Children = Children.Where(node => !node.IsPlaceholder).Append(child)
            .OrderBy(node => node.IsArchiveRoot)
            .ThenBy(node => node.Name, Comparer<string>.Create(FileOrdering.CompareNames)).ToArray();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Children)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasExpander)));
        return child;
    }
    private async Task LoadChildrenCoreAsync(int attempt, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
        token = linked.Token;
        try
        {
            LoadError = null;
            LoadException = null;
            if (Children.All(child => child.IsPlaceholder)) SetPlaceholder("加载中…");
            var entries = await sources.Resolve(Location).ListAsync(Location, token, directoriesOnly: true);
            var previousChildren = Children;
            var children = await Task.Run(() =>
            {
                var existing = new Dictionary<ContentLocation, FolderNode>();
                foreach (var child in previousChildren)
                { token.ThrowIfCancellationRequested(); if (!child.IsPlaceholder) existing.Add(child.Location, child); }
                var listed = entries.Select(entry => entry.Location).ToHashSet();
                // Explicit navigation may have added hidden ancestors (for example /var on Mac).
                // Keep those existing nodes so refresh retains their expanded, loaded descendants.
                var result = new List<FolderNode>(entries.Count);
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    result.Add(existing.GetValueOrDefault(entry.Location) ?? new FolderNode(entry.DisplayName, entry.Location, sources, lifetime));
                }
                foreach (var node in existing.Values)
                {
                    token.ThrowIfCancellationRequested();
                    if (!listed.Contains(node.Location) && IsExistingHiddenDirectory(node)) result.Add(node);
                }
                CancellableStableSort.Sort(result, (left, right) => left.IsArchiveRoot == right.IsArchiveRoot
                    ? FileOrdering.CompareNames(left.Name, right.Name) : left.IsArchiveRoot ? 1 : -1, token);
                return result.ToArray();
            }, token);
            token.ThrowIfCancellationRequested();
            if (attempt != generation) return;
            Children = children;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Children)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasExpander)));
            loaded = true;
            LoadError = null;
            LoadException = null;
        }
        catch (OperationCanceledException)
        {
            if (attempt != generation || lifetime.IsCancellationRequested) return;
            LoadError = "加载已取消，收起后重新展开可重试。";
            if (Children.All(child => child.IsPlaceholder)) SetPlaceholder("加载已取消，收起后重试");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        {
            if (attempt != generation) return;
            LoadError = ex.Message;
            LoadException = ex;
            if (Children.All(child => child.IsPlaceholder)) SetPlaceholder("无法读取，收起后重试");
        }
        finally
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LoadError)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TreeToolTip)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasExpander)));
        }
    }
    private static bool IsExistingHiddenDirectory(FolderNode node)
    {
        if (!node.Location.IsLocal) return false;
        try
        {
            var directory = new DirectoryInfo(node.Location.FilePath);
            return directory.Exists && !MacFileSystem.IsPackage(directory.FullName) && !FileOrdering.IsVisible(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
    private void SetPlaceholder(string text)
    {
        Children = new[] { new FolderNode(text, Location, sources, lifetime, placeholder: true) { LoadError = LoadError } };
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Children)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasExpander)));
    }
}
