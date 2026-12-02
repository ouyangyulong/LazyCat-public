using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;

namespace LazyCat.Services;

// Content thumbnails only. A successful thumbnail does not imply playability.
public sealed class WindowsMediaThumbnailProvider : ISystemThumbnailProvider
{
    public bool Supports(ContentLocation location) => OperatingSystem.IsWindows() && location.IsLocal
        && (FileFormats.IsMedia(location.FilePath) || FileFormats.Classify(location.FilePath) == FileFamily.SystemPreview);
    public async Task<Bitmap?> ReadAsync(ContentLocation location,int width,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!Supports(location)||!WindowsVolumes.CanReadInBackground(location.FilePath)||!FileAvailability.CanPreviewPath(location.FilePath))return null;
        using var admission=await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Thumbnails,token,ContentWorkPriority.Visible).ConfigureAwait(false);
        var stamp=SourceVersion.Capture(location.FilePath);
        return await Task.Run(()=>Read(location.FilePath,Math.Clamp(width,1,1024),stamp,token),token).ConfigureAwait(false);
    }
    private static Bitmap? Read(string path,int side,SourceVersion stamp,CancellationToken token)
    {
        using var policy=BackgroundFileRead.DenyHydration(always:true);
        token.ThrowIfCancellationRequested();
        if(!FileAvailability.CanPreviewPath(path))return null;
        var managed = FileAvailability.Read(path).Managed;
        using var nativeSource = managed ? null : WindowsBackgroundRead.OpenForNativePreview(path);
        // Covers the returned HBITMAP, conversion buffer and Avalonia bitmap.
        // Shell/codec internal allocations are not a hard-bounded resource.
        using var budget=ResourceBudget.Shared.Reserve("windows-media-thumbnail-input",checked(side*side*12L+65536));
        var initialized=CoInitializeEx(IntPtr.Zero,0);Marshal.ThrowExceptionForHR(initialized);
        IImageFactory? factory=null;IntPtr handle=IntPtr.Zero,dc=IntPtr.Zero;
        WriteableBitmap? result=null;
        try
        {
            var iid=typeof(IImageFactory).GUID;
            if(SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out factory)<0||factory is null)return null;
            token.ThrowIfCancellationRequested();
            // SIIGBF_THUMBNAILONLY: do not mistake a file icon for a cover.
            // A cloud Shell extension cannot receive our protected data handle;
            // use its existing cached thumbnail only, never ask it to extract one.
            var flags = 8u | (managed ? 16u : 0u);
            if(factory.GetImage(new(){Width=side,Height=side},flags,out handle)<0||handle==IntPtr.Zero)return null;
            token.ThrowIfCancellationRequested();
            if(SourceVersion.Capture(path)!=stamp)return null;
            if(GetObjectW(handle,Marshal.SizeOf<NativeBitmap>(),out var native)==0||native.Width<=0||native.Height<=0||native.Width>side||native.Height>side)return null;
            var bytes=new byte[checked(native.Width*native.Height*4)];
            var info=new BitmapInfo{Size=40,Width=native.Width,Height=-native.Height,Planes=1,Bits=32};
            dc=CreateCompatibleDC(IntPtr.Zero);
            if(dc==IntPtr.Zero||GetDIBits(dc,handle,0,(uint)native.Height,bytes,ref info,0)!=native.Height)return null;
            // Legacy thumbnail providers may supply an opaque DIB with zero alpha.
            if(!Enumerable.Range(0,bytes.Length/4).Any(i=>bytes[i*4+3]!=0))
                for(var i=3;i<bytes.Length;i+=4)bytes[i]=255;
            result=new(new PixelSize(native.Width,native.Height),new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Premul);
            using(var target=result.Lock())
                for(var y=0;y<native.Height;y++)Marshal.Copy(bytes,y*native.Width*4,target.Address+y*target.RowBytes,native.Width*4);
            token.ThrowIfCancellationRequested();
            if(SourceVersion.Capture(path)!=stamp){result.Dispose();return null;}
            var committed=result;result=null;return committed;
        }
        finally
        {
            result?.Dispose();
            if(dc!=IntPtr.Zero)DeleteDC(dc);
            if(handle!=IntPtr.Zero)DeleteObject(handle);
            if(factory is not null&&OperatingSystem.IsWindows())Marshal.ReleaseComObject(factory);
            CoUninitialize();
        }
    }
    [ComImport,Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageFactory{[PreserveSig]int GetImage(Size size,uint flags,out IntPtr bitmap);}
    [StructLayout(LayoutKind.Sequential)]private struct Size{public int Width,Height;}
    [StructLayout(LayoutKind.Sequential)]private struct NativeBitmap{public int Type,Width,Height,WidthBytes;public ushort Planes,BitsPixel;public IntPtr Bits;}
    [StructLayout(LayoutKind.Sequential)]private struct BitmapInfo{public uint Size;public int Width,Height;public ushort Planes,Bits;public uint Compression,ImageSize;public int XPixels,YPixels;public uint Used,Important;}
    [DllImport("ole32.dll")]private static extern int CoInitializeEx(IntPtr reserved,uint flags);
    [DllImport("ole32.dll")]private static extern void CoUninitialize();
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IImageFactory? factory);
    [DllImport("gdi32.dll",ExactSpelling=true)]private static extern int GetObjectW(IntPtr bitmap,int size,out NativeBitmap value);
    [DllImport("gdi32.dll")]private static extern int GetDIBits(IntPtr dc,IntPtr bitmap,uint start,uint rows,[Out]byte[] bytes,ref BitmapInfo info,uint usage);
    [DllImport("gdi32.dll")]private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool DeleteObject(IntPtr bitmap);
}
