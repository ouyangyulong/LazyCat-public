using System.Diagnostics;
using System.Reflection;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckWorkerExit()
    {
        var session = typeof(OfficeDocumentPages).Assembly.GetType("LazyCat.Services.PdfWorkerSession")!;
        var connection = session.GetNestedType("Connection", BindingFlags.NonPublic)!;
        var child = connection.GetMethod("Start")!.Invoke(null, [CancellationToken.None])!;
        var id = (int)connection.GetProperty("Id")!.GetValue(child)!;
        var stopping = (Task)session.GetMethod("StopWorkersAsync", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [TimeSpan.FromSeconds(2)])!;
        Pump(stopping, 5000);
        var alive = false;
        try { using var process = Process.GetProcessById(id); alive = !process.HasExited; } catch (ArgumentException) { }
        Check(!alive, "Application exit drains registered document children within its grace period");
        try { connection.GetMethod("Start")!.Invoke(null, [CancellationToken.None]); throw new Exception("Worker restarted after application exit"); }
        catch (TargetInvocationException error) when (error.InnerException is OperationCanceledException)
        { Check(true, "Application exit closes worker admission so late requests cannot spawn children"); }
    }
    private static void CheckPropertyArchiveIsolation(string fixture)
    {
        var picture = SchedulingImage(fixture);
        var path = Path.Combine(fixture, "property.7z"); File.WriteAllText(path, "synthetic identity");
        var item = new ContentItem(new(path, "cover.png"), "cover.png", false, 1);
        var slow = new BufferedSlowArchive(File.ReadAllBytes(picture));
        var other = new BufferedSlowArchive(File.ReadAllBytes(picture)); other.Release.SetResult();
        var reader = new FilePropertyReader(sources: new ContentSources(slow));
        using var cancel = new CancellationTokenSource();
        var property = reader.ReadAsync(item, cancel.Token);
        Task<LazyCat.Core.FilePropertySnapshot>? next = null;
        try
        {
            WaitUntil(() => slow.Started == 1);
            var image = new ImagePageDecoder(new ContentSources(new LocalContentSource())).DecodeAsync(ContentLocation.Local(picture), default);
            Pump(image); image.Result.Dispose();
            Check(!property.IsCompleted, "Unrelated reading completes while archive properties are still preparing their member");
            next = new FilePropertyReader(sources: new ContentSources(other)).ReadAsync(item, default);
            cancel.Cancel();
            Check(!property.IsCompleted && other.Started == 0, "Cancelled uncooperative property extraction retains the single archive preparation slot");
            slow.Release.SetResult();
            try { Pump(property); throw new Exception("Canceled property request published"); }
            catch (OperationCanceledException) { Check(true, "Cancelled prepared property data is discarded before metadata publication"); }
            Pump(next);
            Check(other.Started == 1 && next.Result.Values[PropertyField.PixelDimensions].Contains("8 × 12"),
                "Property cleanup releases archive preparation and the next metadata request succeeds");
        }
        finally { cancel.Cancel(); slow.Release.TrySetResult(); if (next is not null) Pump(next); }

        var ready = new BufferedSlowArchive(File.ReadAllBytes(picture)); ready.Release.SetResult();
        var held = ResourceEnter("EnterAsync"); Pump(held);
        var waiting = new FilePropertyReader(sources: new ContentSources(ready)).ReadAsync(item, default);
        try
        {
            WaitUntil(() => ready.Started == 1);
            Check(!waiting.IsCompleted, "Archive properties prepare before pixels but wait for the existing pixel permit to parse metadata");
        }
        finally { held.Result.Dispose(); Pump(waiting); }
    }

    private static void CheckPdfAsyncCleanup(string fixture)
    {
        var assembly = typeof(OfficeDocumentPages).Assembly;
        var sessionType = assembly.GetType("LazyCat.Services.PdfWorkerSession")!;
        var connectionType = sessionType.GetNestedType("Connection", BindingFlags.NonPublic)!;
        var path = SchedulingPdf(fixture);
        // A blocked cleanup task proves the caller returns without relying on timing a fast OS kill.
        var slots = (SemaphoreSlim)connectionType.GetField("slots", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var available = slots.CurrentCount;
        var lifecycle = connectionType.GetField("lifecycleGate", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        using (var canceledStart = new CancellationTokenSource())
        {
            Task<object?> waiting;
            Monitor.Enter(lifecycle);
            try
            {
                waiting = Task.Run(() => connectionType.GetMethod("Start")!.Invoke(null, [canceledStart.Token]));
                if (!SpinWait.SpinUntil(() => slots.CurrentCount == available - 1, 5000))
                    throw new TimeoutException("Worker did not reach lifecycle admission.");
                canceledStart.Cancel();
            }
            finally { Monitor.Exit(lifecycle); }
            try { Pump(waiting); ((IDisposable)waiting.Result!).Dispose(); throw new Exception("Canceled worker started"); }
            catch (TargetInvocationException error) when (error.InnerException is OperationCanceledException)
            { Check(slots.CurrentCount == available, "Cancellation between process-slot admission and lifecycle lock starts no worker and returns its permit"); }
        }
        var connection = connectionType.GetMethod("Start")!.Invoke(null, [CancellationToken.None])!;
        var session = (IDisposable)Activator.CreateInstance(sessionType, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null, [path, null, false], null)!;
        sessionType.GetField("connection", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(session, connection);
        var field = connectionType.GetField("stopping", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        field.SetValue(connection, delay.Task);
        try
        {
            var watch = Stopwatch.StartNew(); session.Dispose();
            Check(watch.ElapsedMilliseconds < 100 && !delay.Task.IsCompleted, "PDF synchronous Dispose returns while cleanup remains blocked");
            session.Dispose();
            var completion = ((IAsyncDisposable)session).DisposeAsync().AsTask();
            Check(!completion.IsCompleted && ReferenceEquals(field.GetValue(connection), delay.Task),
                "Repeated PDF close shares cleanup and asynchronous disposal waits for actual completion");
            Check(slots.CurrentCount == available - 1, "A cleaning PDF worker retains its process admission permit");
            delay.SetResult(); Pump(completion);
            Check(sessionType.GetProperty("ProcessId", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(session) is null,
                "Closed PDF session detaches its worker and cannot reactivate it");
        }
        finally
        {
            delay.TrySetResult();
            field.SetValue(connection, null);
            Pump((Task)connectionType.GetMethod("CloseAsync")!.Invoke(connection, null)!);
            Check(slots.CurrentCount == available, "Completed PDF cleanup returns the original admission permit exactly once");
        }
        var opening = OfficeDocumentPages.OpenPdfAsync(path, null, default); Pump(opening, 30000);
        var pages = opening.Result;
        var worker = typeof(OfficeDocumentPages).GetField("worker", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pages)!;
        var id = (int)worker.GetType().GetProperty("ProcessId", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker)!;
        pages.Dispose(); var closing = pages.DisposeAsync().AsTask(); Pump(closing, 10000);
        var alive = false;
        try { using var child = Process.GetProcessById(id); alive = !child.HasExited; } catch (ArgumentException) { }
        Check(!alive, "Asynchronous document disposal reaps the real PDF child before reporting completion");
        var holders = new List<object>();
        using var cancelAdmission = new CancellationTokenSource();
        Task<OfficeDocumentPages>? waitingOpen = null;
        try
        {
            for (var index = 0; index < 3; index++)
                holders.Add(connectionType.GetMethod("Start")!.Invoke(null, [CancellationToken.None])!);
            waitingOpen = OfficeDocumentPages.OpenPdfAsync(path, null, cancelAdmission.Token);
            WaitUntil(() => (int)connectionType.GetField("waiting", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)! > 0);
            var image = new ImagePageDecoder(new ContentSources(new LocalContentSource())).DecodeAsync(ContentLocation.Local(SchedulingImage(fixture)), default);
            Pump(image); image.Result.Dispose();
            Check(!waitingOpen.IsCompleted, "PDF process admission waits outside the pixel permit so unrelated reading still completes");
            cancelAdmission.Cancel();
            try { Pump(waitingOpen); throw new Exception("Cancelled process admission opened a document"); }
            catch (OperationCanceledException) { Check(true, "A PDF waiting for process capacity cancels without starting another child"); }
        }
        finally
        {
            cancelAdmission.Cancel();
            foreach (var holder in holders) Pump((Task)connectionType.GetMethod("CloseAsync")!.Invoke(holder, null)!);
        }
    }
}
