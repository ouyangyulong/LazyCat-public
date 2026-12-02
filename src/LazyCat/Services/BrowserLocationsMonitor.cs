using System.Diagnostics;
using Avalonia.Threading;

namespace LazyCat.Services;

// Only enumerate sidebar locations, never scan directory contents or reload the reader.
public sealed class BrowserLocationsMonitor : IDisposable
{
    private readonly Func<IReadOnlyList<BrowserLocation>> read;
    private readonly Action<IReadOnlyList<BrowserLocation>> apply;
    private readonly TimeSpan interval;
    private readonly CancellationTokenSource cancellation = new();
    private IReadOnlyList<BrowserLocation> previous;
    private bool started;
    private bool disposed;
    private readonly bool customInterval;
    private readonly SemaphoreSlim changes = new(0, 1);
    private IDisposable? notifications;

    public BrowserLocationsMonitor(IReadOnlyList<BrowserLocation> initial,
        Func<IReadOnlyList<BrowserLocation>> read, Action<IReadOnlyList<BrowserLocation>> apply,
        TimeSpan? interval = null)
    {
        previous = initial.ToArray();
        this.read = read;
        this.apply = apply;
        this.interval = interval ?? TimeSpan.FromSeconds(2);
        customInterval = interval is not null;
    }

    public void Start()
    {
        if (started || disposed) return;
        started = true;
        if (!customInterval) notifications = MacVolumeNotifications.TrySubscribe(() =>
        { try { if (changes.CurrentCount == 0) changes.Release(); } catch (ObjectDisposedException) { } });
        _ = ObserveAsync(cancellation.Token);
    }

    private async Task ObserveAsync(CancellationToken token)
    {
        try
        {
            while (true)
            {
                // Keep a slow reconciliation for favorites/provider changes and missed events.
                await changes.WaitAsync(notifications is null ? interval : TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                IReadOnlyList<BrowserLocation> locations;
                try { locations = (await Task.Run(read, token).ConfigureAwait(false)).ToArray(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    Trace.WriteLine($"Sidebar locations unavailable: {ex.Message}");
                    continue; // Keep the last good tree and retry on the next tick.
                }
                token.ThrowIfCancellationRequested();
                if (previous.SequenceEqual(locations)) continue;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested) return;
                    apply(locations);
                    previous = locations;
                });
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        notifications?.Dispose(); notifications = null;
        cancellation.Cancel();
        cancellation.Dispose();
    }
}
