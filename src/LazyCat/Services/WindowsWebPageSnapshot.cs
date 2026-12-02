using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;

namespace LazyCat.Services;

public static class WindowsWebPageSnapshot
{
    private enum CaptureFormat { Png, Jpeg }

    internal static async Task WaitForDesktopPresentationAsync(TimeSpan wait, CancellationToken token)
    {
        // The Avalonia render batch completes before DWM necessarily presents it.
        // The desktop wait belongs off the UI thread so input/close can cancel it.
        var result = await Task.Run(DwmFlush, token).WaitAsync(wait, token);
        if (result < 0) System.Diagnostics.Trace.WriteLine($"EPUB DwmFlush returned {result:X8}.");
    }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    // Hide only the HWND. Keep Avalonia geometry and the live browser controller
    // intact so preparation and CapturePreview can run behind the paper overlay.
    public static void SetContentHidden(NativeWebView view,bool hidden)
    {
        if(!OperatingSystem.IsWindows())return;
        if(view.TryGetPlatformHandle() is { } handle)ShowWindow(handle.Handle,hidden?0:4);
    }
    public static bool IsContentHidden(NativeWebView view)=>OperatingSystem.IsWindows()
        &&view.TryGetPlatformHandle() is { } handle&&!IsWindowVisible(handle.Handle);

    internal static IDisposable? MaskContentForReveal(NativeWebView view)
    {
        if (view.TryGetPlatformHandle() is not IWindowsWebView2PlatformHandle handle || handle.Handle == IntPtr.Zero)
            return null;
        var window = handle.Handle;
        var original = CreateRectRgn(0, 0, 0, 0);
        if (original == IntPtr.Zero) return null;
        if (GetWindowRgn(window, original) == 0)
        {
            DeleteObject(original);
            original = IntPtr.Zero;
        }

        var mask = CreateRectRgn(0, 0, 0, 0);
        if (mask == IntPtr.Zero || SetWindowRgn(window, mask, true) == 0)
        {
            if (mask != IntPtr.Zero) DeleteObject(mask);
            if (original != IntPtr.Zero) DeleteObject(original);
            return null;
        }

        // Keep the HWND visible to WebView2 while Windows clips its pixels.
        // This lets it start painting while the Avalonia snapshot is still on screen.
        ShowWindow(window, 4);
        return new RevealMask(view, window, original);
    }

    private sealed class RevealMask(NativeWebView view, IntPtr window, IntPtr original) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // Preserve a newer region if the host changed it during a layout or detach.
            if (view.TryGetPlatformHandle()?.Handle == window && GetWindowRgnBox(window, out _) == 1
                && SetWindowRgn(window, original, true) != 0)
                return; // Windows now owns the restored region.
            if (original != IntPtr.Zero) DeleteObject(original);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect { public int Left, Top, Right, Bottom; }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr window, IntPtr region);
    [DllImport("user32.dll")] private static extern int GetWindowRgnBox(IntPtr window, out WindowRect bounds);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr window, IntPtr region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    public static Task<ResourceLease<WebPageSnapshot>> CaptureAsync(NativeWebView view,CancellationToken token,double maximumScale=2)=>
        CaptureCoreAsync(view,token,maximumScale,CaptureFormat.Png,null);
    internal static Task<ResourceLease<WebPageSnapshot>> CaptureTurnLeafAsync(NativeWebView view, CancellationToken token,
        double maximumScale, bool fixedArtwork, ResourceBudget.Reservation? input = null)
    {
        // CapturePreview encodes the native surface before the animation bitmap is
        // resized. Large temporary frames use the faster encoder for text too.
        var largeSurface = InputBytes(view) >= 1_500_000 * 12 + 65536;
        return CaptureCoreAsync(view, token, maximumScale,
            fixedArtwork || largeSurface ? CaptureFormat.Jpeg : CaptureFormat.Png, input);
    }
    internal static long InputBytes(NativeWebView view)
    {
        var size=view.Bounds.Size;var displayScale=TopLevel.GetTopLevel(view)?.RenderScaling??1;
        var pixels=checked((long)Math.Ceiling(size.Width*displayScale)*(long)Math.Ceiling(size.Height*displayScale));
        if(pixels<=0||pixels>16L*1024*1024)throw new ResourceLimitException("当前网页视口超出动画快照尺寸预算。");
        return checked(pixels*12+65536);
    }
    private static async Task<ResourceLease<WebPageSnapshot>> CaptureCoreAsync(NativeWebView view,CancellationToken token,double maximumScale,
        CaptureFormat format, ResourceBudget.Reservation? reservedInput)
    {
        if(!OperatingSystem.IsWindows()||view.TryGetPlatformHandle() is not IWindowsWebView2PlatformHandle handle)
            throw new PlatformNotSupportedException("Windows EPUB 快照需要 WebView2。");
        var priority=ContentWorkScheduler.CurrentUrgency?.Priority==ContentWorkPriority.Prefetch
            ? ContentWorkPriority.Prefetch : ContentWorkPriority.Animation;
        using var admission=await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.NativePreview,token,priority);
        var size=view.Bounds.Size;var displayScale=TopLevel.GetTopLevel(view)?.RenderScaling??1;
        using var nativeBudget=reservedInput??ResourceBudget.Shared.Reserve("webview2-capture-input",InputBytes(view));
        var scale=Math.Min(Math.Min(displayScale,maximumScale),2040/Math.Max(1,Math.Max(size.Width,size.Height)));
        var pixels=PixelSize.FromSize(size,scale);
        IntPtr stream=IntPtr.Zero,callback=IntPtr.Zero;
        var completed=new Completion();
        try
        {
            token.ThrowIfCancellationRequested();
            Marshal.ThrowExceptionForHR(CreateStreamOnHGlobal(IntPtr.Zero,true,out stream));
            callback=Marshal.GetComInterfaceForObject(completed,typeof(ICaptureCompleted));
            BeginCapture(handle.CoreWebView2,format,stream,callback);
            var watch=System.Diagnostics.Stopwatch.StartNew();
            // Cancellation rejects publication; the stream and budget stay owned
            // until the real native callback has finished writing.
            Marshal.ThrowExceptionForHR(await completed.Task);
            token.ThrowIfCancellationRequested();
            var captured=watch.ElapsedMilliseconds;
            // COM stream access remains on the owning thread. The locked buffer
            // and its reservation survive until the real pixel worker finishes.
            var buffer=ReadBuffer(stream);
            ResourceLease<WebPageSnapshot> frame;
            try
            {
                frame=await Task.Run(async()=>
                {
                    using var pixelsPermit=await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Pixels,token,priority);
                    return Decode(buffer.Data,buffer.Length,pixels,token);
                });
            }
            finally{GlobalUnlock(buffer.Memory);}
            if(token.IsCancellationRequested){frame.Dispose();token.ThrowIfCancellationRequested();}
            System.Diagnostics.Trace.WriteLine($"EPUB Windows snapshot format={format} capture={captured} decode={watch.ElapsedMilliseconds-captured}ms pixels={pixels.Width}x{pixels.Height}");
            return frame;
        }
        finally
        {
            if(callback!=IntPtr.Zero)Marshal.Release(callback);
            if(stream!=IntPtr.Zero)Marshal.Release(stream);
            GC.KeepAlive(completed);
        }
    }
    private static unsafe void BeginCapture(IntPtr core,CaptureFormat format,IntPtr stream,IntPtr callback)
    {
        var methods=*(IntPtr**)core;
        // ICoreWebView2::CapturePreview.
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr,CaptureFormat,IntPtr,IntPtr,int>)methods[30])(core,format,stream,callback));
    }
    private static unsafe (IntPtr Memory,IntPtr Data,long Length) ReadBuffer(IntPtr stream)
    {
        ulong length=0;var methods=*(IntPtr**)stream;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr,long,int,ulong*,int>)methods[5])(stream,0,1,&length));
        if(length==0||length>256L*1024*1024)throw new IOException("网页快照输出无效或超出限制。");
        Marshal.ThrowExceptionForHR(GetHGlobalFromStream(stream,out var memory));
        var data=GlobalLock(memory);if(data==IntPtr.Zero)throw new IOException("无法读取网页快照。");
        return(memory,data,(long)length);
    }
    private static unsafe ResourceLease<WebPageSnapshot> Decode(IntPtr data,long length,PixelSize pixels,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var input=new UnmanagedMemoryStream((byte*)data,length);
        var frame=ResourceLease<WebPageSnapshot>.Create(()=>new(){Image=Bitmap.DecodeToWidth(input,Math.Max(1,pixels.Width))},
            value=>value.Dispose(),"turn-snapshot",checked((long)pixels.Width*pixels.Height*4+65536));
        if(token.IsCancellationRequested){frame.Dispose();token.ThrowIfCancellationRequested();}
        return frame;
    }
    [ComVisible(true),Guid("697E05E9-3D8F-45FA-96F4-8FFE1EDEDAF5"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ICaptureCompleted { [PreserveSig] int Invoke(int errorCode); }
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    public sealed class Completion : ICaptureCompleted
    {
        private readonly TaskCompletionSource<int> completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<int> Task=>completion.Task;
        public int Invoke(int errorCode){completion.TrySetResult(errorCode);return 0;}
    }
    [DllImport("ole32.dll")] private static extern int CreateStreamOnHGlobal(IntPtr memory,[MarshalAs(UnmanagedType.Bool)]bool deleteOnRelease,out IntPtr stream);
    [DllImport("ole32.dll")] private static extern int GetHGlobalFromStream(IntPtr stream,out IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] [return:MarshalAs(UnmanagedType.Bool)]private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]private static extern bool ShowWindow(IntPtr window,int command);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]private static extern bool IsWindowVisible(IntPtr window);
}
