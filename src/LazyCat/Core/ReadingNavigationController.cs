namespace LazyCat.Core;

// UI-thread coordinator for explicit targets (page, contents, bookmark or restore).
// Position types and target resolution stay in the format adapter. Relative moves
// remain in ReadingTurnQueue and wait for WhenIdle before resolving their target.
public sealed class ReadingNavigationController(Action supersede, Func<CancellationToken,Task> settle) : IDisposable
{
    private readonly LatestWorkQueue targets = new();
    public Task WhenIdle => targets.WhenIdle;
    public Task NavigateAsync(Func<CancellationToken,Task> navigate, CancellationToken lifetime = default)
    {
        ArgumentNullException.ThrowIfNull(navigate);
        if(lifetime.IsCancellationRequested)return Task.FromCanceled(lifetime);
        // Invalidate old relative input at receipt, not after the queue yields.
        // Input received after this point belongs to the new target.
        supersede();
        return targets.Replace(async pending =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(pending,lifetime);
            var token = linked.Token;
            token.ThrowIfCancellationRequested();
            await settle(token);
            token.ThrowIfCancellationRequested();
            // Await actual completion even if the producer ignores cancellation.
            await navigate(token);
        });
    }
    public void Cancel() => targets.Cancel();
    public void Dispose() => Cancel();
}
