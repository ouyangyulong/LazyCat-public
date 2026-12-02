namespace LazyCat.Core;

// Each independent activity owns a scope. A replacement invalidates the old
// activity; disposing an old result cannot cancel the replacement.
public sealed class LatestOperationScope : IDisposable
{
    private Operation? current;
    public sealed class Operation : IDisposable
    {
        private readonly CancellationTokenSource cancellation;
        private int disposed;
        public CancellationToken Token { get; }
        internal Operation(CancellationToken lifetime)
        {
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            Token = cancellation.Token;
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { cancellation.Cancel(); }
            finally { cancellation.Dispose(); }
        }
    }
    public Operation Begin(CancellationToken lifetime = default)
    {
        var next = new Operation(lifetime);
        Interlocked.Exchange(ref current, next)?.Dispose();
        return next;
    }
    public bool IsCurrent(Operation operation) => ReferenceEquals(Volatile.Read(ref current), operation);
    public bool CanPublish(Operation operation) => IsCurrent(operation) && !operation.Token.IsCancellationRequested;
    public void ThrowIfNotCurrent(Operation operation)
    {
        operation.Token.ThrowIfCancellationRequested();
        if (!IsCurrent(operation)) throw new OperationCanceledException(operation.Token);
    }
    public void Complete(Operation operation)
    {
        Interlocked.CompareExchange(ref current, null, operation);
        operation.Dispose();
    }
    public void Cancel() => Interlocked.Exchange(ref current, null)?.Dispose();
    public void Dispose() => Cancel();
}
