using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;
namespace LazyCat.Services;

internal static class MacImagePixels
{
    // AudioArtwork supplies a bounded premultiplied BGRA bitmap. Give Core
    // Graphics its own pixels so the display outlives the managed lock.
    internal sealed record NativeImage(IntPtr Handle);

    internal static unsafe ResourceLease<NativeImage> MakeImage(WriteableBitmap bitmap)
    {
        var size = bitmap.PixelSize;
        return ResourceLease<NativeImage>.Create(() =>
        {
            var color = CGColorSpaceCreateDeviceRGB();
            if (color == IntPtr.Zero) throw new IOException("无法创建封面色彩空间。");
            try
            {
                var stride = checked(size.Width * 4);
                var context = CGBitmapContextCreate(IntPtr.Zero, (nuint)size.Width, (nuint)size.Height, 8, (nuint)stride, color, 0x2002);
                if (context == IntPtr.Zero) throw new IOException("无法创建封面绘图上下文。");
                try
                {
                    using var pixels = bitmap.Lock();
                    var destination = (byte*)CGBitmapContextGetData(context);
                    if (destination is null) throw new IOException("无法访问封面像素。");
                    for (var y = 0; y < size.Height; y++)
                        new ReadOnlySpan<byte>((byte*)pixels.Address + y * pixels.RowBytes, stride)
                            .CopyTo(new Span<byte>(destination + y * stride, stride));
                    var image = CGBitmapContextCreateImage(context);
                    return image != IntPtr.Zero ? new NativeImage(image) : throw new IOException("无法创建音乐封面。");
                }
                finally { CGContextRelease(context); }
            }
            finally { CGColorSpaceRelease(color); }
        }, image => CGImageRelease(image.Handle), "mac-audio-artwork-display", checked((long)size.Width * size.Height * 4));
    }

    public static Bitmap? Copy(IntPtr image,int limit=2048,Avalonia.Media.Color? background=null)
    {
        if(image==IntPtr.Zero)return null;
        var width=checked((int)CGImageGetWidth(image));var height=checked((int)CGImageGetHeight(image));
        if(width<=0||height<=0||width>limit||height>limit)return null;
        var bitmap=new WriteableBitmap(new PixelSize(width,height),new Vector(96,96),PixelFormat.Rgba8888,AlphaFormat.Premul);
        var color=IntPtr.Zero;
        try
        {
            color=CGColorSpaceCreateDeviceRGB();using var pixels=bitmap.Lock();
            var context=CGBitmapContextCreate(pixels.Address,(nuint)width,(nuint)height,8,(nuint)pixels.RowBytes,color,0x4001);
            if(context==IntPtr.Zero)throw new IOException("无法创建原生页面像素上下文。");
            try
            {
                var rect=new NativeRect{Width=width,Height=height};CGContextClearRect(context,rect);
                if(background is { } fill){CGContextSetRGBFillColor(context,fill.R/255d,fill.G/255d,fill.B/255d,1);CGContextFillRect(context,rect);}
                CGContextDrawImage(context,rect,image);
            }
            finally{CGContextRelease(context);}
            return bitmap;
        }
        catch{bitmap.Dispose();throw;}
        finally{if(color!=IntPtr.Zero)CGColorSpaceRelease(color);}
    }
    [StructLayout(LayoutKind.Sequential)]internal struct NativeRect{public double X,Y,Width,Height;}
    private const string Graphics="/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    [DllImport(Graphics)]private static extern nuint CGImageGetWidth(IntPtr image);
    [DllImport(Graphics)]private static extern nuint CGImageGetHeight(IntPtr image);
    [DllImport(Graphics)]private static extern IntPtr CGColorSpaceCreateDeviceRGB();
    [DllImport(Graphics)]private static extern void CGColorSpaceRelease(IntPtr color);
    [DllImport(Graphics)]private static extern IntPtr CGBitmapContextCreate(IntPtr data,nuint width,nuint height,nuint bits,nuint rowBytes,IntPtr color,uint info);
    [DllImport(Graphics)]private static extern IntPtr CGBitmapContextGetData(IntPtr context);
    [DllImport(Graphics)]private static extern IntPtr CGBitmapContextCreateImage(IntPtr context);
    [DllImport(Graphics)]private static extern void CGImageRelease(IntPtr image);
    [DllImport(Graphics)]private static extern void CGContextClearRect(IntPtr context,NativeRect rect);
    [DllImport(Graphics)]private static extern void CGContextDrawImage(IntPtr context,NativeRect rect,IntPtr image);
    [DllImport(Graphics)]private static extern void CGContextSetRGBFillColor(IntPtr context,double red,double green,double blue,double alpha);
    [DllImport(Graphics)]private static extern void CGContextFillRect(IntPtr context,NativeRect rect);
    [DllImport(Graphics)]private static extern void CGContextRelease(IntPtr context);
}
