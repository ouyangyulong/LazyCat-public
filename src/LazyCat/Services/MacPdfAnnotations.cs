using System.Runtime.InteropServices;
using System.Text;

namespace LazyCat.Services;

// PDFKit supplies annotation appearances and text geometry. Ordinary page rendering
// stays with the counted random-access Quartz provider.
internal sealed class MacPdfAnnotations : IDisposable
{
    private IntPtr document;
    public MacPdfAnnotations(string path, string? password, int count)
    {
        using var pool = new Pool();
        var bytes = Encoding.UTF8.GetBytes(path);
        var url = Native.CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, bytes, bytes.Length, false);
        if (url == IntPtr.Zero) throw new IOException("无法读取 PDF 路径。");
        try
        {
            document = Native.Send(Native.Send(Native.PdfDocumentClass, Native.Selector("alloc")), Native.Selector("initWithURL:"), url);
            if (document == IntPtr.Zero) throw new InvalidDataException("无法读取 PDF 页面。");
            if (Native.GetBool(document, Native.Selector("isLocked")))
            {
                var text = Native.CFStringCreateWithCString(IntPtr.Zero, password ?? "", 0x08000100);
                try
                {
                    if (text == IntPtr.Zero || !Native.GetBool(document, Native.Selector("unlockWithPassword:"), text))
                        throw new PdfPasswordException();
                }
                finally { if (text != IntPtr.Zero) Native.CFRelease(text); }
            }
            if (Native.Send(document, Native.Selector("pageCount")).ToInt64() != count)
                throw new InvalidDataException("PDFKit 的页序与阅读页序不一致。");
        }
        catch { Dispose(); throw; }
        finally { Native.CFRelease(url); }
    }

    public void Draw(int index, IntPtr context, double scaleX, double scaleY)
    {
        using var pool = new Pool();
        var page = Native.Send(document, Native.Selector("pageAtIndex:"), (IntPtr)index);
        if (page == IntPtr.Zero) throw new InvalidDataException("无法读取 PDF 批注页面。");
        Native.SetBool(page, Native.Selector("setDisplaysAnnotations:"), true);
        Native.CGContextScaleCTM(context, scaleX, scaleY);
        Native.Draw(page, Native.Selector("drawWithBox:toContext:"), 1, context);
    }

    internal PdfPageText ReadText(int index, Action<byte[], int, MacPdfDocument.RectD> store)
    {
        using var pool = new Pool();
        var page = Native.Send(document, Native.Selector("pageAtIndex:"), index);
        if (page == IntPtr.Zero) throw new InvalidDataException("无法读取 PDF 文字页。");
        var value = Native.Send(page, Native.Selector("string"));
        if (value == IntPtr.Zero) return new("", []);
        var length = Native.CFStringGetLength(value);
        if (length == 0) return new("", []);
        if (length > PdfPageText.MaximumCharacters) throw new NotSupportedException("此 PDF 页文字过多。");
        var text = string.Create((int)length, value, static (output, source) =>
        {
            unsafe
            {
                fixed (char* buffer = output)
                    Native.CFStringGetCharacters(source, new(0, output.Length), (IntPtr)buffer);
            }
        });
        if (!PdfPageText.HasText(text)) return new("", []);
        var count = Math.Min(text.Length, (int)Native.Send(page, Native.Selector("numberOfCharacters")).ToInt64());
        var boxes = new byte[text.Length * 8];
        var bounds = Native.Selector("characterBoundsAtIndex:");
        for (var i = 0; i < count; i++)
            store(boxes, i, Native.CharacterBounds(page, bounds, i));
        return new(text, boxes);
    }

    public void Dispose()
    {
        if (document == IntPtr.Zero) return;
        using var pool = new Pool();
        Native.Send(document, Native.Selector("release")); document = IntPtr.Zero;
    }
    private sealed class Pool : IDisposable
    {
        private readonly IntPtr value = Native.objc_autoreleasePoolPush();
        public void Dispose() => Native.objc_autoreleasePoolPop(value);
    }
    private static class Native
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        static Native() { NativeLibrary.Load("/System/Library/Frameworks/Quartz.framework/Frameworks/PDFKit.framework/PDFKit"); }
        internal static IntPtr PdfDocumentClass => objc_getClass("PDFDocument");
        [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC, EntryPoint = "sel_registerName")] internal static extern IntPtr Selector(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern IntPtr Send(IntPtr value, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern IntPtr Send(IntPtr value, IntPtr selector, IntPtr argument);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool GetBool(IntPtr value, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool GetBool(IntPtr value, IntPtr selector, IntPtr argument);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern void SetBool(IntPtr value, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool argument);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern void Draw(IntPtr value, IntPtr selector, nint box, IntPtr context);
        [DllImport(ObjC)] internal static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] internal static extern void objc_autoreleasePoolPop(IntPtr pool);
        [DllImport(CF)] internal static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte[] bytes, nint length, [MarshalAs(UnmanagedType.I1)] bool directory);
        [DllImport(CF)] internal static extern IntPtr CFStringCreateWithCString(IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);
        [DllImport(CF)] internal static extern void CFRelease(IntPtr value);
        [DllImport(CF)] internal static extern nint CFStringGetLength(IntPtr value);
        [DllImport(CF)] internal static extern void CFStringGetCharacters(IntPtr value, MacPdfDocument.Range range, IntPtr output);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern MacPdfDocument.RectD SendRect(IntPtr value, IntPtr selector, nint index);
        [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")] private static extern void SendRectX64(out MacPdfDocument.RectD result, IntPtr value, IntPtr selector, nint index);
        internal static MacPdfDocument.RectD CharacterBounds(IntPtr value, IntPtr selector, nint index)
        {
            if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return SendRect(value, selector, index);
            SendRectX64(out var result, value, selector, index);
            return result;
        }
        [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")] internal static extern void CGContextScaleCTM(IntPtr context, double x, double y);
    }
}
