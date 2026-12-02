using System.Runtime.InteropServices;
using Avalonia.Threading;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using LazyCat.Core;

namespace LazyCat.Services;

internal static class WindowsMediaSupport
{
    private static readonly object gate = new();
    private static readonly Dictionary<string, (SourceVersion Stamp, bool Playable)> cache = new(FileOrdering.PathComparer);

    internal static async Task<bool> ReadAsync(ContentLocation location, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() || !location.IsLocal || !FileFormats.IsMedia(location.FilePath)
            || !WindowsVolumes.CanReadInBackground(location.FilePath)
            || FileAvailability.Read(location.FilePath) is not { CanPreview: true, Managed: false }) return false;
        var stamp = ContentDisplayIssues.Capture(location);
        if (!stamp.Exists) return false;
        lock (gate) if (cache.TryGetValue(location.FilePath, out var hit) && hit.Stamp == stamp) return hit.Playable;
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.NativePreview, token);
        FileStream? resident = null;
        WindowsMediaEngine? probe = null;
        IntPtr probeWindow = IntPtr.Zero;
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var supported = false;
        var completed = false;
        var definitive = false;
        try
        {
            resident = await Task.Run(() => WindowsBackgroundRead.OpenForNativePreview(location.FilePath), token).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!FileAvailability.CanPreviewPath(location.FilePath)) { result.TrySetResult(false); return; }
                // Match the real renderer. Frame-server mode can reject a codec
                // that the HWND playback path can use successfully.
                var parent = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?
                    .MainWindow?.TryGetPlatformHandle()?.Handle ?? new IntPtr(-3);
                if (parent == IntPtr.Zero) parent = new IntPtr(-3);
                // Hidden child/message-only windows cannot become an independent
                // foreground window when a media renderer is created or released.
                probeWindow = CreateWindowEx(0x08000000, "STATIC", "", 0x40000000, 0, 0, 16, 16,
                    parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (probeWindow == IntPtr.Zero) { result.TrySetResult(false); return; }
                probe = new WindowsMediaEngine(probeWindow);
                probe.SetMuted(true);
                probe.Changed += (kind, _, code) =>
                {
                    if (kind is 5 or 1014)
                    {
                        definitive = code is unchecked((int)0xc00d36c4) or unchecked((int)0xc00d5212);
                        result.TrySetResult(false);
                    }
                    else if (kind is 12 or 13 or 14)
                    {
                        definitive = true;
                        result.TrySetResult(probe.HasAudio || probe.HasVideo);
                    }
                };
                probe.Open(location.FilePath, autoPlay: false);
            }, DispatcherPriority.Background, token);
            supported = await result.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            completed = true;
        }
        catch (TimeoutException) { } // A temporary slow check is not cached as unsupported.
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or IOException or UnauthorizedAccessException)
        { System.Diagnostics.Trace.WriteLine("Windows media capability: " + ex.Message); }
        finally
        {
            // Retain admission and budget until native work has actually shut down.
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    probe?.Dispose();
                    if (probeWindow != IntPtr.Zero) DestroyWindow(probeWindow);
                });
            }
            finally { resident?.Dispose(); }
        }
        token.ThrowIfCancellationRequested();
        if (ContentDisplayIssues.Capture(location) != stamp) return false;
        if (completed && definitive) lock (gate)
        {
            if (cache.Count >= 256) cache.Remove(cache.Keys.First());
            cache[location.FilePath] = (stamp, supported);
        }
        return supported;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint ex, string cls, string text,
        uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
}
