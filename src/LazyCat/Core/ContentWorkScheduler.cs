using System.Diagnostics;

namespace LazyCat.Core;

// Priorities describe the consumer, not the file extension. A prefetched resource
// can become the visible target without being decoded or charged twice.
public enum ContentWorkPriority { Reading, Visible, Background, Prefetch, Animation }
public enum ContentWorkLane { Pixels, Archive, Icons, Thumbnails, Document, Text, WebResource, NativePreview, Metadata, Directory, DocumentWorker,
    PreviewValidation, LargePreviewValidation, CachedPreviewPixels, PreviewPixels, PreviewArchive, PreviewEncoding }

public sealed class ContentWorkUrgency(ContentWorkPriority priority)
{
    private readonly object gate = new();
    private ContentWorkPriority value = priority;
    private Action? changed;
    public ContentWorkPriority Priority { get { lock (gate) return value; } }
    public void Promote(ContentWorkPriority priority = ContentWorkPriority.Reading)
    {
        Action? notify;
        lock (gate)
        {
            if (priority >= value) return;
            value = priority; notify = changed;
        }
        notify?.Invoke();
    }
    internal IDisposable Subscribe(Action action)
    {
        lock (gate) changed += action;
        action(); // Promotion may have happened before subscription.
        return new ContentWorkScope(() => { lock (gate) changed -= action; });
    }
}

public sealed record ContentWorkStatistics(string Lane, int Capacity, int Active, int Waiting,
    long Started, long Completed, long CancelledWaiting, long WaitMilliseconds, long MaximumWaitMilliseconds,
    IReadOnlyDictionary<ContentWorkPriority, int> Queued);

// One application-wide admission policy with independent resource lanes. Do not
// wrap a whole document in Pixels: archive preparation precedes pixel admission,
// and native UI work must retain the caller's dispatcher. A permit is held until
// the real producer returns, even if the consumer has stopped waiting.
public sealed class ContentWorkScheduler
{
    public static ContentWorkScheduler Shared { get; } = new();
    private static readonly AsyncLocal<ContentWorkUrgency?> current = new();
    public static ContentWorkUrgency? CurrentUrgency => current.Value;
    public static IDisposable Use(ContentWorkUrgency urgency)
    {
        var previous = current.Value; current.Value = urgency;
        return new ContentWorkScope(() => current.Value = previous);
    }
    public static IDisposable Use(ContentWorkPriority priority) => Use(new ContentWorkUrgency(priority));
    private readonly Dictionary<ContentWorkLane, ContentWorkGate> lanes = new()
    {
        [ContentWorkLane.Pixels] = new(1, "pixels"),
        [ContentWorkLane.Archive] = new(1, "archive"),
        [ContentWorkLane.Icons] = new(2, "icons"),
        [ContentWorkLane.Thumbnails] = new(2, "thumbnails"),
        [ContentWorkLane.Document] = new(1, "document"),
        [ContentWorkLane.DocumentWorker] = new(3, "document-worker"),
        [ContentWorkLane.Text] = new(2, "text"),
        [ContentWorkLane.WebResource] = new(2, "web-resource"),
        [ContentWorkLane.NativePreview] = new(2, "native-preview"),
        [ContentWorkLane.Metadata] = new(2, "metadata"),
        [ContentWorkLane.Directory] = new(2, "directory"),
        [ContentWorkLane.PreviewValidation] = new(2, "preview-validation"),
        [ContentWorkLane.LargePreviewValidation] = new(1, "large-preview-validation"),
        [ContentWorkLane.CachedPreviewPixels] = new(2, "cached-preview-pixels"),
        [ContentWorkLane.PreviewPixels] = new(1, "preview-pixels"),
        [ContentWorkLane.PreviewArchive] = new(1, "preview-archive"),
        [ContentWorkLane.PreviewEncoding] = new(1, "preview-encoding")
    };
    public ValueTask<IDisposable> EnterAsync(ContentWorkLane lane, CancellationToken token = default,
        ContentWorkPriority fallback = ContentWorkPriority.Reading, ContentWorkUrgency? urgency = null) =>
        lanes[lane].EnterAsync(token, urgency ?? CurrentUrgency ?? new(fallback));
    public IReadOnlyList<ContentWorkStatistics> Snapshot() => lanes.Values.Select(g => g.Snapshot()).ToArray();
    public void SetPreviewConcurrency(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        // Change real processing stages together, rather than just admitting
        // more outer tasks into fixed one/two-slot queues. Reading keeps its
        // own lanes; costly archive replay retains its existing hard admission.
        foreach (var lane in new[] { ContentWorkLane.Thumbnails, ContentWorkLane.PreviewValidation,
            ContentWorkLane.LargePreviewValidation, ContentWorkLane.CachedPreviewPixels,
            ContentWorkLane.PreviewPixels, ContentWorkLane.PreviewArchive, ContentWorkLane.PreviewEncoding }) lanes[lane].SetCapacity(capacity);
    }
}

internal sealed class ContentWorkScope(Action release) : IDisposable
{
    private Action? release = release;
    public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
}

// Also used for per-document serialization. No separate SemaphoreSlim/FIFO
// implementation is needed by a format adapter.
internal sealed class ContentWorkGate(int capacity, string name)
{
    private int capacity = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));
    private readonly object gate = new();
    private readonly LinkedList<Pending> waiting = new();
    private int active;
    private long started, completed, cancelled, totalWait, maximumWait;
    public void SetCapacity(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        lock (gate) { capacity = value; DrainLocked(); }
    }
    private sealed class Pending(ContentWorkUrgency urgency)
    {
        public ContentWorkUrgency Urgency { get; } = urgency;
        public long Queued { get; } = Stopwatch.GetTimestamp();
        public TaskCompletionSource<IDisposable> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    public ValueTask<IDisposable> EnterAsync(CancellationToken token, ContentWorkUrgency urgency)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (active < capacity && waiting.Count == 0)
            {
                active++; started++;
                return ValueTask.FromResult<IDisposable>(new ContentWorkScope(Release));
            }
            var node = waiting.AddLast(new Pending(urgency));
            return WaitAsync(node, token);
        }
    }
    private async ValueTask<IDisposable> WaitAsync(LinkedListNode<Pending> node, CancellationToken token)
    {
        using var promotion = node.Value.Urgency.Subscribe(Drain);
        using var cancellation = token.Register(() =>
        {
            lock (gate)
            {
                // Once admitted the producer owns the permit. Cancellation must
                // never strand it between dequeue and continuation resumption.
                if (node.List is null) return;
                waiting.Remove(node); cancelled++;
                node.Value.Completion.TrySetCanceled(token);
                DrainLocked();
            }
        });
        var permit = await node.Value.Completion.Task.ConfigureAwait(false);
        if (token.IsCancellationRequested) { permit.Dispose(); token.ThrowIfCancellationRequested(); }
        return permit;
    }
    private void Drain() { lock (gate) DrainLocked(); }
    private void DrainLocked()
    {
        while (active < capacity && waiting.Count > 0)
        {
            var next = waiting.First!;
            for (var node = next.Next; node is not null; node = node.Next)
                if (node.Value.Urgency.Priority < next.Value.Urgency.Priority) next = node;
            waiting.Remove(next);
            var elapsed = (long)Stopwatch.GetElapsedTime(next.Value.Queued).TotalMilliseconds;
            totalWait += elapsed; maximumWait = Math.Max(maximumWait, elapsed);
            active++; started++;
            next.Value.Completion.SetResult(new ContentWorkScope(Release));
        }
    }
    private void Release()
    {
        lock (gate) { active--; completed++; DrainLocked(); }
    }
    public ContentWorkStatistics Snapshot()
    {
        lock (gate) return new(name, capacity, active, waiting.Count, started, completed, cancelled, totalWait, maximumWait,
            waiting.GroupBy(p => p.Urgency.Priority).ToDictionary(p => p.Key, p => p.Count()));
    }
}
