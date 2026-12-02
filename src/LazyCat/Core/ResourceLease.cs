namespace LazyCat.Core;

// Owns one resource and its budget reservation. Shared cache references still
// use cache leases; this owner must not be duplicated for the same allocation.
public sealed class ResourceLease<T> : IDisposable where T : class
{
    private T? value;
    private readonly IDisposable reservation;
    private readonly Action<T> release;
    private ResourceLease(T value, IDisposable reservation, Action<T> release)
    { this.value=value; this.reservation=reservation; this.release=release; }
    public T Value => Volatile.Read(ref value) ?? throw new ObjectDisposedException(nameof(ResourceLease<T>));
    public static ResourceLease<T> Create(Func<T> create, Action<T> release, string category, long bytes,
        ResourceBudget? budget=null, bool background=false)
    {
        var reservation=(budget??ResourceBudget.Shared).Reserve(category,bytes,background);
        try { return new(create()??throw new InvalidOperationException("Resource factory returned null."),reservation,release); }
        catch { reservation.Dispose(); throw; }
    }
    public void Dispose()
    {
        var resource=Interlocked.Exchange(ref value,null);
        if(resource is null)return;
        try { release(resource); }
        finally { reservation.Dispose(); }
    }
}

// A slot covers reading AND decoding, including buffers waiting for decoding.
public sealed class ResourceLoadGate(int capacity)
{
    private readonly ContentWorkGate admission=new(capacity,"local");
    public Task<IDisposable> EnterAsync(CancellationToken token=default) =>
        admission.EnterAsync(token,ContentWorkScheduler.CurrentUrgency??new(ContentWorkPriority.Reading)).AsTask();
}
