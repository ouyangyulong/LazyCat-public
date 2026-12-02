using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;
using SkiaSharp;

namespace LazyCat.Services;

// WIC reads the full image, never the Shell's potentially cached thumbnail.
// All native objects and the stream bridge live on this worker thread only.
[SupportedOSPlatform("windows")]
public static unsafe class WindowsImageDecoder
{
    public static Bitmap Decode(Stream stream, bool archiveMember, PageDecodeSize size, CancellationToken token,
        out ReadingImageSize originalSize, int thumbnailSide)
    {
        var initialized = CoInitializeEx(0, 0);
        if (initialized < 0 && initialized != unchecked((int)0x80010106)) Marshal.ThrowExceptionForHR(initialized);
        nint factory = 0, decoder = 0, frame = 0, scaler = 0, converter = 0, input = 0;
        var bridge = new ImageStream(stream, token);
        try
        {
            token.ThrowIfCancellationRequested();
            var clsid = new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a");
            var iid = new Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
            Check(CoCreateInstance(&clsid, 0, 1, &iid, &factory));
            input = Marshal.GetComInterfaceForObject(bridge, typeof(IImageStream));
            // IWICImagingFactory::CreateDecoderFromStream (metadata on demand).
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, nint*, int>)Slot(factory, 4))
                (factory, input, 0, 0, &decoder));
            // IWICBitmapDecoder::GetFrame: first image for multi-frame containers.
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(decoder, 13))(decoder, 0, &frame));
            uint width = 0, height = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, uint*, int>)Slot(frame, 3))(frame, &width, &height));
            if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue)
                throw new InvalidDataException("图片尺寸无效。");
            originalSize = new((int)width, (int)height);
            if (archiveMember && (long)width * height > 100000000)
                throw new NotSupportedException($"图片尺寸 {width} × {height}，超过当前包内图片一亿像素的读取限制。");
            var scale = thumbnailSide > 0 ? Math.Min(1, (double)thumbnailSide / Math.Max(width, height))
                : size.Original ? 1 : Math.Min(1, Math.Min((double)size.Width / width, (double)size.Height / height));
            var targetWidth = Math.Max(1, (int)(width * scale));
            var targetHeight = Math.Max(1, (int)(height * scale));
            var source = frame;
            if (targetWidth != width || targetHeight != height)
            {
                Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(factory, 11))(factory, &scaler));
                // IWICBitmapScaler::Initialize, Fant interpolation.
                Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, int>)Slot(scaler, 8))
                    (scaler, frame, (uint)targetWidth, (uint)targetHeight, 3));
                source = scaler;
            }
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(factory, 10))(factory, &converter));
            var pbgra = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc910");
            // IWICFormatConverter::Initialize: premultiplied BGRA, no dithering/palette.
            Check(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, uint, nint, double, uint, int>)Slot(converter, 8))
                (converter, source, &pbgra, 0, 0, 0, 0));
            token.ThrowIfCancellationRequested();
            var byteCount = checked((long)targetWidth * targetHeight * 4);
            if (byteCount > uint.MaxValue) throw new OutOfMemoryException();
            using var pixels = new SKBitmap(new SKImageInfo(targetWidth, targetHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (pixels.GetPixels() == 0) throw new OutOfMemoryException();
            // IWICBitmapSource::CopyPixels. The native buffer is copied into an immutable Avalonia bitmap.
            Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, nint, int>)Slot(converter, 7))
                (converter, 0, (uint)pixels.RowBytes, checked((uint)((long)pixels.RowBytes * targetHeight)), pixels.GetPixels()));
            bridge.ThrowIfFailed();
            token.ThrowIfCancellationRequested();
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels.GetPixels(),
                new PixelSize(targetWidth, targetHeight), new Vector(96, 96), pixels.RowBytes);
        }
        catch (COMException error)
        {
            bridge.ThrowIfFailed();
            token.ThrowIfCancellationRequested();
            if (error.HResult is unchecked((int)0x88982f50) or unchecked((int)0x88982f80))
                throw new ImageCodecUnavailableException(error);
            throw new InvalidDataException("图片数据无法解码。", error);
        }
        finally
        {
            Release(converter); Release(scaler); Release(frame); Release(decoder); Release(factory); Release(input);
            GC.KeepAlive(bridge);
            if (initialized >= 0) CoUninitialize();
        }
    }

    private static nint Slot(nint value, int index) => (*(nint**)value)[index];
    private static void Release(nint value) { if (value != 0) Marshal.Release(value); }
    private static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* result);

    // Native pointers avoid the COM marshaler allocating an array as large as a codec's read request.
    [ComVisible(true), Guid("0000000c-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IImageStream
    {
        [PreserveSig] int Read(nint buffer, uint count, nint read);
        [PreserveSig] int Write(nint buffer, uint count, nint written);
        [PreserveSig] int Seek(long offset, uint origin, nint position);
        [PreserveSig] int SetSize(ulong size);
        [PreserveSig] int CopyTo(nint stream, ulong count, nint read, nint written);
        [PreserveSig] int Commit(uint flags);
        [PreserveSig] int Revert();
        [PreserveSig] int LockRegion(ulong offset, ulong count, uint type);
        [PreserveSig] int UnlockRegion(ulong offset, ulong count, uint type);
        [PreserveSig] int Stat(out STATSTG stat, uint flags);
        [PreserveSig] int Clone(out nint stream);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class ImageStream(Stream stream, CancellationToken token) : IImageStream
    {
        private ExceptionDispatchInfo? failure;
        public void ThrowIfFailed() => failure?.Throw();
        private int Guard(Action action)
        {
            if (failure is not null) return unchecked((int)0x8003001e);
            try { token.ThrowIfCancellationRequested(); action(); return 0; }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); return unchecked((int)0x8003001e); }
        }
        public int Read(nint buffer, uint count, nint read)
        {
            uint actual = 0;
            var result = Guard(() =>
            {
                while (actual < count)
                {
                    token.ThrowIfCancellationRequested();
                    var taken = stream.Read(new Span<byte>((void*)(buffer + actual), (int)Math.Min(65536, count - actual)));
                    if (taken == 0) break;
                    actual += (uint)taken;
                }
            });
            if (read != 0) Marshal.WriteInt32(read, unchecked((int)actual));
            return result < 0 ? result : actual == count ? 0 : 1;
        }
        public int Seek(long offset, uint origin, nint position) => Guard(() =>
        {
            var value = stream.Seek(offset, (SeekOrigin)origin);
            if (position != 0) Marshal.WriteInt64(position, value);
        });
        public int Stat(out STATSTG stat, uint flags)
        {
            long length = 0;
            var result = Guard(() => length = stream.Length);
            stat = new STATSTG { type = 2, cbSize = length, grfMode = 0 }; return result;
        }
        public int Write(nint buffer, uint count, nint written) => unchecked((int)0x80030005);
        public int SetSize(ulong size) => unchecked((int)0x80030005);
        public int CopyTo(nint stream, ulong count, nint read, nint written) => unchecked((int)0x80004001);
        public int Commit(uint flags) => unchecked((int)0x80004001);
        public int Revert() => unchecked((int)0x80004001);
        public int LockRegion(ulong offset, ulong count, uint type) => unchecked((int)0x80004001);
        public int UnlockRegion(ulong offset, ulong count, uint type) => unchecked((int)0x80004001);
        public int Clone(out nint stream) { stream = 0; return unchecked((int)0x80004001); }
    }
}

internal sealed class ImageCodecUnavailableException(Exception inner)
    : NotSupportedException("系统缺少此图片所需的解码扩展。", inner);
