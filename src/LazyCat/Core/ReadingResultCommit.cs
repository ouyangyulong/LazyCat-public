namespace LazyCat.Core;

// Capture on the owning UI thread before asynchronous preparation. The predicate
// must cover the source and relevant request/layout identity, not just a token.
// Publication is synchronous: no await between validation and state replacement.
// This is a validity/ownership boundary, not a rollback transaction or a renderer.
public sealed class ReadingResultCommit(Func<bool> isCurrent, CancellationToken token = default)
{
    public bool CanCommit => !token.IsCancellationRequested && isCurrent();
    public bool TryCommit(Action publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        if(!CanCommit)return false;
        publish();return true;
    }
    // Rejected prepared resources belong to their producer. Accepted resources
    // transfer at entry to publish, whose implementation owns failure cleanup too.
    public bool TryCommit<T>(T prepared, Action<T> publish, Action<T> discard)
    {
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(discard);
        if(!CanCommit){discard(prepared);return false;}
        publish(prepared);return true;
    }
}
