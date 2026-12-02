using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;

namespace LazyCat.Services;

// ImageIO reads the existing bounded/seekable source, including archive streams.
// Multi-frame content stays with the established animation decoders.
internal sealed class MacImageSourceDecoder(Stream stream, CancellationToken token)
{
    private ExceptionDispatchInfo? failure;
    private readonly byte[] buffer = new byte[64 * 1024];
    private readonly object readGate = new();
    private ReadCallback? reader;
    internal static bool TryDecode(Stream stream, bool archiveMember, PageDecodeSize size, int thumbnailSide,
        CancellationToken token, out Bitmap? bitmap, out ReadingImageSize original)
    {
        bitmap = null; original = default;
        if (!OperatingSystem.IsMacOS() || !stream.CanSeek) return false;
        var position = stream.Position;
        try { return new MacImageSourceDecoder(stream, token).Decode(archiveMember, size, thumbnailSide, out bitmap, out original); }
        finally { stream.Position = position; }
    }
    private nint Read(IntPtr info, IntPtr destination, long position, nuint count)
    {
        try
        {
            lock (readGate)
            {
                token.ThrowIfCancellationRequested();
                stream.Position = position;
                long read = 0;
                while ((ulong)read < (ulong)count)
                {
                    token.ThrowIfCancellationRequested();
                    var take = (int)Math.Min((ulong)count - (ulong)read, (ulong)buffer.Length);
                    var actual = stream.Read(buffer, 0, take);
                    if (actual == 0) break;
                    Marshal.Copy(buffer, 0, new IntPtr(checked(destination.ToInt64() + read)), actual);
                    read += actual;
                }
                return checked((nint)read);
            }
        }
        catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); return 0; }
    }
    private bool Decode(bool archiveMember, PageDecodeSize size, int side, out Bitmap? bitmap, out ReadingImageSize original)
    {
        bitmap = null; original = default;
        var provider = IntPtr.Zero; var source = IntPtr.Zero; var properties = IntPtr.Zero;
        var options = IntPtr.Zero; var maximum = IntPtr.Zero; var image = IntPtr.Zero;
        reader = Read;
        try
        {
            var callbacks = new Callbacks { Read = Marshal.GetFunctionPointerForDelegate(reader) };
            provider = Native.CGDataProviderCreateDirect(IntPtr.Zero, stream.Length, ref callbacks);
            if (provider == IntPtr.Zero) return false;
            options = Native.CFDictionaryCreateMutable(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero);
            if (options == IntPtr.Zero) throw new OutOfMemoryException();
            Native.CFDictionarySetValue(options, Native.Cache, Native.False);
            source = Native.CGImageSourceCreateWithDataProvider(provider, options);
            failure?.Throw(); token.ThrowIfCancellationRequested();
            if (source == IntPtr.Zero || Native.CGImageSourceGetCount(source) != 1) return false;
            properties = Native.CGImageSourceCopyPropertiesAtIndex(source, 0, options);
            if (properties == IntPtr.Zero) return false;
            int Value(IntPtr key)
            {
                var value = Native.CFDictionaryGetValue(properties, key);
                return value != IntPtr.Zero && Native.CFNumberGetValue(value, 3, out var number) ? number : 0;
            }
            var width = Value(Native.PixelWidth); var height = Value(Native.PixelHeight); var orientation = Value(Native.Orientation);
            if (width <= 0 || height <= 0) return false;
            if (archiveMember && (long)width * height > 100000000 && !Native.IsJpeg(source))
                throw new ContentReadLimitException("此图片解码路径仍受包内一亿像素读取限制。");
            original = orientation is >= 5 and <= 8 ? new(height, width) : new(width, height);
            var scale = side > 0 ? Math.Min(1, (double)side / Math.Max(width, height))
                : size.Original ? 1 : Math.Min(1, Math.Min((double)size.Width / original.Width, (double)size.Height / original.Height));
            var max = Math.Max(1, (int)Math.Ceiling(Math.Max(width, height) * scale));
            var targetWidth = Math.Max(1, (int)Math.Ceiling(original.Width * scale));
            var targetHeight = Math.Max(1, (int)Math.Ceiling(original.Height * scale));
            using var budget = ResourceBudget.Shared.Reserve("image-decode", checked((long)targetWidth * targetHeight * 16));
            maximum = Native.CFNumberCreate(IntPtr.Zero, 3, ref max);
            if (maximum == IntPtr.Zero) throw new OutOfMemoryException();
            Native.CFDictionarySetValue(options, Native.FromImageAlways, Native.True);
            Native.CFDictionarySetValue(options, Native.Transform, Native.True);
            Native.CFDictionarySetValue(options, Native.MaxSize, maximum);
            Native.CFDictionarySetValue(options, Native.Cache, Native.False);
            image = Native.CGImageSourceCreateThumbnailAtIndex(source, 0, options);
            failure?.Throw(); token.ThrowIfCancellationRequested();
            if (image == IntPtr.Zero) return false;
            bitmap = Rasterize(image, token);
            return true;
        }
        finally
        {
            if (image != IntPtr.Zero) Native.CGImageRelease(image);
            foreach (var value in new[] { options, maximum, properties, source, provider })
                if (value != IntPtr.Zero) Native.CFRelease(value);
            GC.KeepAlive(reader);
        }
    }
    private static Bitmap Rasterize(IntPtr image, CancellationToken token)
    {
        var width = checked((int)Native.CGImageGetWidth(image)); var height = checked((int)Native.CGImageGetHeight(image));
        var length = checked(width * height * 4);
        var pixels = Marshal.AllocHGlobal(length);
        var color = IntPtr.Zero; var context = IntPtr.Zero;
        try
        {
            color = Native.CGColorSpaceCreateDeviceRGB();
            context = Native.CGBitmapContextCreate(pixels, (nuint)width, (nuint)height, 8, (nuint)(width * 4), color, 0x2002);
            if (context == IntPtr.Zero) throw new IOException("无法创建系统图片解码画布。");
            var rect = new NativeRect { Width = width, Height = height };
            Native.CGContextClearRect(context, rect); Native.CGContextDrawImage(context, rect, image);
            token.ThrowIfCancellationRequested();
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels, new PixelSize(width, height), new Vector(96, 96), width * 4);
        }
        finally
        {
            if (context != IntPtr.Zero) Native.CGContextRelease(context);
            if (color != IntPtr.Zero) Native.CGColorSpaceRelease(color);
            Marshal.FreeHGlobal(pixels);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Callbacks
    { public uint Version; public IntPtr GetPointer, ReleasePointer, Read, ReleaseInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public double X, Y, Width, Height; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint ReadCallback(IntPtr info, IntPtr destination, long position, nuint count);
    private static class Native
    {
        private const string ImageIO = "/System/Library/Frameworks/ImageIO.framework/ImageIO";
        private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private static readonly IntPtr library = NativeLibrary.Load(ImageIO), core = NativeLibrary.Load(CF);
        private static IntPtr Key(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));
        internal static readonly IntPtr PixelWidth = Key("kCGImagePropertyPixelWidth"), PixelHeight = Key("kCGImagePropertyPixelHeight"),
            Orientation = Key("kCGImagePropertyOrientation"), FromImageAlways = Key("kCGImageSourceCreateThumbnailFromImageAlways"),
            Transform = Key("kCGImageSourceCreateThumbnailWithTransform"), MaxSize = Key("kCGImageSourceThumbnailMaxPixelSize"), Cache = Key("kCGImageSourceShouldCache"),
            True = Marshal.ReadIntPtr(NativeLibrary.GetExport(core, "kCFBooleanTrue")), False = Marshal.ReadIntPtr(NativeLibrary.GetExport(core, "kCFBooleanFalse"));
        [DllImport(CG)] internal static extern IntPtr CGDataProviderCreateDirect(IntPtr info, long size, ref Callbacks callbacks);
        [DllImport(ImageIO)] internal static extern IntPtr CGImageSourceCreateWithDataProvider(IntPtr provider, IntPtr options);
        [DllImport(ImageIO)] internal static extern nuint CGImageSourceGetCount(IntPtr source);
        [DllImport(ImageIO)] private static extern IntPtr CGImageSourceGetType(IntPtr source);
        [DllImport(CF)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CFStringGetCString(IntPtr value, [Out] byte[] buffer, nint size, uint encoding);
        internal static bool IsJpeg(IntPtr source)
        {
            var type = CGImageSourceGetType(source);
            var bytes = new byte[64];
            return type != IntPtr.Zero && CFStringGetCString(type, bytes, bytes.Length, 0x08000100)
                && System.Text.Encoding.UTF8.GetString(bytes).TrimEnd('\0') == "public.jpeg";
        }
        [DllImport(ImageIO)] internal static extern IntPtr CGImageSourceCopyPropertiesAtIndex(IntPtr source, nuint index, IntPtr options);
        [DllImport(ImageIO)] internal static extern IntPtr CGImageSourceCreateThumbnailAtIndex(IntPtr source, nuint index, IntPtr options);
        [DllImport(CF)] internal static extern IntPtr CFDictionaryGetValue(IntPtr dictionary, IntPtr key);
        [DllImport(CF)] [return: MarshalAs(UnmanagedType.I1)] internal static extern bool CFNumberGetValue(IntPtr number, int type, out int value);
        [DllImport(CF)] internal static extern IntPtr CFNumberCreate(IntPtr allocator, int type, ref int value);
        [DllImport(CF)] internal static extern IntPtr CFDictionaryCreateMutable(IntPtr allocator, nint capacity, IntPtr keys, IntPtr values);
        [DllImport(CF)] internal static extern void CFDictionarySetValue(IntPtr dictionary, IntPtr key, IntPtr value);
        [DllImport(CF)] internal static extern void CFRelease(IntPtr value);
        [DllImport(CG)] internal static extern nuint CGImageGetWidth(IntPtr image);
        [DllImport(CG)] internal static extern nuint CGImageGetHeight(IntPtr image);
        [DllImport(CG)] internal static extern void CGImageRelease(IntPtr image);
        [DllImport(CG)] internal static extern IntPtr CGColorSpaceCreateDeviceRGB();
        [DllImport(CG)] internal static extern void CGColorSpaceRelease(IntPtr color);
        [DllImport(CG)] internal static extern IntPtr CGBitmapContextCreate(IntPtr data, nuint width, nuint height, nuint bits, nuint rowBytes, IntPtr color, uint info);
        [DllImport(CG)] internal static extern void CGContextClearRect(IntPtr context, NativeRect rect);
        [DllImport(CG)] internal static extern void CGContextDrawImage(IntPtr context, NativeRect rect, IntPtr image);
        [DllImport(CG)] internal static extern void CGContextRelease(IntPtr context);
    }
}
