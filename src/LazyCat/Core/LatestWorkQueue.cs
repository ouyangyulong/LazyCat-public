namespace LazyCat.Core;

// A replaceable activity is serialized as well as cancelled. Replacement waits
// for the actual old producer to return; it cannot overlap a non-cancellable
// native/layout mutation. Call on the owning UI thread (or another single actor).
public sealed class LatestWorkQueue : IDisposable
{
    private Func<CancellationToken, Task>? pending;
    private CancellationTokenSource? active;
    private TaskCompletionSource<bool>? completion;
    public Task WhenIdle => completion?.Task ?? Task.CompletedTask;
    public Task Replace(Func<CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        pending = work;
        active?.Cancel();
        if (completion is not null) return completion.Task;
        var next = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        completion = next;
        _ = DrainAsync(next);
        return next.Task;
    }
    private async Task DrainAsync(TaskCompletionSource<bool> owner)
    {
        Exception? failure = null;
        // Coalesce synchronous setting/viewport events before reading their values.
        await Task.Yield();
        while (pending is { } work)
        {
            pending = null;
            using var cancellation = new CancellationTokenSource();
            active = cancellation;
            try { await work(cancellation.Token); failure = null; }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { failure = null; }
            catch (Exception error) { failure = error; }
            finally { active = null; }
        }
        if (ReferenceEquals(completion, owner)) completion = null;
        if (failure is null) owner.TrySetResult(true); else owner.TrySetException(failure);
    }
    public void Cancel() { pending = null; active?.Cancel(); }
    public void Dispose() => Cancel();
}

// Relative moves are ordered commands, not replaceable settings. Keep direction
// changes: at a book boundary +,+,- differs from the net sum +. The rendering
// adapter may batch consecutive equal directions without drawing every target.
public sealed class ReadingTurnQueue
{
    private readonly LinkedList<int> batches = new();
    private long lastInput;
    public bool HasPending => batches.Count > 0;
    public int Direction => batches.First is { } first ? Math.Sign(first.Value) : 0;
    public void Enqueue(int direction)
    {
        direction = Math.Sign(direction);
        if (direction == 0) return;
        lastInput=System.Diagnostics.Stopwatch.GetTimestamp();
        if (batches.Last is { } last && Math.Sign(last.Value) == direction && Math.Abs((long)last.Value) < int.MaxValue)
            last.Value += direction;
        else batches.AddLast(direction);
    }
    // Check against settled pages before generating a preview. Drop only leading
    // blocked commands; later opposite moves still apply in their original order.
    public void SkipUnavailable(bool canPrevious, bool canNext)
    {
        while (batches.First is { } first && !(first.Value > 0 ? canNext : canPrevious))
            batches.RemoveFirst();
    }
    public int TakeBatch()
    {
        if (batches.First is not { } next) return 0;
        batches.RemoveFirst(); return next.Value;
    }
    public int TakeStep()
    {
        if (batches.First is not { } next) return 0;
        var direction = Math.Sign(next.Value);
        next.Value -= direction;
        if (next.Value == 0) batches.RemoveFirst();
        return direction;
    }
    public IReadOnlyList<int> TakeAll()
    {var result=batches.ToArray();batches.Clear();return result;}
    public void Clear() => batches.Clear();
    public async Task WaitForQuietAsync(CancellationToken token)
    {
        while(true)
        {
            token.ThrowIfCancellationRequested();
            var remaining=PageTurnController.InputDelayMilliseconds-System.Diagnostics.Stopwatch.GetElapsedTime(lastInput).TotalMilliseconds;
            if(remaining<=0)return;
            await Task.Delay(TimeSpan.FromMilliseconds(remaining),token);
        }
    }
}
