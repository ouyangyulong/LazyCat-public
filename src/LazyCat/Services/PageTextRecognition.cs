using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;

namespace LazyCat.Services;

internal static partial class PageTextRecognition
{
    private static string WindowsEngine => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR", "tesseract.exe");
    internal static bool IsAvailable => OperatingSystem.IsMacOS()
        || OperatingSystem.IsWindows() && (WindowsSystem.IsAvailable || TesseractAvailable);

    private static bool TesseractAvailable => Path.IsPathFullyQualified(WindowsEngine) && File.Exists(WindowsEngine)
        && new[] { "chi_sim", "chi_tra", "eng", "jpn" }.Any(language =>
            File.Exists(Path.Combine(Path.GetDirectoryName(WindowsEngine)!, "tessdata", language + ".traineddata")));

    internal static PdfPageText Read(Bitmap bitmap, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS()) return ReadWindows(bitmap, token);
        if (bitmap is WriteableBitmap writable) return Mac.Read(writable, token) with { RecognitionBackend = "Apple.Vision" };
        var size = bitmap.PixelSize;
        using var budget = LazyCat.Core.ResourceBudget.Shared.Reserve("mac-ocr-input", checked((long)size.Width * size.Height * 4));
        using var pixels = new WriteableBitmap(size, new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
        using (var buffer = pixels.Lock()) bitmap.CopyPixels(buffer, Avalonia.Platform.AlphaFormat.Premul);
        return Mac.Read(pixels, token) with { RecognitionBackend = "Apple.Vision" };
    }

    private static PdfPageText ReadWindows(Bitmap bitmap, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            return ReadWindowsWithFallback(
                () => WindowsSystem.Read(bitmap, deadline.Token),
                () => TesseractAvailable ? ReadTesseract(bitmap, deadline.Token) with { RecognitionBackend = "Tesseract" }
                    : new("", [], RecognitionUnavailable: true),
                deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new IOException("文字识别超时。"); }
    }

    internal static PdfPageText ReadWindowsWithFallback(Func<PdfPageText?> system, Func<PdfPageText> fallback, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = system();
        token.ThrowIfCancellationRequested();
        return result ?? fallback();
    }

    private static PdfPageText ReadTesseract(Bitmap bitmap, CancellationToken token)
    {
        var executable = WindowsEngine;
        var data = Path.Combine(Path.GetDirectoryName(executable)!, "tessdata");
        var languages = new[] { "chi_sim", "chi_tra", "eng", "jpn" }
            .Where(language => File.Exists(Path.Combine(data, language + ".traineddata"))).ToArray();
        if (languages.Length == 0) return new("", [], RecognitionUnavailable: true);
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "stdin", "stdout", "--tessdata-dir", data, "-l", string.Join('+', languages), "tsv" })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException("无法启动本机文字识别。");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        using var stop = deadline.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        var receive = ReadOutputAsync();
        var error = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            bitmap.Save(process.StandardInput.BaseStream);
            process.StandardInput.Close();
            var output = receive.GetAwaiter().GetResult();
            process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult();
            _ = error.GetAwaiter().GetResult();
            if (process.ExitCode != 0) throw new IOException("本机文字识别失败。");
            return output;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("文字识别超时。");
        }
        finally
        {
            deadline.Cancel();
            try { receive.GetAwaiter().GetResult(); }
            catch (Exception failure) when (failure is IOException or OperationCanceledException or NotSupportedException) { }
            try { error.GetAwaiter().GetResult(); }
            catch (Exception failure) when (failure is IOException or OperationCanceledException) { }
        }

        async Task<PdfPageText> ReadOutputAsync()
        {
            var result = new TextBuilder();
            var previousLine = "";
            var previousEnd = '\0';
            var size = bitmap.PixelSize;
            while (await process.StandardOutput.ReadLineAsync(deadline.Token).ConfigureAwait(false) is { } row)
            {
                var columns = row.Split('\t', 12);
                if (columns.Length != 12 || columns[0] != "5" || !PdfPageText.HasText(columns[11])) continue;
                if (!int.TryParse(columns[6], out var x) || !int.TryParse(columns[7], out var y)
                    || !int.TryParse(columns[8], out var width) || !int.TryParse(columns[9], out var height)) continue;
                var line = string.Join('/', columns, 1, 4);
                var box = new Rect((double)x / size.Width, (double)y / size.Height, (double)width / size.Width, (double)height / size.Height);
                var word = columns[11];
                var separator = previousLine != line ? '\n' : IsCjk(previousEnd) && IsCjk(word[0]) ? '\0' : ' ';
                if (!result.Add(word, separator, (_, _) => box))
                    throw new NotSupportedException("识别出的文字过多。");
                previousLine = line;
                previousEnd = word[^1];
            }
            return result.Build();
        }
    }

    private static bool IsCjk(char character) => character is >= '\u2E80' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF';

    private sealed class TextBuilder
    {
        private readonly StringBuilder text = new();
        private readonly List<(int Offset, int Length, Rect Box)> placements = [];

        public bool Add(string value, char separator, Func<int, int, Rect> bounds)
        {
            if (text.Length + value.Length + 1 > PdfPageText.MaximumCharacters) return false;
            if (text.Length > 0 && separator != '\0') text.Append(separator);
            var start = text.Length;
            text.Append(value);
            var positions = StringInfo.ParseCombiningCharacters(value);
            for (var i = 0; i < positions.Length; i++)
            {
                var offset = positions[i];
                var end = i + 1 == positions.Length ? value.Length : positions[i + 1];
                var box = bounds(offset, end - offset);
                placements.Add((start + offset, end - offset, box));
            }
            return true;
        }

        public PdfPageText Build()
        {
            var bytes = new byte[text.Length * 8];
            foreach (var (offset, length, box) in placements)
                for (var i = offset; i < offset + length; i++)
                    PdfPageText.StoreBox(bytes, i, box.X, box.Y, box.Right, box.Bottom);
            return new(text.ToString(), bytes, Recognized: true);
        }
    }

    private static class Mac
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        static Mac() => NativeLibrary.Load("/System/Library/Frameworks/Vision.framework/Vision");

        public static PdfPageText Read(WriteableBitmap bitmap, CancellationToken token)
        {
            using var pixels = bitmap.Lock();
            var size = bitmap.PixelSize;
            var color = CGColorSpaceCreateDeviceRGB();
            if (color == IntPtr.Zero) throw new OutOfMemoryException();
            IntPtr context;
            try { context = CGBitmapContextCreate(pixels.Address, (nuint)size.Width, (nuint)size.Height, 8, (nuint)pixels.RowBytes, color, 0x2002); }
            finally { CGColorSpaceRelease(color); }
            if (context == IntPtr.Zero) throw new OutOfMemoryException();
            try
            {
                var image = CGBitmapContextCreateImage(context);
                if (image == IntPtr.Zero) throw new IOException("无法读取待识别的图像。");
                try { return ReadImage(image, token); }
                finally { CGImageRelease(image); }
            }
            finally { CGContextRelease(context); }
        }

        private static PdfPageText ReadImage(IntPtr image, CancellationToken token)
        {
            var pool = objc_autoreleasePoolPush();
            var request = IntPtr.Zero;
            var handler = IntPtr.Zero;
            try
            {
                request = Send(Send(objc_getClass("VNRecognizeTextRequest"), Sel("alloc")), Sel("init"));
                var options = Send(objc_getClass("NSDictionary"), Sel("dictionary"));
                handler = Send2(Send(objc_getClass("VNImageRequestHandler"), Sel("alloc")), Sel("initWithCGImage:options:"), image, options);
                if (request == IntPtr.Zero || handler == IntPtr.Zero) throw new IOException("无法初始化文字识别。");
                if (OperatingSystem.IsMacOSVersionAtLeast(13))
                {
                    Send1(request, Sel("setAutomaticallyDetectsLanguage:"), 1);
                    SetLanguages(request);
                }
                var requests = Send1(objc_getClass("NSArray"), Sel("arrayWithObject:"), request);
                token.ThrowIfCancellationRequested();
                if (!Perform(handler, Sel("performRequests:error:"), requests, out _)) throw new IOException("无法识别此图像中的文字。");
                var lines = Send(request, Sel("results"));
                var lineCount = Send(lines, Sel("count")).ToInt64();
                var result = new TextBuilder();
                for (var line = 0; line < lineCount; line++)
                {
                    token.ThrowIfCancellationRequested();
                    var observation = Send1(lines, Sel("objectAtIndex:"), line);
                    var candidates = Send1(observation, Sel("topCandidates:"), 1);
                    var candidate = Send(candidates, Sel("firstObject"));
                    var value = Send(candidate, Sel("string"));
                    if (value == IntPtr.Zero) continue;
                    var text = Marshal.PtrToStringUTF8(Send(value, Sel("UTF8String"))) ?? "";
                    if (!PdfPageText.HasText(text)) continue;
                    if (!result.Add(text, '\n', (offset, length) =>
                    {
                        var rectangle = Box(candidate, Sel("boundingBoxForRange:error:"), new(offset, length), out _);
                        if (rectangle == IntPtr.Zero) rectangle = observation;
                        var bounds = Bounds(rectangle);
                        return new(bounds.X, 1 - bounds.Y - bounds.Height, bounds.Width, bounds.Height);
                    })) throw new NotSupportedException("识别出的文字过多。");
                }
                return result.Build();
            }
            finally
            {
                Send(request, Sel("release"));
                Send(handler, Sel("release"));
                objc_autoreleasePoolPop(pool);
            }
        }

        private static void SetLanguages(IntPtr request)
        {
            var supported = Send1(request, Sel("supportedRecognitionLanguagesAndReturnError:"), IntPtr.Zero);
            var array = Send(objc_getClass("NSMutableArray"), Sel("array"));
            foreach (var code in new[] { "zh-Hans", "zh-Hant", "en-US", "ja-JP" })
            {
                var language = CFStringCreateWithCString(IntPtr.Zero, code, 0x08000100);
                if (language == IntPtr.Zero) continue;
                try { if (Contains(supported, Sel("containsObject:"), language)) Send1(array, Sel("addObject:"), language); }
                finally { CFRelease(language); }
            }
            if (Send(array, Sel("count")) != IntPtr.Zero) Send1(request, Sel("setRecognitionLanguages:"), array);
        }

        private static MacPdfDocument.RectD Bounds(IntPtr rectangle)
        {
            var selector = Sel("boundingBox");
            if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return SendRect(rectangle, selector);
            SendRectX64(out var result, rectangle, selector);
            return result;
        }

        [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern IntPtr Sel(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr target, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send1(IntPtr target, IntPtr selector, nint argument);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send2(IntPtr target, IntPtr selector, IntPtr first, IntPtr second);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool Contains(IntPtr target, IntPtr selector, IntPtr value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool Perform(IntPtr target, IntPtr selector, IntPtr argument, out IntPtr error);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Box(IntPtr target, IntPtr selector, MacPdfDocument.Range range, out IntPtr error);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern MacPdfDocument.RectD SendRect(IntPtr target, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")] private static extern void SendRectX64(out MacPdfDocument.RectD result, IntPtr target, IntPtr selector);
        [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);
        [DllImport(CF)] private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, uint encoding);
        [DllImport(CF)] private static extern void CFRelease(IntPtr value);
        [DllImport(CG)] private static extern IntPtr CGColorSpaceCreateDeviceRGB();
        [DllImport(CG)] private static extern void CGColorSpaceRelease(IntPtr color);
        [DllImport(CG)] private static extern IntPtr CGBitmapContextCreate(IntPtr data, nuint width, nuint height, nuint bits, nuint stride, IntPtr color, uint flags);
        [DllImport(CG)] private static extern IntPtr CGBitmapContextCreateImage(IntPtr context);
        [DllImport(CG)] private static extern void CGImageRelease(IntPtr image);
        [DllImport(CG)] private static extern void CGContextRelease(IntPtr context);
    }
}
