using System.Diagnostics;
using System.Text;

namespace LazyCat.Services;

// mdfind speaks NUL-delimited UTF-8 paths, not newline-delimited records.
// This adapter bounds the index hint only; the existing filesystem scan still
// validates candidates and fills any missing results.
internal static class MacSpotlightQuery
{
    private const int OutputLimit = 8 * 1024 * 1024;
    private const int PathLimit = 32 * 1024;
    private const int ErrorLimit = 4096;

    public static async Task<IReadOnlyList<string>> RunAsync(ProcessStartInfo start, int resultLimit,
        TimeSpan duration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new NotSupportedException("Spotlight is unavailable.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(duration);
        var output = ReadPathsAsync(process.StandardOutput.BaseStream, resultLimit, timeout.Token);
        var error = ReadErrorAsync(process.StandardError, timeout.Token);
        try
        {
            var (paths, limited) = await output.ConfigureAwait(false);
            if (limited) Stop(process);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var diagnostic = await error.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!limited && process.ExitCode != 0) throw new IOException("Spotlight: " + diagnostic);
            return paths;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new IOException("Spotlight query timed out."); }
        finally
        {
            timeout.Cancel();
            Stop(process);
            // Reap our own process, and observe both pipe readers before disposing
            // their owner. Cleanup is bounded even after the caller cancels.
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (TimeoutException) { System.Diagnostics.Trace.WriteLine("Spotlight process cleanup timed out."); }
            try { await output.ConfigureAwait(false); } catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            try { await error.ConfigureAwait(false); } catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { } // Exit raced the kill.
    }

    private static async Task<(IReadOnlyList<string> Paths, bool Limited)> ReadPathsAsync(Stream stream,
        int resultLimit, CancellationToken token)
    {
        var paths = new List<string>();
        var buffer = new byte[4096];
        var path = new byte[PathLimit];
        var pathLength = 0; var total = 0;
        var utf8 = new UTF8Encoding(false, true);
        while (true)
        {
            var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0)
            {
                if (pathLength != 0) throw new IOException("Incomplete Spotlight path.");
                return (paths, false);
            }
            for (var i = 0; i < read; i++)
            {
                token.ThrowIfCancellationRequested();
                if (++total > OutputLimit) return (paths, true);
                if (buffer[i] == 0)
                {
                    if (pathLength == 0) continue;
                    try { paths.Add(utf8.GetString(path, 0, pathLength)); }
                    catch (DecoderFallbackException ex) { throw new IOException("Invalid Spotlight path encoding.", ex); }
                    pathLength = 0;
                    if (paths.Count >= resultLimit) return (paths, true);
                }
                else
                {
                    if (pathLength == path.Length) return (paths, true);
                    path[pathLength++] = buffer[i];
                }
            }
        }
    }

    private static async Task<string> ReadErrorAsync(StreamReader reader, CancellationToken token)
    {
        var text = new StringBuilder(); var buffer = new char[1024];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
            text.Append(buffer, 0, Math.Min(read, ErrorLimit - text.Length));
        return text.ToString();
    }
}
