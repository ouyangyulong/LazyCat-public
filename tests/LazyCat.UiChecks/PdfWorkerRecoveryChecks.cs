using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckPdfWorkerRecovery(string path)
    {
        var open = OfficeDocumentPages.OpenPdfAsync(path, null, default); Pump(open, 30000);
        using var pages = open.Result;
        var worker = typeof(OfficeDocumentPages).GetField("worker", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pages)!;
        int WorkerId() => (int)worker.GetType().GetProperty("ProcessId", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker)!;
        var id = WorkerId();
        Check(id != Environment.ProcessId, "Native PDF decoding runs outside the reader process");
        using (var process = Process.GetProcessById(id)) { process.Kill(); process.WaitForExit(); }
        var decoder = new OfficePageDecoder(new ImagePageDecoder(new ContentSources(new LocalContentSource())), () => pages);
        var location = ContentLocation.Local(path) with { DocumentPageIndex = 1 };
        var failed = decoder.DecodeAsync(location, default, new(400, 600)); Pump(failed);
        using (var bitmap = failed.Result) Check(FilePlaceholderPages.IsPlaceholder(bitmap)
            && ContentDisplayIssues.Get(location, ContentDisplayScope.Reading)?.Contains("渲染进程意外退出") == true,
            "An unexpectedly terminated PDF worker becomes a page failure with recovery guidance");
        var retry = decoder.DecodeAsync(location, default, new(400, 600)); Pump(retry);
        using (var bitmap = retry.Result) Check(!FilePlaceholderPages.IsPlaceholder(bitmap) && WorkerId() != id,
            "Retry starts a new worker and renders without restarting the reader");
        var connection = worker.GetType().GetField("connection", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker)!;
        var requestStop = connection.GetType().GetMethod("RequestStop")!;
        requestStop.Invoke(connection, null);
        var stoppingField = connection.GetType().GetField("stopping", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var stopping = (Task)stoppingField.GetValue(connection)!;
        var repeated = Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => requestStop.Invoke(connection, null))));
        Pump(repeated); Pump(stopping);
        Check(ReferenceEquals(stopping, stoppingField.GetValue(connection)),
            "Repeated cancellation requests share one background worker cleanup");
        var stopped = decoder.DecodeAsync(location, default, new(400, 600)); Pump(stopped); stopped.Result.Dispose();
        var restarted = decoder.DecodeAsync(location, default, new(400, 600)); Pump(restarted);
        using (var bitmap = restarted.Result) Check(!FilePlaceholderPages.IsPlaceholder(bitmap),
            "Background cancellation cleanup leaves the document ready for a new worker");
        using (var cancel = new CancellationTokenSource())
        {
            var rendering = pages.RenderAsync(2, new(3000, 4000), cancel.Token); cancel.Cancel();
            try { Pump(rendering); rendering.Result.Dispose(); }
            catch (OperationCanceledException) { }
            var recovered = pages.RenderAsync(2, new(400, 600), default); Pump(recovered);
            using (recovered.Result) Check(true, "Canceling a PDF render leaves later page requests usable");
        }

        var readerType = typeof(OfficeDocumentPages).Assembly.GetType("LazyCat.Services.PdfFileReader")!;
        using var reader = (IDisposable)Activator.CreateInstance(readerType, [path])!;
        using var cancellation = new CancellationTokenSource();
        readerType.GetMethod("Begin")!.Invoke(reader, [cancellation.Token]); cancellation.Cancel();
        var buffer = Marshal.AllocHGlobal(8);
        try
        {
            var result = (int)readerType.GetMethod("Read", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(reader, [0UL, buffer, 8UL])!;
            var bytes = new byte[8]; Marshal.Copy(buffer, bytes, 0, bytes.Length);
            Check(result == 1 && System.Text.Encoding.ASCII.GetString(bytes).StartsWith("%PDF-"),
                "Cancellation never turns a valid native byte-range callback into an I/O failure");
            try { readerType.GetMethod("ThrowIfFailed")!.Invoke(reader, null); throw new Exception("Cancellation ignored"); }
            catch (TargetInvocationException error) when (error.InnerException is OperationCanceledException)
            { Check(true, "Cancellation is honored at the managed native-call boundary"); }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}
