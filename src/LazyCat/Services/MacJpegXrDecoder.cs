using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;
using SkiaSharp;

namespace LazyCat.Services;

[SupportedOSPlatform("macos")]
public static unsafe class MacJpegXrDecoder
{
    private static readonly Lazy<NativeApi> api = new(() => new NativeApi());
    private static readonly ReadCallback read = Read;
    private static readonly SeekCallback seek = Seek;

    internal static (ReadingImageSize Size, Vector Dpi) ReadInfo(Stream stream, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        stream.Position = 0;
        var native = api.Value;
        var context = new Input(stream, token);
        var handle = GCHandle.Alloc(context);
        nint decoder = 0;
        try
        {
            Check(native.Open(read, seek, GCHandle.ToIntPtr(handle), checked((ulong)stream.Length), out decoder, out var info), context);
            return (info.Orientation >= 4 ? new(info.Height, info.Width) : new(info.Width, info.Height), Resolution(info));
        }
        finally
        {
            if (decoder != 0) native.Close(decoder);
            handle.Free();
        }
    }

    public static Bitmap Decode(Stream stream, bool archiveMember, PageDecodeSize size, CancellationToken token,
        out ReadingImageSize originalSize, int thumbnailSide = 0)
    {
        token.ThrowIfCancellationRequested();
        if (!stream.CanSeek) throw new NotSupportedException("JPEG XR 读取需要可定位的流。");
        stream.Position = 0;
        var native = api.Value;
        var context = new Input(stream, token);
        var handle = GCHandle.Alloc(context);
        nint decoder = 0;
        try
        {
            Check(native.Open(read, seek, GCHandle.ToIntPtr(handle), checked((ulong)stream.Length), out decoder, out var info), context);
            if (archiveMember && (long)info.Width * info.Height > 100000000)
                throw new NotSupportedException($"图片尺寸 {info.Width} × {info.Height}，超过当前包内图片一亿像素的读取限制。");
            var swap = info.Orientation >= 4;
            originalSize = swap ? new(info.Height, info.Width) : new(info.Width, info.Height);
            var target = AnimationPixels.Target(originalSize, size, thumbnailSide);
            var targetWidth = swap ? target.Height : target.Width;
            var targetHeight = swap ? target.Width : target.Height;
            var factor = 1;
            while (factor < 16 && (info.Width + factor * 2 - 1L) / (factor * 2) >= targetWidth
                && (info.Height + factor * 2 - 1L) / (factor * 2) >= targetHeight) factor *= 2;
            var width = checked((int)((info.Width + factor - 1L) / factor));
            var height = checked((int)((info.Height + factor - 1L) / factor));
            if ((long)width * height * 4 > 512L * 1024 * 1024)
                throw new OutOfMemoryException("JPEG XR 解码像素超过本次读取上限。");
            using var profile = ReadProfile(native, decoder, context);
            using var srgb = SKColorSpace.CreateSrgb();
            using var pixels = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul, profile ?? srgb));
            if (pixels.GetPixels() == 0) throw new OutOfMemoryException();
            Check(native.Decode(decoder, factor, pixels.GetPixels(), width, height, pixels.RowBytes), context);
            using var normalized = width == targetWidth && height == targetHeight && profile is null ? null
                : Normalize(pixels, targetWidth, targetHeight, srgb);
            var origin = info.Orientation switch
            {
                1 => SKEncodedOrigin.BottomLeft, 2 => SKEncodedOrigin.TopRight, 3 => SKEncodedOrigin.BottomRight,
                4 => SKEncodedOrigin.RightTop, 5 => SKEncodedOrigin.RightBottom,
                6 => SKEncodedOrigin.LeftTop, 7 => SKEncodedOrigin.LeftBottom, _ => SKEncodedOrigin.TopLeft
            };
            using var oriented = origin == SKEncodedOrigin.TopLeft ? null : StreamImageDecoder.Orient(normalized ?? pixels, origin, swap);
            var output = oriented ?? normalized ?? pixels;
            token.ThrowIfCancellationRequested();
            var bitmap = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, output.GetPixels(),
                new PixelSize(output.Width, output.Height), Resolution(info), output.RowBytes);
            if (token.IsCancellationRequested) { bitmap.Dispose(); token.ThrowIfCancellationRequested(); }
            return bitmap;
        }
        finally
        {
            if (decoder != 0) native.Close(decoder);
            handle.Free();
        }
    }

    private static Vector Resolution(ImageInfo info)
    {
        var dpi = new Vector(info.DpiX > 0 && float.IsFinite(info.DpiX) ? info.DpiX : 96,
            info.DpiY > 0 && float.IsFinite(info.DpiY) ? info.DpiY : 96);
        return info.Orientation >= 4 ? new Vector(dpi.Y, dpi.X) : dpi;
    }

    private static SKBitmap Normalize(SKBitmap source, int width, int height, SKColorSpace srgb)
    {
        var output = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul, srgb));
        try
        {
            if (output.GetPixels() == 0) throw new OutOfMemoryException();
            using var canvas = new SKCanvas(output);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, BlendMode = SKBlendMode.Src };
            canvas.DrawBitmap(source, new SKRect(0, 0, width, height), paint);
            return output;
        }
        catch { output.Dispose(); throw; }
    }

    private static SKColorSpace? ReadProfile(NativeApi native, nint decoder, Input context)
    {
        uint size = 0;
        var error = native.Profile(decoder, 0, ref size);
        context.ThrowIfFailed();
        if (error != 0 || size == 0 || size > 4 * 1024 * 1024) return null;
        var bytes = new byte[size];
        fixed (byte* pointer = bytes) error = native.Profile(decoder, (nint)pointer, ref size);
        context.ThrowIfFailed();
        return error == 0 ? SKColorSpace.CreateIcc(bytes) : null;
    }

    private sealed class Input(Stream stream, CancellationToken token)
    {
        public Stream Stream { get; } = stream;
        public CancellationToken Token { get; } = token;
        public ExceptionDispatchInfo? Failure;
        public void ThrowIfFailed() { Failure?.Throw(); Token.ThrowIfCancellationRequested(); }
    }
    private static int Read(nint user, nint destination, nuint count)
    {
        var input = (Input)GCHandle.FromIntPtr(user).Target!;
        try
        {
            input.ThrowIfFailed();
            while (count > 0)
            {
                input.Token.ThrowIfCancellationRequested();
                var chunk = (int)Math.Min((ulong)count, 65536);
                input.Stream.ReadExactly(new Span<byte>((void*)destination, chunk));
                destination += chunk; count -= (nuint)chunk;
            }
            return 0;
        }
        catch (Exception error) { input.Failure ??= ExceptionDispatchInfo.Capture(error); return 1; }
    }
    private static int Seek(nint user, ulong position)
    {
        var input = (Input)GCHandle.FromIntPtr(user).Target!;
        try
        {
            input.ThrowIfFailed();
            if (position > (ulong)input.Stream.Length) throw new InvalidDataException("JPEG XR 数据超出文件范围。");
            input.Stream.Position = checked((long)position);
            return 0;
        }
        catch (Exception error) { input.Failure ??= ExceptionDispatchInfo.Capture(error); return 1; }
    }
    private static void Check(int error, Input context)
    {
        context.ThrowIfFailed();
        if (error == -101) throw new OutOfMemoryException("JPEG XR 解码所需内存不足。");
        if (error == -106) throw new NotSupportedException("暂不支持此 JPEG XR 像素格式。");
        if (error != 0) throw new InvalidDataException($"JPEG XR 图片数据无法解析（{error}）。");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ImageInfo { public int Width, Height, Orientation; public float DpiX, DpiY; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ReadCallback(nint user, nint destination, nuint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SeekCallback(nint user, ulong position);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int OpenDecoder(ReadCallback read, SeekCallback seek, nint user, ulong length, out nint decoder, out ImageInfo info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DecodePixels(nint decoder, int factor, nint pixels, int width, int height, int stride);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ReadColorProfile(nint decoder, nint buffer, ref uint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void CloseDecoder(nint decoder);
    private sealed class NativeApi
    {
        // One module, with independent request-owned decoder/stream/context lifetimes.
        private readonly nint module;
        public OpenDecoder Open { get; }
        public DecodePixels Decode { get; }
        public ReadColorProfile Profile { get; }
        public CloseDecoder Close { get; }
        public NativeApi()
        {
            try
            {
                module = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "runtimes", "osx", "native", "liblazycatjxr.dylib"));
                // The existing signed library retains its exports until rebuilt on macOS.
                var prefix = NativeLibrary.TryGetExport(module, "lazycat_jxr_open", out _) ? "lazycat_jxr_" : "book_jxr_";
                T Export<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module, prefix + name));
                Open = Export<OpenDecoder>("open"); Decode = Export<DecodePixels>("decode");
                Profile = Export<ReadColorProfile>("profile"); Close = Export<CloseDecoder>("close");
            }
            catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                if (module != 0) NativeLibrary.Free(module);
                throw new ImageCodecUnavailableException(error);
            }
        }
    }
}
