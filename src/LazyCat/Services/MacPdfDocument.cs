using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;

namespace LazyCat.Services;

// Core Graphics is used only inside the PDF worker on macOS. The shared reader owns
// navigation, pairing, zoom and cancellation; no PDFView or temporary PDF is created.
internal sealed class MacPdfDocument : IDisposable
{
    private readonly FileStream file;
    private readonly ReadCallback read;
    private readonly DateTime modified;
    private readonly long length;
    private long bytesRead;
    private ExceptionDispatchInfo? failure;
    private IntPtr provider;
    private IntPtr document;
    private readonly string path;
    private string? password;
    private readonly SourceVersion stamp;
    private MacPdfAnnotations? annotations;
    public int Count { get; private set; }
    public int OriginalCount { get; private set; }
    public string SourcePath => path;
    public long BytesRead => Interlocked.Read(ref bytesRead);

    public MacPdfDocument(string path, string? password, CancellationToken token, bool deferPassword = false)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        this.path = path; this.password = password;
        stamp = ContentDisplayIssues.Capture(ContentLocation.Local(path));
        file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess);
        length = file.Length; modified = File.GetLastWriteTimeUtc(file.SafeFileHandle);
        read = Read;
        try
        {
            var callbacks = new DirectCallbacks { Read = Marshal.GetFunctionPointerForDelegate(read) };
            provider = Native.CGDataProviderCreateDirect(IntPtr.Zero, length, ref callbacks);
            if (provider == IntPtr.Zero) throw new IOException("无法创建 PDF 读取通道。");
            document = Native.CGPDFDocumentCreateWithProvider(provider);
            Validate(token);
            if (document == IntPtr.Zero) throw new InvalidDataException("无法读取 PDF，文件可能损坏或加密方式不受支持。");
            if (!deferPassword) Unlock(password, token);
        }
        catch { Dispose(); throw; }
    }

    public void Unlock(string? suppliedPassword, CancellationToken token)
    {
        Validate(token);
        if (!Native.CGPDFDocumentIsUnlocked(document) &&
            (suppliedPassword is null || !Native.CGPDFDocumentUnlockWithPassword(document, suppliedPassword))) throw new PdfPasswordException();
        password = suppliedPassword;
        if (Count > 0) return;
        var count = Native.CGPDFDocumentGetNumberOfPages(document);
        if (count == 0 || count > int.MaxValue) throw new InvalidDataException("PDF 没有可读取的页面，或页数无法表示。");
        OriginalCount = (int)count;
        // Quartz compacts missing page references, but retains the declared count.
        // Check only the tail, not every page's dimensions or contents at open.
        while (count > 0 && Native.CGPDFDocumentGetPage(document, count) == IntPtr.Zero)
        { Validate(token); count--; }
        if (count == 0) throw new InvalidDataException("PDF 没有可读取的页面。");
        Count = (int)count;
        Validate(token);
    }

    private unsafe nuint Read(IntPtr info, IntPtr buffer, long position, nuint count)
    {
        try
        {
            // Core Graphics can request a buffer extending beyond EOF. Return a short read.
            // Never signal cancellation as a corrupt byte range inside the native parser.
            if (position < 0) throw new IOException("PDF 读取范围无效。");
            if (position >= length) return 0;
            var remaining = Math.Min((ulong)count, (ulong)(length - position));
            nuint total = 0;
            while (remaining > 0)
            {
                var size = (int)Math.Min(remaining, 65536UL);
                var amount = RandomAccess.Read(file.SafeFileHandle, new Span<byte>((void*)buffer, size), position);
                if (amount == 0) throw new EndOfStreamException("PDF 数据已改变或未完整读取，请刷新后重试。");
                Interlocked.Add(ref bytesRead, amount);
                position += amount; buffer += amount; total += (nuint)amount; remaining -= (uint)amount;
            }
            return total;
        }
        catch (Exception error) { Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(error), null); return 0; }
    }

    private void Validate(CancellationToken token)
    {
        failure?.Throw(); token.ThrowIfCancellationRequested();
        if (RandomAccess.GetLength(file.SafeFileHandle) != length || File.GetLastWriteTimeUtc(file.SafeFileHandle) != modified)
            throw new ContentSourceChangedException();
        if (ContentDisplayIssues.Capture(ContentLocation.Local(path)) != stamp) throw new ContentSourceChangedException();
    }

    private IntPtr Page(int index, CancellationToken token)
    {
        Validate(token); ObjectDisposedException.ThrowIf(document == IntPtr.Zero, this);
        if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
        var page = Native.CGPDFDocumentGetPage(document, (nuint)index + 1);
        Validate(token); return page;
    }

    public bool HasPage(int index, CancellationToken token) => Page(index, token) != IntPtr.Zero;

    internal PdfPageText ReadText(int index, CancellationToken token)
    {
        var page = Page(index, token);
        if (page == IntPtr.Zero) throw new InvalidDataException("无法读取 PDF 文字页。");
        if (!Native.CGPDFDocumentAllowsCopying(document)) throw new NotSupportedException("此 PDF 未授权复制文字。");
        var crop = EffectiveBox(page);
        var rotated = Math.Abs(Native.CGPDFPageGetRotationAngle(page) % 180) == 90;
        var width = rotated ? crop.Height : crop.Width;
        var height = rotated ? crop.Width : crop.Height;
        if (width <= 0 || height <= 0) throw new InvalidDataException("PDF 页面尺寸无效。");
        var transform = Native.CGPDFPageGetDrawingTransform(page, 1, new(0, 0, width, height), 0, true);
        annotations ??= new MacPdfAnnotations(path, password, Count);
        var result = annotations.ReadText(index, (boxes, position, rect) =>
        {
            if (rect.Width <= 0 || rect.Height <= 0) return;
            var x = transform.A * rect.X + transform.C * rect.Y + transform.X;
            var y = transform.B * rect.X + transform.D * rect.Y + transform.Y;
            var x2 = x + transform.A * rect.Width + transform.C * rect.Height;
            var y2 = y + transform.B * rect.Width + transform.D * rect.Height;
            PdfPageText.StoreBox(boxes, position, Math.Min(x, x2) / width, 1 - Math.Max(y, y2) / height,
                Math.Max(x, x2) / width, 1 - Math.Min(y, y2) / height);
        });
        Validate(token);
        return result;
    }

    private static RectD EffectiveBox(IntPtr page)
    {
        var crop = Native.CGPDFPageGetBoxRect(page, 1);
        var media = Native.CGPDFPageGetBoxRect(page, 0);
        var x = Math.Max(crop.X, media.X); var y = Math.Max(crop.Y, media.Y);
        return new(x, y, Math.Max(0, Math.Min(crop.X + crop.Width, media.X + media.Width) - x),
            Math.Max(0, Math.Min(crop.Y + crop.Height, media.Y + media.Height) - y));
    }

    public ReadingImageSize ReadSize(int index, CancellationToken token)
    {
        var page = Page(index, token);
        if (page == IntPtr.Zero) return default;
        var box = EffectiveBox(page); // Match the drawing transform's CropBox / MediaBox intersection.
        var width = box.Width * 96 / 72; var height = box.Height * 96 / 72;
        if (Math.Abs(Native.CGPDFPageGetRotationAngle(page) % 180) == 90) (width, height) = (height, width);
        Validate(token);
        return !double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue
            ? default : new(Math.Max(1, (int)width), Math.Max(1, (int)height));
    }

    public Bitmap Render(int index, ReadingImageSize size, PageDecodeSize requested, int budget, CancellationToken token)
    {
        var page = Page(index, token);
        if (page == IntPtr.Zero) throw new InvalidDataException("无法读取 PDF 页面。");
        var scale = requested.Original ? 1 : Math.Min((double)requested.Width / size.Width, (double)requested.Height / size.Height);
        scale = Math.Min(scale, Math.Sqrt((double)budget / ((double)size.Width * size.Height)));
        var width = Math.Min(budget, Math.Max(1, (int)(size.Width * scale)));
        var height = Math.Min(budget / width, Math.Max(1, (int)(size.Height * scale)));
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        try
        {
            using var pixels = bitmap.Lock();
            var color = Native.CGColorSpaceCreateDeviceRGB();
            if (color == IntPtr.Zero) throw new OutOfMemoryException();
            IntPtr context;
            try { context = Native.CGBitmapContextCreate(pixels.Address, (nuint)width, (nuint)height, 8, (nuint)pixels.RowBytes, color, 0x2002); }
            finally { Native.CGColorSpaceRelease(color); }
            if (context == IntPtr.Zero) throw new OutOfMemoryException();
            try
            {
                var rect = new RectD(0, 0, width, height);
                Native.CGContextSetRGBFillColor(context, 1, 1, 1, 1); Native.CGContextFillRect(context, rect);
                var box = EffectiveBox(page);
                var naturalWidth = box.Width; var naturalHeight = box.Height;
                if (Math.Abs(Native.CGPDFPageGetRotationAngle(page) % 180) == 90) (naturalWidth, naturalHeight) = (naturalHeight, naturalWidth);
                var dictionary = Native.CGPDFPageGetDictionary(page);
                if (Native.CGPDFDictionaryGetArray(dictionary, "Annots", out var items) && Native.CGPDFArrayGetCount(items) > 0)
                {
                    annotations ??= new MacPdfAnnotations(path, password, Count);
                    annotations.Draw(index, context, width / naturalWidth, height / naturalHeight);
                }
                else
                {
                    // Quartz's convenience transform can leave a small page unscaled
                    // inside a larger destination. Apply the requested raster scale explicitly.
                    Native.CGContextScaleCTM(context, width / naturalWidth, height / naturalHeight);
                    Native.CGContextConcatCTM(context, Native.CGPDFPageGetDrawingTransform(page, 1, new(0, 0, naturalWidth, naturalHeight), 0, true));
                    Native.CGContextDrawPDFPage(context, page);
                }
            }
            finally { Native.CGContextRelease(context); }
            Validate(token); DecodedPageInfo.Register(bitmap, size); return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    public IReadOnlyList<PdfChapter> ReadChapters(CancellationToken token)
    {
        Validate(token);
        var root = Native.CGPDFDocumentGetOutline(document); // Borrowed CFDictionary.
        var visited = new HashSet<IntPtr>();
        IReadOnlyList<PdfChapter> Children(IntPtr node, int depth)
        {
            if (node == IntPtr.Zero || depth >= 32) return [];
            var children = Native.CFDictionaryGetValue(node, Native.ChildrenKey);
            if (children == IntPtr.Zero || Native.CFGetTypeID(children) != Native.CFArrayGetTypeID()) return [];
            var result = new List<PdfChapter>();
            for (nint i = 0; i < Native.CFArrayGetCount(children) && visited.Count < 10000; i++)
            {
                token.ThrowIfCancellationRequested();
                var child = Native.CFArrayGetValueAtIndex(children, i);
                if (child == IntPtr.Zero || Native.CFGetTypeID(child) != Native.CFDictionaryGetTypeID() || !visited.Add(child)) continue;
                var title = Native.CFDictionaryGetValue(child, Native.TitleKey);
                var text = "";
                if (title != IntPtr.Zero && Native.CFGetTypeID(title) == Native.CFStringGetTypeID())
                {
                    var length = (nint)Math.Min(32768L, (long)Native.CFStringGetLength(title));
                    var chars = Marshal.AllocHGlobal(checked((int)length * 2));
                    try { Native.CFStringGetCharacters(title, new(0, length), chars); text = Marshal.PtrToStringUni(chars, (int)length) ?? ""; }
                    finally { Marshal.FreeHGlobal(chars); }
                }
                var destination = Native.CFDictionaryGetValue(child, Native.DestinationKey);
                int? page = null;
                // URLs and other external actions are never executed or navigated.
                if (destination != IntPtr.Zero && Native.CFGetTypeID(destination) == Native.CFNumberGetTypeID()
                    && Native.CFNumberGetValue(destination, 4, out long number) && number >= 1 && number <= Count) page = (int)number - 1;
                result.Add(new(text, page, Children(child, depth + 1)));
            }
            return result;
        }
        var result = Children(root, 0); Validate(token); return result;
    }

    public void Dispose()
    {
        annotations?.Dispose(); annotations = null;
        if (document != IntPtr.Zero) { Native.CGPDFDocumentRelease(document); document = IntPtr.Zero; }
        if (provider != IntPtr.Zero) { Native.CGDataProviderRelease(provider); provider = IntPtr.Zero; }
        file.Dispose(); GC.KeepAlive(read);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nuint ReadCallback(IntPtr info, IntPtr buffer, long position, nuint count);
    [StructLayout(LayoutKind.Sequential)] private struct DirectCallbacks { public uint Version; public IntPtr GetPointer, ReleasePointer, Read, ReleaseInfo; }
    [StructLayout(LayoutKind.Sequential)] internal readonly record struct RectD(double X, double Y, double Width, double Height);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct Transform(double A, double B, double C, double D, double X, double Y);
    [StructLayout(LayoutKind.Sequential)] internal readonly record struct Range(nint Location, nint Length);
    private static class Native
    {
        private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private static readonly IntPtr library = NativeLibrary.Load(CG);
        public static readonly IntPtr ChildrenKey = Marshal.ReadIntPtr(NativeLibrary.GetExport(library, "kCGPDFOutlineChildren"));
        public static readonly IntPtr TitleKey = Marshal.ReadIntPtr(NativeLibrary.GetExport(library, "kCGPDFOutlineTitle"));
        public static readonly IntPtr DestinationKey = Marshal.ReadIntPtr(NativeLibrary.GetExport(library, "kCGPDFOutlineDestination"));
        [DllImport(CG)] internal static extern IntPtr CGDataProviderCreateDirect(IntPtr info, long size, ref DirectCallbacks callbacks);
        [DllImport(CG)] internal static extern void CGDataProviderRelease(IntPtr value);
        [DllImport(CG)] internal static extern IntPtr CGPDFDocumentCreateWithProvider(IntPtr provider);
        [DllImport(CG)] internal static extern void CGPDFDocumentRelease(IntPtr value);
        [DllImport(CG)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGPDFDocumentIsUnlocked(IntPtr value);
        [DllImport(CG)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGPDFDocumentAllowsCopying(IntPtr value);
        [DllImport(CG)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGPDFDocumentUnlockWithPassword(IntPtr value, [MarshalAs(UnmanagedType.LPUTF8Str)] string password);
        [DllImport(CG)] internal static extern nuint CGPDFDocumentGetNumberOfPages(IntPtr value);
        [DllImport(CG)] internal static extern IntPtr CGPDFDocumentGetPage(IntPtr value, nuint number);
        [DllImport(CG)] internal static extern IntPtr CGPDFDocumentGetOutline(IntPtr value);
        [DllImport(CG)] internal static extern RectD CGPDFPageGetBoxRect(IntPtr page, int box);
        [DllImport(CG)] internal static extern int CGPDFPageGetRotationAngle(IntPtr page);
        [DllImport(CG)] internal static extern IntPtr CGPDFPageGetDictionary(IntPtr page);
        [DllImport(CG)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CGPDFDictionaryGetArray(IntPtr dictionary, [MarshalAs(UnmanagedType.LPUTF8Str)] string key, out IntPtr array);
        [DllImport(CG)] internal static extern nuint CGPDFArrayGetCount(IntPtr array);
        [DllImport(CG)] internal static extern Transform CGPDFPageGetDrawingTransform(IntPtr page, int box, RectD rect, int rotation, [MarshalAs(UnmanagedType.I1)] bool preserve);
        [DllImport(CG)] internal static extern IntPtr CGColorSpaceCreateDeviceRGB();
        [DllImport(CG)] internal static extern void CGColorSpaceRelease(IntPtr value);
        [DllImport(CG)] internal static extern IntPtr CGBitmapContextCreate(IntPtr data, nuint width, nuint height, nuint bits, nuint stride, IntPtr color, uint flags);
        [DllImport(CG)] internal static extern void CGContextSetRGBFillColor(IntPtr context, double red, double green, double blue, double alpha);
        [DllImport(CG)] internal static extern void CGContextFillRect(IntPtr context, RectD rect);
        [DllImport(CG)] internal static extern void CGContextScaleCTM(IntPtr context, double x, double y);
        [DllImport(CG)] internal static extern void CGContextConcatCTM(IntPtr context, Transform transform);
        [DllImport(CG)] internal static extern void CGContextDrawPDFPage(IntPtr context, IntPtr page);
        [DllImport(CG)] internal static extern void CGContextRelease(IntPtr context);
        [DllImport(CF)] internal static extern nuint CFGetTypeID(IntPtr value);
        [DllImport(CF)] internal static extern nuint CFArrayGetTypeID();
        [DllImport(CF)] internal static extern nuint CFDictionaryGetTypeID();
        [DllImport(CF)] internal static extern nuint CFStringGetTypeID();
        [DllImport(CF)] internal static extern nuint CFNumberGetTypeID();
        [DllImport(CF)] internal static extern IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);
        [DllImport(CF)] internal static extern nint CFArrayGetCount(IntPtr array);
        [DllImport(CF)] internal static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
        [DllImport(CF)] internal static extern nint CFStringGetLength(IntPtr text);
        [DllImport(CF)] internal static extern void CFStringGetCharacters(IntPtr text, Range range, IntPtr chars);
        [DllImport(CF)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CFNumberGetValue(IntPtr number, int type, out long value);
    }
}
