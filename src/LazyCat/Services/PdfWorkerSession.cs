using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;

namespace LazyCat.Services;

internal sealed record PdfWorkerRequest(string Operation, string? Path = null, string? Password = null,
    int Page = 0, int Width = 0, int Height = 0, bool CoverOnly = false, bool BackgroundRead = false, bool Recognize = false);
internal sealed record PdfWorkerReply(string? Error = null, string? Kind = null, int Count = 0, int OriginalCount = 0,
    int[]? Map = null, ReadingImageSize Size = default, int Width = 0, int Height = 0, long BytesRead = 0,
    IReadOnlyList<PdfChapter>? Chapters = null, string? Backend = null, bool Transparent = false, PdfPageText? Text = null);
internal sealed record PdfWorkerResult(PdfWorkerReply Reply, Bitmap? Bitmap = null);
internal sealed class PdfWorkerExitedException() : IOException("文档渲染进程意外退出，请重试此页或继续翻页。");
internal sealed class PdfDocumentReadException(string message) : IOException(message);

// Native PDF failures must not terminate the reader. One sequential worker per open PDF;
// raw pixels stream through anonymous pipes, without temporary document/image files.
internal sealed class PdfWorkerSession(string path, string? password, bool coverOnly) : IDisposable, IAsyncDisposable
{
    internal static bool IsWorker { get; private set; }
    private readonly ResourceLoadGate serial = new(1);
    private readonly object gate = new();
    private readonly SourceVersion stamp = ContentDisplayIssues.Capture(ContentLocation.Local(path));
    private readonly bool office = Path.GetExtension(path).ToLowerInvariant() is ".docx" or ".pptx";
    private Connection? connection;
    private bool disposed;
    private Task cleanup = Task.CompletedTask;
    private void Retire(Connection old)
    {
        lock (gate)
        {
            var stopped = old.CloseAsync();
            cleanup = cleanup.IsCompleted ? stopped : Task.WhenAll(cleanup, stopped);
            _ = cleanup.ContinueWith(task => Trace.WriteLine(task.Exception), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
    public PdfWorkerReply Metadata { get; private set; } = new();
    public long BytesRead { get; private set; }
    internal int? ProcessId { get { lock (gate) return connection?.Id; } }
    internal static Task StopWorkersAsync(TimeSpan grace) => Connection.StopAllAsync(grace);

    internal PdfWorkerSession ForkForText()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (ContentDisplayIssues.Capture(ContentLocation.Local(path)) != stamp) throw new ContentSourceChangedException();
            return new(path, password, false);
        }
    }

    public async Task<PdfWorkerResult> SendAsync(PdfWorkerRequest request, CancellationToken token, bool preview = false)
    {
        using var serialAdmission=await serial.EnterAsync(token).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            Connection? active;
            lock (gate)
            {
                if (disposed) throw new OperationCanceledException();
                if (ContentDisplayIssues.Capture(ContentLocation.Local(path)) != stamp) throw new ContentSourceChangedException();
                active = connection;
            }
            // Process admission/start must not hold the session lock used by UI Dispose.
            if (active is null)
            {
                active = Connection.Start(token);
                lock (gate)
                {
                    if (disposed) { Retire(active); throw new OperationCanceledException(); }
                    connection = active;
                }
            }
            // Cancellation can originate in a scroll event. Never kill/wait on that UI thread.
            using var cancellation = token.Register(active.RequestStop);
            IDisposable? pixels = null;
            IDisposable EnterPixels() => (preview || coverOnly ? ImageReadGate.EnterPreviewAsync(token) : ImageReadGate.EnterReadingAsync(token))
                .AsTask().GetAwaiter().GetResult();
            try
            {
                if (request.Operation == "open") password = request.Password;
                if (request.Operation == "svg")
                    pixels = EnterPixels();
                else if (!active.Opened || request.Operation == "open")
                {
                    // Admit/start before pixels; a full process budget cannot block unrelated images.
                    // Office conversion has its own lane and must not monopolize the pixel decoder.
                    if (!office) pixels = EnterPixels();
                    if (office) active.WatchOfficeResources();
                    var opened = active.Exchange(new(office ? "open-office" : "open", path, password, CoverOnly: coverOnly,
                        BackgroundRead: BackgroundFileRead.Active || preview || coverOnly));
                    BytesRead = opened.Reply.BytesRead;
                    CheckError(opened.Reply); Metadata = opened.Reply; active.Opened = true;
                    token.ThrowIfCancellationRequested();
                    lock (gate) if (disposed) throw new OperationCanceledException();
                    if (ContentDisplayIssues.Capture(ContentLocation.Local(path)) != stamp) throw new ContentSourceChangedException();
                    if (request.Operation == "open") return opened;
                }
                if (request.Operation == "render") pixels ??= EnterPixels();
                var result = active.Exchange(request with { BackgroundRead = BackgroundFileRead.Active || preview || coverOnly });
                CheckError(result.Reply); BytesRead = result.Reply.BytesRead;
                if (ContentDisplayIssues.Capture(ContentLocation.Local(path)) != stamp)
                { result.Bitmap?.Dispose(); throw new ContentSourceChangedException(); }
                if (token.IsCancellationRequested || disposed)
                { result.Bitmap?.Dispose(); throw new OperationCanceledException(token); }
                return result;
            }
            catch (Exception error) when (error is OperationCanceledException or OutOfMemoryException or ResourceLimitException or PdfDocumentReadException or NotSupportedException)
            {
                lock (gate) { if (ReferenceEquals(connection, active)) connection = null; }
                Retire(active); throw;
            }
            catch (Exception error) when (error is not PdfDocumentReadException && error is IOException or InvalidDataException or ObjectDisposedException or InvalidOperationException)
            {
                lock (gate) { if (ReferenceEquals(connection, active)) connection = null; }
                Retire(active);
                token.ThrowIfCancellationRequested();
                if (disposed) throw new OperationCanceledException();
                if (error is ContentSourceChangedException or PdfWorkerExitedException) throw;
                throw new PdfWorkerExitedException();
            }
            finally { pixels?.Dispose(); }
        }, token).ConfigureAwait(false);
    }

    private static void CheckError(PdfWorkerReply reply)
    {
        if (reply.Error is null) return;
        switch (reply.Kind)
        {
            case "password": throw new PdfPasswordException();
            case "changed": throw new ContentSourceChangedException();
            case "memory": throw new OutOfMemoryException(reply.Error);
            case "unsupported": throw new NotSupportedException(reply.Error);
            default: throw new PdfDocumentReadException(reply.Error);
        }
    }

    public void Dispose()
    {
        Connection? old;
        lock (gate) { disposed = true; old = connection; connection = null; }
        if (old is not null) Retire(old);
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        // A start/exchange already in progress can add its retired connection after Dispose.
        using (await serial.EnterAsync().ConfigureAwait(false)) { }
        Task pending;
        lock (gate) pending = cleanup;
        await pending.ConfigureAwait(false);
    }

    private sealed class Connection(Process process) : IDisposable
    {
        private ResourceBudget.Reservation? resourceReservation;
        private long reservedMemory;
        private Timer? budgetMonitor;
        private void StartBudgetMonitor(ResourceBudget.Reservation initial)
        {
            resourceReservation = initial; reservedMemory = 32L << 20;
            budgetMonitor = new Timer(_ =>
            {
                lock (stoppingGate)
                {
                    if (stopping is not null) return;
                    try
                    {
                        process.Refresh();
                        var current = process.WorkingSet64;
                        if (current <= reservedMemory) return;
                        resourceReservation!.Resize(current);
                        reservedMemory = current;
                    }
                    catch (ResourceLimitException error)
                    { Interlocked.CompareExchange(ref resourceFailure, error, null); RequestStop(); }
                    catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                    { Trace.WriteLine(error.Message); }
                }
            }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
        // Two preview workers plus one reader; cleaning workers keep their permit.
        private static int waiting;
        private static readonly object lifecycleGate = new();
        private static readonly HashSet<Connection> live = new();
        private static bool exiting;
        public static async Task StopAllAsync(TimeSpan grace)
        {
            Task[] pending;
            lock (lifecycleGate)
            {
                exiting = true;
                pending = live.Select(connection => connection.CloseAsync()).ToArray();
            }
            try { await Task.WhenAll(pending).WaitAsync(grace).ConfigureAwait(false); }
            catch (TimeoutException) { Trace.WriteLine("Document workers exceeded exit grace period."); }
            catch (Exception error) { Trace.WriteLine($"Document worker exit: {error}"); }
        }
        private readonly object stoppingGate = new();
        private readonly object exchangeGate = new();
        private Task? stopping;
        private Microsoft.Win32.SafeHandles.SafeFileHandle? parentJob;
        private IDisposable? workerAdmission;
        private Timer? monitor;
        private long conversionStarted;
        private Exception? resourceFailure;
        private const long OfficeMemoryBytes = 512L * 1024 * 1024;
        public void WatchOfficeResources(long memoryBudget = OfficeMemoryBytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(memoryBudget);
            if (memoryBudget > OfficeMemoryBytes) throw new ArgumentOutOfRangeException(nameof(memoryBudget));
            lock (stoppingGate)
            {
                if (stopping is not null) return;
                monitor ??= new Timer(_ =>
                {
                    try
                    {
                        if (Volatile.Read(ref stopping) is not null) return;
                        process.Refresh();
                        var started = Interlocked.Read(ref conversionStarted);
                        Exception? error = process.WorkingSet64 > memoryBudget
                            ? new OutOfMemoryException("Office 工作进程内存超过当前 512 MiB 阅读预算。")
                            : started != 0 && Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(60)
                                ? new NotSupportedException("Office 转换超过当前 60 秒读取时限。") : null;
                        if (error is not null && Interlocked.CompareExchange(ref resourceFailure, error, null) is null) RequestStop();
                    }
                    catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                    { Trace.WriteLine($"Office worker monitoring: {error.Message}"); }
                }, null, TimeSpan.Zero, TimeSpan.FromMilliseconds(200));
            }
        }
        private readonly BinaryReader input = new(process.StandardOutput.BaseStream, Encoding.UTF8, true);
        private readonly BinaryWriter output = new(process.StandardInput.BaseStream, Encoding.UTF8, true);
        public bool Opened { get; set; }
        public int Id => process.Id;

        public static Connection Start(CancellationToken token)
        {
            IDisposable admission;
            Interlocked.Increment(ref waiting);
            try { admission=ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.DocumentWorker,token).AsTask().GetAwaiter().GetResult(); }
            finally { Interlocked.Decrement(ref waiting); }
            ResourceBudget.Reservation? reservation = null;
            try
            {
                token.ThrowIfCancellationRequested();
                reservation = ResourceBudget.Shared.Reserve("document-workers", 32L << 20);
                var connection = StartCore(token, reservation, admission);
                reservation = null;
                return connection;
            }
            catch { reservation?.Dispose(); admission.Dispose(); throw; }
        }
        private static Connection StartCore(CancellationToken token, ResourceBudget.Reservation reservation, IDisposable admission)
        {
            var assembly = typeof(PdfWorkerSession).Assembly.Location;
            var host = System.IO.Path.ChangeExtension(assembly, OperatingSystem.IsWindows() ? ".exe" : null);
            var info = new ProcessStartInfo { UseShellExecute = false, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            // A user-local SDK can run LazyCat through dotnet while the adjacent apphost
            // cannot locate that runtime. Reuse the launching runtime in that case.
            if (Environment.ProcessPath is { } runtime && System.IO.Path.GetFileNameWithoutExtension(runtime) == "dotnet")
            {
                info.FileName = runtime;
                info.ArgumentList.Add(assembly);
            }
            else if (File.Exists(host)) info.FileName = host;
            else
            {
                info.FileName = "dotnet";
                info.ArgumentList.Add(assembly);
            }
            info.ArgumentList.Add("--pdf-worker");
            if (OperatingSystem.IsMacOS())
                info.Environment[MacWorkerParentGuard.ParentVariable] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            lock (lifecycleGate)
            {
                token.ThrowIfCancellationRequested();
                if (exiting) throw new OperationCanceledException();
                var child = Process.Start(info) ?? throw new IOException("无法启动 PDF 阅读进程。");
                Microsoft.Win32.SafeHandles.SafeFileHandle? job = null;
                try
                {
                    if (OperatingSystem.IsWindows()) job = WindowsChildJob.Attach(child);
                    child.ErrorDataReceived += (_, _) => { }; child.BeginErrorReadLine();
                    var connection = new Connection(child) { workerAdmission = admission, parentJob = job };
                    connection.StartBudgetMonitor(reservation);
                    live.Add(connection);
                    return connection;
                }
                catch
                {
                    job?.Dispose();
                    try { child.Kill(); } catch (InvalidOperationException) { }
                    finally { child.Dispose(); }
                    throw;
                }
            }
        }

        public unsafe PdfWorkerResult Exchange(PdfWorkerRequest request)
        {
            lock (exchangeGate)
            {
                if (Volatile.Read(ref stopping) is not null)
                {
                    if (Volatile.Read(ref resourceFailure) is { } failure) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                    throw new PdfWorkerExitedException();
                }
                return ExchangeCore(request);
            }
        }
        private unsafe PdfWorkerResult ExchangeCore(PdfWorkerRequest request)
        {
            if (request.Operation == "open-office") Interlocked.Exchange(ref conversionStarted, Stopwatch.GetTimestamp());
            try
            {
                WriteMessage(output, request);
                var reply = ReadMessage<PdfWorkerReply>(input);
                if (reply.Error is not null || reply.Width == 0) return new(reply);
                if (reply.Width < 1 || reply.Height < 1 || (long)reply.Width * reply.Height > 16_000_000)
                    throw new InvalidDataException("PDF 显示数据尺寸无效。");
                var bitmap = new WriteableBitmap(new PixelSize(reply.Width, reply.Height), new Vector(96, 96),
                    PixelFormat.Bgra8888, reply.Transparent ? AlphaFormat.Premul : AlphaFormat.Opaque);
                try
                {
                    using var pixels = bitmap.Lock();
                    if (pixels.RowBytes == reply.Width * 4)
                        input.BaseStream.ReadExactly(new Span<byte>((void*)pixels.Address, reply.Width * reply.Height * 4));
                    else for (var row = 0; row < reply.Height; row++)
                            input.BaseStream.ReadExactly(new Span<byte>((byte*)pixels.Address + row * pixels.RowBytes, reply.Width * 4));
                    return new(reply, bitmap);
                }
                catch { bitmap.Dispose(); throw; }
            }
            catch (Exception error) when (error is EndOfStreamException or IOException or ObjectDisposedException)
            {
                if (Volatile.Read(ref resourceFailure) is { } failure) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                throw new PdfWorkerExitedException();
            }
            finally { Interlocked.Exchange(ref conversionStarted, 0); }
        }

        public void RequestStop() => _ = StopInBackground();

        private Task StopInBackground()
        {
            lock (stoppingGate) return stopping ??= Task.Run(() =>
            {
                try
                {
                    Stop();
                    // A denied/slow kill must not make an alive worker disappear from admission accounting.
                    if (!process.HasExited) process.WaitForExit();
                    // Kill unblocks the pipe exchange; wrappers are released only after it returns.
                    lock (exchangeGate)
                    {
                        monitor?.Dispose(); monitor = null;
                        budgetMonitor?.Dispose(); budgetMonitor = null;
                        try { input.Dispose(); } catch (IOException) { } catch (ObjectDisposedException) { }
                        try { output.Dispose(); } catch (IOException) { } catch (ObjectDisposedException) { }
                        process.Dispose();
                    }
                }
                finally
                {
                    parentJob?.Dispose(); parentJob = null;
                    lock (stoppingGate)
                    {
                        resourceReservation?.Dispose(); resourceReservation = null;
                    }
                    lock (lifecycleGate) live.Remove(this);
                    Interlocked.Exchange(ref workerAdmission,null)?.Dispose();
                }
            });
        }

        private void Stop()
        {
            // This worker never spawns children; avoid enumerating the system process tree.
            try { if (!process.HasExited) { process.Kill(); process.WaitForExit(2000); } }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception error) { Trace.WriteLine($"PDF worker stop: {error.Message}"); }
        }
        public Task CloseAsync() => StopInBackground();
        public void Dispose() => RequestStop();
    }

    private static void WriteMessage<T>(BinaryWriter writer, T message)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        writer.Write(bytes.Length); writer.Write(bytes); writer.Flush();
    }
    private static T ReadMessage<T>(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        if (length is < 1 or > 4 * 1024 * 1024) throw new InvalidDataException("PDF 进程响应无效。");
        var data = new byte[length]; reader.BaseStream.ReadExactly(data);
        return JsonSerializer.Deserialize<T>(data) ?? throw new InvalidDataException("PDF 进程响应为空。");
    }

    internal static unsafe void RunWorker()
    {
        IsWorker = true;
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                if (!int.TryParse(Environment.GetEnvironmentVariable(MacWorkerParentGuard.ParentVariable), out var parent))
                    throw new IOException("文档工作进程缺少父进程标识。");
                MacWorkerParentGuard.Start(parent);
            }
            catch (Exception error) when (error is IOException or Win32Exception)
            {
                Console.Error.WriteLine(error.Message);
                Environment.ExitCode = 1;
                return;
            }
        }
        if (OperatingSystem.IsWindows()) SetErrorMode(3); // Process-local: the reader reports worker failures.
        // Only bitmap allocation is needed here. Do not initialize AppKit windows,
        // application resources, menus or the desktop event loop for every PDF.
        Avalonia.Skia.SkiaPlatform.Initialize();
        using var input = new BinaryReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new BinaryWriter(Console.OpenStandardOutput(), Encoding.UTF8);
        OfficeDocumentPages? document = null;
        MacPdfDocument? lockedMacPdf = null;
        try
        {
            while (true)
            {
                PdfWorkerRequest request;
                try { request = ReadMessage<PdfWorkerRequest>(input); }
                catch (EndOfStreamException) { return; }
                try
                {
                    using var backgroundPolicy = request.BackgroundRead ? BackgroundFileRead.DenyHydration(always: true) : null;
                    if (request.Operation == "svg")
                    {
                        BackgroundFileRead.DenyWorkerHydration();
                        using var svgBitmap = VectorThumbnail.RenderSvg(request.Path!, Math.Clamp(request.Width, 1, 1024));
                        if (svgBitmap is null) WriteMessage(output, new PdfWorkerReply());
                        else WritePixels(svgBitmap, new PdfWorkerReply(Transparent: true));
                        continue;
                    }
                    if (request.Operation is "open" or "open-office")
                    {
                        if (request.CoverOnly) BackgroundFileRead.DenyWorkerHydration();
                        document?.Dispose(); document = null;
                        if (request.Operation == "open-office")
                            document = OfficeDocumentPages.OpenAsync(request.Path!, default).GetAwaiter().GetResult();
                        else if (OperatingSystem.IsMacOS())
                        {
                            if (lockedMacPdf is not null && lockedMacPdf.SourcePath != request.Path)
                            { lockedMacPdf.Dispose(); lockedMacPdf = null; }
                            lockedMacPdf ??= new MacPdfDocument(request.Path!, null, default, deferPassword: true);
                            lockedMacPdf.Unlock(request.Password, default);
                            document = OfficeDocumentPages.FromMacPdf(lockedMacPdf, request.Path!, request.CoverOnly);
                            lockedMacPdf = null;
                        }
                        else document = OfficeDocumentPages.OpenPdfAsync(request.Path!, request.Password, default, request.CoverOnly).GetAwaiter().GetResult();
                        WriteMessage(output, State(document)); continue;
                    }
                    if (document is null) throw new InvalidDataException("PDF 尚未打开。");
                    if (request.Operation == "chapters") { WriteMessage(output, State(document) with { Chapters = document.ReadChapters(default) }); continue; }
                    if (request.Operation == "text")
                    {
                        var text = document.ReadPageTextAsync(request.Page, request.Recognize, default).GetAwaiter().GetResult();
                        WriteMessage(output, State(document) with { Text = text });
                        continue;
                    }
                    var index = document.PageAfterIndexRepair(request.Page);
                    if (request.Operation == "size")
                    {
                        ReadingImageSize size;
                        try { size = document.Sizes[index]; }
                        catch (PdfPageIndexChangedException) { size = document.Sizes[document.PageAfterIndexRepair(request.Page)]; }
                        WriteMessage(output, State(document) with { Size = size }); continue;
                    }
                    using var bitmap = (WriteableBitmap)document.RenderAsync(index, new(request.Width, request.Height), default).GetAwaiter().GetResult();
                    WritePixels(bitmap, State(document) with { Size = DecodedPageInfo.Size(bitmap) });
                }
                catch (Exception error)
                {
                    var bytesRead = lockedMacPdf?.BytesRead ?? document?.SourceBytesRead ?? 0;
                    if (error is not PdfPasswordException) { lockedMacPdf?.Dispose(); lockedMacPdf = null; }
                    Console.Error.WriteLine(error);
                    WriteMessage(output, new PdfWorkerReply(error.Message, error switch
                    { PdfPasswordException => "password", ContentSourceChangedException => "changed", OutOfMemoryException => "memory", NotSupportedException => "unsupported", _ => "read" }, BytesRead: bytesRead));
                }
            }
        }
        finally { document?.Dispose(); lockedMacPdf?.Dispose(); }

        void WritePixels(WriteableBitmap bitmap, PdfWorkerReply state)
        {
            state = state with { Width = bitmap.PixelSize.Width, Height = bitmap.PixelSize.Height };
            WriteMessage(output, state);
            using var pixels = bitmap.Lock();
            for (var row = 0; row < state.Height; row++)
                output.BaseStream.Write(new ReadOnlySpan<byte>((byte*)pixels.Address + row * pixels.RowBytes, state.Width * 4));
            output.Flush();
        }

        static PdfWorkerReply State(OfficeDocumentPages document) => new(Count: document.Sizes.Count,
            OriginalCount: document.OriginalPageCount, Map: document.NativePageMap, BytesRead: document.SourceBytesRead, Backend: document.PdfBackend);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);
}
