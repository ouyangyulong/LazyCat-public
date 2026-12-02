using System.Net;
using System.Net.Sockets;
using System.Text;
using LazyCat.Core;

namespace LazyCat.Services;

// A private, read-only loopback origin. The caller exposes explicit resources.
internal sealed class ReadingWebServer : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stopping = new();
    private readonly ResourceLoadGate requests = new(16);
    private readonly ResourceLoadGate resources = new(4);
    private readonly Func<Uri, Stream, string?, CancellationToken, Task> respond;
    private readonly ContentWorkPriority priority;
    private int disposed;

    public Uri Origin { get; }
    public Task Completion { get; }

    public ReadingWebServer(Func<Uri, Stream, string?, CancellationToken, Task> respond, ContentWorkPriority priority)
    {
        this.respond = respond;
        this.priority = priority;
        listener.Start(32);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Origin = new Uri($"http://127.0.0.1:{port}/{Guid.NewGuid():N}/");
        var token = stopping.Token;
        Completion = Task.Run(() => ServeAsync(token));
    }

    private async Task ServeAsync(CancellationToken token)
    {
        var pending = new List<Task>();
        while (!token.IsCancellationRequested)
        {
            IDisposable permit;
            try { permit = await requests.EnterAsync(token); }
            catch (OperationCanceledException) { break; }
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(token); }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException)
            { permit.Dispose(); break; }
            pending.RemoveAll(task => task.IsCompletedSuccessfully);
            pending.Add(HandleAsync(client, permit, token));
        }
        await Task.WhenAll(pending);
    }

    private async Task HandleAsync(TcpClient client, IDisposable permit, CancellationToken token)
    {
        using var urgency = ContentWorkScheduler.Use(priority);
        using (permit)
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                var stream = client.GetStream();
                var target = await ReadTargetAsync(stream, timeout.Token);
                using var resourcePermit = await resources.EnterAsync(timeout.Token);
                await respond(Origin, stream, target, timeout.Token);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException
                or UnauthorizedAccessException or ContentReadLimitException or ResourceLimitException) { }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine("Reading web resource: " + error.Message); }
        }
    }

    public static ValueTask WriteHeadersAsync(Stream stream, int status, string type, long length, string policy,
        CancellationToken token, string cache = "no-store") => stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} Response\r\nContent-Type: {type}\r\nContent-Length: {length}\r\nConnection: close\r\nCache-Control: {cache}\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: {policy}\r\n\r\n"), token);

    private static async Task<string?> ReadTargetAsync(Stream stream, CancellationToken token)
    {
        using var budget = ResourceBudget.Shared.Reserve("reading-web-request", 16384);
        var headers = new byte[16384];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        var length = 0;
        while (length < headers.Length)
        {
            var count = await stream.ReadAsync(headers.AsMemory(length), timeout.Token);
            if (count == 0) return null;
            var searchStart = Math.Max(0, length - 3);
            length += count;
            if (headers.AsSpan(searchStart, length - searchStart).IndexOf("\r\n\r\n"u8) < 0) continue;

            var lineLength = headers.AsSpan(0, length).IndexOf("\r\n"u8);
            var line = Encoding.ASCII.GetString(headers, 0, lineLength).Split(' ');
            return line is ["GET", var path, _] && path.StartsWith('/')
                && !path.StartsWith("//", StringComparison.Ordinal) ? path : null;
        }
        return null;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stopping.Cancel();
        listener.Stop();
        stopping.Dispose();
    }
}
