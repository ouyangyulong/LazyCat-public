using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LazyCat.Core;
using Microsoft.Win32.SafeHandles;

namespace LazyCat.Services;

/// <summary>User-scoped process ownership and activation; no persistent lock file.</summary>
public sealed class SingleInstanceCoordinator : IDisposable
{
    private readonly Mutex mutex;
    private readonly string pipeName;
    private readonly string? legacyPipeName;
    private readonly SafeFileHandle? macLock;
    private readonly CancellationTokenSource stop = new();
    private readonly object gate = new();
    private Action? activation;
    private bool pending;
    private readonly Task? listener;
    public bool IsPrimary { get; }

    public SingleInstanceCoordinator(string applicationId = "LazyCat.Reader")
    {
        // Installed readers share the previous activation protocol during upgrades.
        var portableRoot = applicationId == "LazyCat.Reader" ? ProjectStorage.PortableDirectory : null;
        var existingReader = portableRoot is null && applicationId is "LazyCat.Reader" or "Book.Reader";
        var protocolId = existingReader ? "Book.Reader" : applicationId;
        var protocolName = existingReader ? "Book" : "LazyCat";
        var identity = protocolId + "|" + Environment.UserName + "|" + Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (portableRoot is not null) identity += "|" + portableRoot.ToUpperInvariant();
        var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24];
        var relativePipeName = protocolName + ".Activate." + suffix;
        pipeName = relativePipeName;

        // Keep the named mutex for compatibility with earlier builds launched in the same environment.
        mutex = new Mutex(false, protocolName + ".Instance." + suffix);
        bool ownsMutex;
        try { ownsMutex = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                var directory = MacSingleInstanceLock.GetDirectory(protocolId, protocolName);
                pipeName = Path.Combine(directory, "activate");
                if (ownsMutex) macLock = MacSingleInstanceLock.TryAcquire(directory);
                else legacyPipeName = relativePipeName;
            }
            catch
            {
                if (ownsMutex) mutex.ReleaseMutex();
                mutex.Dispose();
                throw;
            }

            if (ownsMutex && macLock is null) mutex.ReleaseMutex();
            IsPrimary = macLock is not null;
        }
        else IsPrimary = ownsMutex;

        if (IsPrimary) listener = ListenAsync();
    }

    public void SetActivationHandler(Action handler)
    {
        bool notify;
        lock (gate) { activation = handler; notify = pending; pending = false; }
        if (notify) handler();
    }

    public async Task<bool> NotifyPrimaryAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        if (legacyPipeName is null)
            return await SendActivationAsync(pipeName, timeout.Token).ConfigureAwait(false);

        var current = SendActivationAsync(pipeName, timeout.Token);
        var legacy = SendActivationAsync(legacyPipeName, timeout.Token);
        var first = await Task.WhenAny(current, legacy).ConfigureAwait(false);
        var other = first == current ? legacy : current;
        if (!await first.ConfigureAwait(false)) return await other.ConfigureAwait(false);
        await timeout.CancelAsync().ConfigureAwait(false);
        await other.ConfigureAwait(false);
        return true;
    }

    private static async Task<bool> SendActivationAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(client, leaveOpen: true);
            using var writer = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
            var pid = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (!int.TryParse(pid, out var processId)) return false;
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(processId);
            await writer.WriteLineAsync("activate".AsMemory(), cancellationToken).ConfigureAwait(false);
            return await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) == "ok";
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            return false;
        }
    }

    private async Task ListenAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                request.CancelAfter(TimeSpan.FromSeconds(5));
                using var reader = new StreamReader(server, leaveOpen: true);
                using var writer = new StreamWriter(server, leaveOpen: true) { AutoFlush = true };
                await writer.WriteLineAsync(Environment.ProcessId.ToString().AsMemory(), request.Token).ConfigureAwait(false);
                if (await reader.ReadLineAsync(request.Token).ConfigureAwait(false) != "activate") continue;
                Action? handler;
                lock (gate) { handler = activation; if (handler is null) pending = true; }
                handler?.Invoke();
                await writer.WriteLineAsync("ok".AsMemory(), request.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { await Task.Delay(50, stop.Token).ConfigureAwait(false); }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        try { listener?.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        finally
        {
            if (IsPrimary) mutex.ReleaseMutex(); // Released on the same STA thread that acquired it.
            macLock?.Dispose();
            mutex.Dispose();
            stop.Dispose();
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
