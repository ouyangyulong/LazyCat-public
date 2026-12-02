using System.IO.Compression;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;

namespace LazyCat.Services;

// No source writes, Office automation, temporary document files, macros or external data refresh.
public static class OfficeInput
{
    public const long MaximumBytes = 64L * 1024 * 1024;
    public static MemoryStream Read(string path, CancellationToken token)
    {
        using var file = BackgroundFileRead.Open(path, FileShare.Read);
        if (file.Length > MaximumBytes) throw new NotSupportedException("文档超过当前 64 MiB 阅读限制。");
        var result = new MemoryStream((int)file.Length);
        try
        {
            var buffer = new byte[81920]; int count;
            while ((count = file.Read(buffer)) > 0) { token.ThrowIfCancellationRequested(); result.Write(buffer, 0, count); }
            result.Position = 0;
            if (Path.GetExtension(path).ToLowerInvariant() is ".docx" or ".pptx" or ".xlsx")
                ValidatePackage(result, token);
            result.Position = 0;
            return result;
        }
        catch { result.Dispose(); throw; }
    }
    public static void ValidatePackage(Stream input, CancellationToken token)
    {
        input.Position = 0;
        using (var zip = new ZipArchive(input, ZipArchiveMode.Read, true))
        {
            long expanded = 0;
            if (zip.Entries.Count > 10000) throw new NotSupportedException("文档内部条目过多。");
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.Length > MaximumBytes || (expanded += entry.Length) > MaximumBytes * 2)
                    throw new NotSupportedException("文档展开内容超过当前阅读限制。");
            }
        }
        input.Position = 0;
    }
}

public sealed class PdfPasswordException() : Exception("PDF 需要密码，或密码不正确。");

public sealed record PdfChapter(string Title, int? PageIndex, IReadOnlyList<PdfChapter> Children);
internal sealed class PdfPageIndexChangedException() : OperationCanceledException("PDF 页面索引已恢复。");

// Shared PDFium lifetime for native PDFs and converted Office documents.
public sealed partial class OfficeDocumentPages : IDisposable, IAsyncDisposable
{
    // PDFium's public API requires serialization, including handle release.
    private static readonly object nativeGate = new();
    private static bool initialized;
    private GCHandle memory;
    private PdfFileReader? fileReader;
    private MacPdfDocument? macPdf;
    private PdfWorkerSession? worker;
    private IntPtr document;
    private int[]? pageMap;
    private int originalPageCount;
    public event Action? PageIndexChanged;
    private IReadOnlyList<PdfChapter>? convertedChapters;
    public bool IsPdf { get; }
    public bool HasContents => IsPdf || Path.GetExtension(SourcePath).Equals(".docx", StringComparison.OrdinalIgnoreCase);
    public string SourcePath { get; }
    public long SourceBytesRead => worker?.BytesRead ?? macPdf?.BytesRead ?? fileReader?.BytesRead ?? 0;
    internal int OriginalPageCount => originalPageCount;
    internal int[]? NativePageMap => pageMap;
    internal string PdfBackend => worker?.Metadata.Backend ?? (macPdf is not null ? "CoreGraphics" : "PDFium");
    public IReadOnlyList<ReadingImageSize> Sizes { get; private set; }
    public int RestoredPageReferences => pageMap is null ? 0 : originalPageCount - pageMap.Length;
    public int OriginalPageIndex(int pageIndex) => pageMap is null ? pageIndex : pageMap[pageIndex];
    public int? PageIndexForOriginal(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= originalPageCount) return null;
        if (pageMap is null) return pageIndex;
        var index = Array.BinarySearch(pageMap, pageIndex);
        return index >= 0 ? index : null;
    }
    internal async Task<bool> VerifyOriginalPageAsync(int originalPage,CancellationToken token)
    {
        if(PageIndexForOriginal(originalPage) is not { } index)return false;
        if(worker is not { } remote)
        {
            var nativeSize=await Task.Run(()=>Sizes[index],token).ConfigureAwait(false);
            return nativeSize.Width>0 && nativeSize.Height>0 && PageIndexForOriginal(originalPage) is not null;
        }
        var result=await remote.SendAsync(new("size",Page:originalPage),token).ConfigureAwait(false);
        ApplyWorkerState(result.Reply);
        return result.Reply.Size.Width>0 && result.Reply.Size.Height>0 && PageIndexForOriginal(originalPage) is not null;
    }
    public int PageAfterIndexRepair(int oldIndex)
    {
        if (pageMap is null) return oldIndex;
        var mapped = Array.BinarySearch(pageMap, oldIndex);
        return Math.Clamp(mapped >= 0 ? mapped : ~mapped, 0, pageMap.Length - 1);
    }

    private OfficeDocumentPages(PdfWorkerSession worker, string path, bool isPdf = true)
    {
        IsPdf = isPdf; SourcePath = path; this.worker = worker;
        originalPageCount = worker.Metadata.OriginalCount;
        pageMap = worker.Metadata.Map;
        Sizes = new WorkerSizes(this, worker.Metadata.Count);
    }

    private OfficeDocumentPages(MacPdfDocument pdf, string path, bool coverOnly)
    {
        IsPdf = true; SourcePath = path; macPdf = pdf; originalPageCount = pdf.OriginalCount;
        if (pdf.Count != originalPageCount) pageMap = Enumerable.Range(0, pdf.Count).ToArray();
        Sizes = new LazySizes(this, coverOnly ? 1 : pdf.Count);
    }
    internal static OfficeDocumentPages FromMacPdf(MacPdfDocument pdf, string path, bool coverOnly) => new(pdf, path, coverOnly);

    // One explicitly opened file owns this session until it succeeds or is cancelled.
    // Password retries retain the same isolated process; nothing is pooled across files.
    internal sealed class PdfOpening(string path, bool coverOnly = false) : IDisposable, IAsyncDisposable
    {
        private readonly PdfWorkerSession worker = new(path, null, coverOnly);
        private bool transferred;
        public async Task<OfficeDocumentPages> OpenAsync(string? password, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(transferred, this);
            await worker.SendAsync(new("open", Password: password), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var result = new OfficeDocumentPages(worker, path); transferred = true; return result;
        }
        public void Dispose() { if (!transferred) worker.Dispose(); }
        public ValueTask DisposeAsync() => transferred ? ValueTask.CompletedTask : worker.DisposeAsync();
    }

    private void ApplyWorkerState(PdfWorkerReply reply)
    {
        if (reply.Map is null || pageMap is not null && pageMap.SequenceEqual(reply.Map)) return;
        pageMap = reply.Map; Sizes = new WorkerSizes(this, reply.Count);
        PageIndexChanged?.Invoke();
    }

    private sealed class WorkerSizes(OfficeDocumentPages owner, int count) : IReadOnlyList<ReadingImageSize>
    {
        public int Count => count;
        public ReadingImageSize this[int index]
        {
            get
            {
                if ((uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
                var native = owner.pageMap is null ? index : owner.pageMap[index];
                var result = (owner.worker ?? throw new ObjectDisposedException(nameof(OfficeDocumentPages)))
                    .SendAsync(new("size", Page: native), default).GetAwaiter().GetResult();
                owner.ApplyWorkerState(result.Reply); return result.Reply.Size;
            }
        }
        public IEnumerator<ReadingImageSize> GetEnumerator() { for (var index = 0; index < Count; index++) yield return this[index]; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
    private OfficeDocumentPages(byte[] bytes, string path, CancellationToken token)
    {
        SourcePath = path;
        lock (nativeGate)
        {
            if (!initialized) { Native.FPDF_InitLibrary(); initialized = true; }
            memory = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                document = Native.FPDF_LoadMemDocument64(memory.AddrOfPinnedObject(), (nuint)bytes.Length, null);
                if (document == IntPtr.Zero)
                {
                    throw new InvalidDataException("无法读取文档页面，文件可能损坏或加密方式不受支持。");
                }
                var count = Native.FPDF_GetPageCount(document);
                if (count is < 1 or > 2000) throw new NotSupportedException("文档页数不在当前 1–2000 页阅读范围内。");
                originalPageCount = count;
                var sizes = new ReadingImageSize[count];
                for (var index = 0; index < sizes.Length; index++)
                {
                    sizes[index] = ReadSize(index, token);
                    if (sizes[index].Width <= 0) throw new InvalidDataException("文档页面尺寸无效。");
                }
                Sizes = sizes;
            }
            catch { Dispose(); throw; }
        }
    }

    private OfficeDocumentPages(string path, string? password, CancellationToken token, bool coverOnly)
    {
        IsPdf = true; SourcePath = path;
        lock (nativeGate)
        {
            if (OperatingSystem.IsMacOS())
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    macPdf = new MacPdfDocument(path, password, token);
                    token.ThrowIfCancellationRequested();
                    originalPageCount = macPdf.OriginalCount;
                    if (macPdf.Count != originalPageCount) pageMap = Enumerable.Range(0, macPdf.Count).ToArray();
                    Sizes = new LazySizes(this, coverOnly ? 1 : macPdf.Count);
                    return;
                }
                catch { Dispose(); throw; }
            }
            if (!initialized) { Native.FPDF_InitLibrary(); initialized = true; }
            try
            {
                fileReader = new PdfFileReader(path);
                fileReader.Begin(token);
                document = fileReader.Load(password);
                var error = document == IntPtr.Zero ? Native.FPDF_GetLastError() : 0;
                fileReader.ThrowIfFailed();
                if (document == IntPtr.Zero)
                {
                    if (error == 4) throw new PdfPasswordException();
                    throw new InvalidDataException("无法读取 PDF，文件可能损坏或加密方式不受支持。");
                }
                var count = Native.FPDF_GetPageCount(document);
                fileReader.ThrowIfFailed();
                if (count < 1) throw new InvalidDataException("PDF 没有可读取的页面。");
                originalPageCount = count;
                Sizes = new LazySizes(this, coverOnly ? 1 : count);
            }
            catch { Dispose(); throw; }
        }
    }

    private ReadingImageSize ReadSize(int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (macPdf is { } nativePdf)
        {
            var nativeIndexMac = pageMap is null ? index : pageMap[index];
            var size = nativePdf.ReadSize(nativeIndexMac, token);
            if (size.Width <= 0 && pageMap is null && !nativePdf.HasPage(nativeIndexMac, token)) RestorePageIndex(token);
            return size;
        }
        fileReader?.Begin(token);
        var nativeIndex = pageMap is null ? index : pageMap[index];
        var valid = Native.FPDF_GetPageSizeByIndexF(document, nativeIndex, out var dimensions) != 0;
        fileReader?.ThrowIfFailed();
        if (!valid && IsPdf && pageMap is null)
        {
            var page = Native.FPDF_LoadPage(document, nativeIndex);
            try
            {
                fileReader?.ThrowIfFailed();
                if (page == IntPtr.Zero) RestorePageIndex(token);
            }
            finally { if (page != IntPtr.Zero) Native.FPDF_ClosePage(page); }
        }
        var width = (double)dimensions.Width * 96 / 72; var height = (double)dimensions.Height * 96 / 72;
        return !valid || !double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0
            || width > int.MaxValue || height > int.MaxValue ? default
            : new(Math.Max(1, (int)width), Math.Max(1, (int)height));
    }

    private void RestorePageIndex(CancellationToken token)
    {
        // Only a failed page-tree lookup triggers this fallback. Ordinary books remain lazy.
        // Filter absent page references, not legitimate pages whose content cannot render.
        var valid = new List<int>();
        for (var index = 0; index < originalPageCount; index++)
        {
            token.ThrowIfCancellationRequested();
            if (macPdf is { } nativePdf)
            {
                if (nativePdf.HasPage(index, token)) valid.Add(index);
                continue;
            }
            if (Native.FPDF_GetPageSizeByIndexF(document, index, out _) != 0) valid.Add(index);
            else
            {
                var page = Native.FPDF_LoadPage(document, index);
                try { if (page != IntPtr.Zero) valid.Add(index); }
                finally { if (page != IntPtr.Zero) Native.FPDF_ClosePage(page); }
            }
            fileReader?.ThrowIfFailed();
        }
        if (valid.Count == 0) throw new InvalidDataException("PDF 页面树没有可读取的页面。");
        pageMap = valid.ToArray();
        Sizes = new LazySizes(this, pageMap.Length);
        PageIndexChanged?.Invoke();
        throw new PdfPageIndexChangedException();
    }

    private sealed class LazySizes(OfficeDocumentPages owner, int count) : IReadOnlyList<ReadingImageSize>
    {
        private readonly Dictionary<int, ReadingImageSize> known = new();
        public int Count => count;
        public ReadingImageSize this[int index] => Get(index, CancellationToken.None);
        public ReadingImageSize Get(int index, CancellationToken token)
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            lock (nativeGate)
            {
                token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(owner.document == IntPtr.Zero && owner.macPdf is null, owner);
                if (!known.TryGetValue(index, out var size)) known[index] = size = owner.ReadSize(index, token);
                return size;
            }
        }
        public IEnumerator<ReadingImageSize> GetEnumerator() { for (var index = 0; index < Count; index++) yield return this[index]; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
    public static async Task<OfficeDocumentPages> OpenAsync(string path, CancellationToken token)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".docx" or ".pptx"))
            throw new NotSupportedException("当前仅支持 DOCX／PPTX 分页阅读，请使用系统默认应用打开。");
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Document, token).ConfigureAwait(false);
        if (!PdfWorkerSession.IsWorker)
        {
            var worker = new PdfWorkerSession(path, null, false);
            try
            {
                await worker.SendAsync(new("open"), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return new OfficeDocumentPages(worker, path, isPdf: false);
            }
            catch { await worker.DisposeAsync().ConfigureAwait(false); throw; }
        }
        return await Task.Run(() =>
        {
            using var input = OfficeInput.Read(path, token);
            using var output = new OfficeConversionOutput(token);
            IReadOnlyList<MiniSoftware.MiniPdfOutlineEntry> outline = [];
            MiniSoftware.MiniPdf.ConvertToPdf(input, output, new() { OutlineReady = entries => outline = entries });
            var bytes = output.ToArray();
            token.ThrowIfCancellationRequested();
            if (bytes.LongLength > OfficeInput.MaximumBytes) throw new NotSupportedException("文档页面数据超过当前阅读限制。");
            var result = new OfficeDocumentPages(bytes, path, token);
            var position = 0;
            IReadOnlyList<PdfChapter> Build(int parentLevel)
            {
                var children = new List<PdfChapter>();
                while (position < outline.Count && outline[position].Level > parentLevel)
                {
                    var entry = outline[position++];
                    children.Add(new(entry.Title, entry.PageIndex, Build(entry.Level)));
                }
                return children;
            }
            result.convertedChapters = Build(0);
            if (token.IsCancellationRequested) { result.Dispose(); token.ThrowIfCancellationRequested(); }
            return result;
        }, token).ConfigureAwait(false);
    }
    public static async Task<OfficeDocumentPages> OpenPdfAsync(string path, string? password, CancellationToken token, bool coverOnly = false)
    {
        if (!PdfWorkerSession.IsWorker)
        {
            await using var opening = new PdfOpening(path, coverOnly);
            return await opening.OpenAsync(password, token).ConfigureAwait(false);
        }
        using var permit = coverOnly ? await ImageReadGate.EnterPreviewAsync(token) : await ImageReadGate.EnterReadingAsync(token);
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var result = new OfficeDocumentPages(path, password, token, coverOnly);
            if (token.IsCancellationRequested) { result.Dispose(); token.ThrowIfCancellationRequested(); }
            return result;
        }, token).ConfigureAwait(false);
    }

    public async Task<Bitmap> RenderAsync(int index, PageDecodeSize requested, CancellationToken token, bool preview = false)
    {
        if (worker is { } remote)
        {
            var native = pageMap is null ? index : pageMap[index];
            var result = await remote.SendAsync(new("render", Page: native, Width: requested.Width, Height: requested.Height), token, preview).ConfigureAwait(false);
            var bitmap = result.Bitmap ?? throw new InvalidDataException("PDF 未返回显示页面。");
            try
            {
                token.ThrowIfCancellationRequested();
                ApplyWorkerState(result.Reply);
                DecodedPageInfo.Register(bitmap, result.Reply.Size); return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
        using var permit = preview ? await ImageReadGate.EnterPreviewAsync(token) : await ImageReadGate.EnterReadingAsync(token);
        return await Task.Run(() =>
        {
            try { return Render(index, requested, token); }
            catch (PdfPageIndexChangedException)
            {
                token.ThrowIfCancellationRequested();
                return Render(PageAfterIndexRepair(index), requested, token);
            }
        }, token).ConfigureAwait(false);
    }

    // Native PDF outline is loaded on request; DOCX uses destinations recorded during layout.
    public IReadOnlyList<PdfChapter> ReadChapters(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (convertedChapters is { } converted) return converted;
        if (worker is { } remote)
        {
            var reply = remote.SendAsync(new("chapters"), token).GetAwaiter().GetResult().Reply;
            ApplyWorkerState(reply);
            PdfChapter Map(PdfChapter chapter)
            {
                var page = chapter.PageIndex;
                if (page is { } index)
                {
                    var native = reply.Map is null ? index : reply.Map[index];
                    var logical = pageMap is null ? native : Array.BinarySearch(pageMap, native);
                    page = logical >= 0 ? logical : null;
                }
                return new(chapter.Title, page, chapter.Children.Select(Map).ToArray());
            }
            return (reply.Chapters ?? []).Select(Map).ToArray();
        }
        lock (nativeGate)
        {
            if (macPdf is { } nativePdf)
            {
                PdfChapter Map(PdfChapter chapter)
                {
                    var page = chapter.PageIndex;
                    if (page is { } index && pageMap is not null)
                    {
                        var logical = Array.BinarySearch(pageMap, index); page = logical >= 0 ? logical : null;
                    }
                    return new(chapter.Title, page, chapter.Children.Select(Map).ToArray());
                }
                return nativePdf.ReadChapters(token).Select(Map).ToArray();
            }
            ObjectDisposedException.ThrowIf(document == IntPtr.Zero, this);
            fileReader?.Begin(token);
            var visited = new HashSet<IntPtr>();
            IReadOnlyList<PdfChapter> Read(IntPtr parent, int depth)
            {
                var result = new List<PdfChapter>();
                if (depth >= 32) return result;
                for (var node = Native.FPDFBookmark_GetFirstChild(document, parent); node != IntPtr.Zero;
                    node = Native.FPDFBookmark_GetNextSibling(document, node))
                {
                    token.ThrowIfCancellationRequested();
                    if (visited.Count >= 10000 || !visited.Add(node)) break;
                    var length = Native.FPDFBookmark_GetTitle(node, null, 0);
                    var title = "";
                    if (length is > 2 and <= 65536)
                    {
                        var buffer = new byte[(int)length];
                        Native.FPDFBookmark_GetTitle(node, buffer, length);
                        title = System.Text.Encoding.Unicode.GetString(buffer).TrimEnd('\0');
                    }
                    var destination = Native.FPDFBookmark_GetDest(document, node);
                    if (destination == IntPtr.Zero)
                    {
                        var action = Native.FPDFBookmark_GetAction(node);
                        // Only local GoTo actions. Never execute external files, URLs or JavaScript.
                        if (action != IntPtr.Zero && Native.FPDFAction_GetType(action) == 1)
                            destination = Native.FPDFAction_GetDest(document, action);
                    }
                    var page = destination == IntPtr.Zero ? -1 : Native.FPDFDest_GetDestPageIndex(document, destination);
                    if (page >= 0 && pageMap is not null) page = Array.BinarySearch(pageMap, page);
                    result.Add(new(title, page >= 0 && page < Sizes.Count ? page : null, Read(node, depth + 1)));
                }
                return result;
            }
            var chapters = Read(IntPtr.Zero, 0);
            fileReader?.ThrowIfFailed();
            return chapters;
        }
    }
    public Bitmap Render(int index, PageDecodeSize requested, CancellationToken token)
    {
        if (worker is not null) return RenderAsync(index, requested, token).GetAwaiter().GetResult();
        var pixels = 16_000_000;
        while (true)
        {
            try { return Render(index, requested, token, pixels); }
            catch (OutOfMemoryException) when (pixels > 1_000_000)
            { token.ThrowIfCancellationRequested(); pixels /= 4; }
        }
    }

    private Bitmap Render(int index, PageDecodeSize requested, CancellationToken token, int pixelBudget)
    {
        lock (nativeGate)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(document == IntPtr.Zero && macPdf is null, this);
            fileReader?.Begin(token);
            var size = Sizes is LazySizes lazy ? lazy.Get(index, token) : Sizes[index];
            if (size.Width <= 0 || size.Height <= 0) throw new InvalidDataException("PDF 页面尺寸无效。");
            if (macPdf is { } nativePdf) return nativePdf.Render(pageMap is null ? index : pageMap[index], size, requested, pixelBudget, token);
            var scale = requested.Original ? 1 : Math.Min((double)requested.Width / size.Width, (double)requested.Height / size.Height);
                if (!IsPdf) scale = Math.Min(1, scale);
            scale = Math.Min(scale, Math.Sqrt((double)pixelBudget / ((double)size.Width * size.Height)));
            var width = Math.Max(1, (int)(size.Width * scale)); var height = Math.Max(1, (int)(size.Height * scale));
            width = Math.Min(width, pixelBudget); height = Math.Min(height, pixelBudget / width);
            var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            try
            {
                using var frame = bitmap.Lock();
                var target = Native.FPDFBitmap_CreateEx(width, height, 4, frame.Address, frame.RowBytes);
                if (target == IntPtr.Zero) throw new InvalidDataException("无法创建文档显示页面。");
                try
                {
                    Native.FPDFBitmap_FillRect(target, 0, 0, width, height, 0xffffffff);
                    var page = Native.FPDF_LoadPage(document, pageMap is null ? index : pageMap[index]);
                    if (page == IntPtr.Zero)
                    {
                        fileReader?.ThrowIfFailed();
                        throw new InvalidDataException("无法读取文档页面。");
                    }
                    try
                    {
                        fileReader?.ThrowIfFailed();
                        Native.PauseCallback callback = _ => token.IsCancellationRequested ? 1 : 0;
                        var pause = new Native.Pause { Version = 1, NeedPause = Marshal.GetFunctionPointerForDelegate(callback) };
                        try
                        {
                            var result = Native.FPDF_RenderPageBitmap_Start(target, page, 0, 0, width, height, 0, IsPdf ? 1 : 0, ref pause);
                            while (result == 1)
                            {
                                token.ThrowIfCancellationRequested();
                                result = Native.FPDF_RenderPage_Continue(page, ref pause);
                            }
                            fileReader?.ThrowIfFailed();
                            if (result != 2) throw new InvalidDataException("PDF 页面无法渲染。");
                        }
                        finally { Native.FPDF_RenderPage_Close(page); GC.KeepAlive(callback); }
                    }
                    finally { Native.FPDF_ClosePage(page); }
                }
                finally { Native.FPDFBitmap_Destroy(target); }
                token.ThrowIfCancellationRequested();
                DecodedPageInfo.Register(bitmap, size);
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
    }
    private PdfWorkerSession? closingWorker;
    private readonly object disposalGate = new();
    public async ValueTask DisposeAsync()
    {
        Dispose();
        PdfWorkerSession? remote;
        lock (disposalGate) remote = closingWorker;
        if (remote is not null) await remote.DisposeAsync().ConfigureAwait(false);
    }
    public void Dispose()
    {
        lock (disposalGate)
        {
            var remote = Interlocked.Exchange(ref worker, null);
            if (remote is not null) closingWorker = remote;
            remote?.Dispose();
        }
        lock (nativeGate)
        {
            macPdf?.Dispose(); macPdf = null;
            if (document != IntPtr.Zero) { Native.FPDF_CloseDocument(document); document = IntPtr.Zero; }
            if (memory.IsAllocated) memory.Free();
            fileReader?.Dispose(); fileReader = null;
        }
    }
    private static partial class Native
    {
        private const string Library = "pdfium";
        [StructLayout(LayoutKind.Sequential)] internal struct PageSize { public float Width; public float Height; }
        [StructLayout(LayoutKind.Sequential)] internal struct Pause { public int Version; public IntPtr NeedPause; public IntPtr User; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int PauseCallback(IntPtr pause);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDF_RenderPageBitmap_Start(IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int rotate, int flags, ref Pause pause);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDF_RenderPage_Continue(IntPtr page, ref Pause pause);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern void FPDF_RenderPage_Close(IntPtr page);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern void FPDF_InitLibrary();
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, nuint length, [MarshalAs(UnmanagedType.LPUTF8Str)] string? password);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern uint FPDF_GetLastError();
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDF_GetPageSizeByIndexF(IntPtr document, int index, out PageSize size);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern IntPtr FPDFBookmark_GetFirstChild(IntPtr document, IntPtr parent);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern IntPtr FPDFBookmark_GetNextSibling(IntPtr document, IntPtr bookmark);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern uint FPDFBookmark_GetTitle(IntPtr bookmark, [Out] byte[]? buffer, uint length);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern IntPtr FPDFBookmark_GetDest(IntPtr document, IntPtr bookmark);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern IntPtr FPDFBookmark_GetAction(IntPtr bookmark);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern uint FPDFAction_GetType(IntPtr action);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern IntPtr FPDFAction_GetDest(IntPtr document, IntPtr action);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDFDest_GetDestPageIndex(IntPtr document, IntPtr destination);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDF_GetPageCount(IntPtr document);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern IntPtr FPDF_LoadPage(IntPtr document, int index);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern float FPDF_GetPageWidthF(IntPtr page);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern float FPDF_GetPageHeightF(IntPtr page);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr buffer, int stride);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int rotate, int flags);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern void FPDFBitmap_Destroy(IntPtr bitmap);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern void FPDF_CloseDocument(IntPtr document);
    }
}

public sealed class OfficePageDecoder(IPageDecoder images, Func<OfficeDocumentPages?> current) : IPageDecoder
{
    public bool CanPrefetch(ContentLocation location) => images.CanPrefetch(location);
    public Task<Bitmap> DecodeAsync(ContentLocation location, CancellationToken token) => DecodeAsync(location, token, default);
    public async Task<Bitmap> DecodeAsync(ContentLocation location, CancellationToken token, PageDecodeSize size)
    {
        if (location.DocumentPageIndex is not { } page) return await images.DecodeAsync(location, token, size);
        var pages = current() ?? throw new OperationCanceledException();
        if (!FileOrdering.PathComparer.Equals(pages.SourcePath, location.FilePath)) throw new OperationCanceledException();
        var stamp = ContentDisplayIssues.Capture(location);
        try
        {
            var bitmap = await pages.RenderAsync(page, size, token);
            ContentDisplayIssues.Set(location, ContentDisplayScope.Reading, null, stamp);
            return bitmap;
        }
        catch (Exception error) when (ContentDisplayIssues.IsReadFailure(error))
        { return await FilePlaceholderPages.FromFailureAsync(location, error, token, stamp); }
    }
}
