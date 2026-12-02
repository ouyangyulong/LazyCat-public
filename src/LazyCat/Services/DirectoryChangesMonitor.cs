using System.Threading.Channels;

namespace LazyCat.Services;

// Events invalidate a directory snapshot, not one UI item per OS notification.
// A bounded channel coalesces bursts and an overflow requests the same rescan.
public sealed class DirectoryChangesMonitor : IDisposable
{
    private readonly Channel<bool> signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private readonly CancellationTokenSource cancellation = new();
    private readonly FileSystemWatcher watcher;
    private int disposed;
    public DirectoryChangesMonitor(string path, Action changed, bool recursive = false)
    {
        watcher = new FileSystemWatcher(path)
        {
            IncludeSubdirectories = recursive,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
        };
        watcher.Created += Signal; watcher.Deleted += Signal; watcher.Changed += Signal; watcher.Renamed += Signal;
        watcher.Error += (_, _) => signals.Writer.TryWrite(true);
        try { watcher.EnableRaisingEvents = true; }
        catch { watcher.Dispose(); cancellation.Dispose(); signals.Writer.TryComplete(); throw; }
        _ = ObserveAsync(changed, cancellation.Token);
    }
    private void Signal(object sender, FileSystemEventArgs args) => signals.Writer.TryWrite(true);
    private async Task ObserveAsync(Action changed, CancellationToken token)
    {
        try
        {
            await foreach (var signal in signals.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                await Task.Delay(350, token).ConfigureAwait(false);
                while (signals.Reader.TryRead(out _)) { }
                if (!token.IsCancellationRequested) changed();
            }
        }
        catch (OperationCanceledException) { }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        watcher.Dispose(); cancellation.Cancel(); signals.Writer.TryComplete();
        // The observer owns its cached token; cancelling is sufficient to drain it.
        cancellation.Dispose();
    }
}
