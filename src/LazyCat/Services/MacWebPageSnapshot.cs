using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;
namespace LazyCat.Services;

public sealed class WebPageSnapshot : IDisposable
{
    internal readonly TaskCompletionSource<bool> Completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal CancellationToken Token;
    internal Avalonia.Media.Color Background;
    public Bitmap Image{get;internal set;}=null!;
    public void Dispose()=>Image?.Dispose();
}
public static class MacWebPageSnapshot
{
    public static void SetPageBackground(NativeWebView view,Avalonia.Media.Color color)
    {
        if(OperatingSystem.IsMacOS()&&view.TryGetPlatformHandle() is IAppleWKWebViewPlatformHandle handle
            &&Native.Arg(handle.WKWebView,Native.Sel("respondsToSelector:"),Native.Sel("setUnderPageBackgroundColor:"))!=IntPtr.Zero)
        {
            var native=Native.MakeColor(Native.Class("NSColor"),Native.Sel("colorWithSRGBRed:green:blue:alpha:"),color.R/255d,color.G/255d,color.B/255d,1);
            Native.Arg(handle.WKWebView,Native.Sel("setUnderPageBackgroundColor:"),native);
        }
    }
    public static void SetContentHidden(NativeWebView view,bool hidden)
    {
        if(OperatingSystem.IsMacOS()&&view.TryGetPlatformHandle() is IAppleWKWebViewPlatformHandle handle)
        {
            Native.Scalar(handle.WKWebView,Native.Sel("setAlphaValue:"),1);
            Native.Integer(handle.WKWebView,Native.Sel("setHidden:"),hidden?1:0);
        }
        else if(OperatingSystem.IsWindows())WindowsWebPageSnapshot.SetContentHidden(view,hidden);
        else view.IsVisible=!hidden;
    }
    public static void PrepareContentReveal(NativeWebView view)
    {
        if(OperatingSystem.IsMacOS()&&view.TryGetPlatformHandle() is IAppleWKWebViewPlatformHandle handle)
        {
            Native.Scalar(handle.WKWebView,Native.Sel("setAlphaValue:"),0);
            Native.Integer(handle.WKWebView,Native.Sel("setHidden:"),0);
        }
    }
    public static bool IsContentHidden(NativeWebView view)=>OperatingSystem.IsMacOS()&&view.TryGetPlatformHandle() is IAppleWKWebViewPlatformHandle handle
        ?Native.Flag(handle.WKWebView,Native.Sel("isHidden"))!=0:OperatingSystem.IsWindows()?WindowsWebPageSnapshot.IsContentHidden(view):!view.IsVisible;
    public static async Task<ResourceLease<WebPageSnapshot>> CaptureAsync(NativeWebView view,CancellationToken token,Avalonia.Media.Color? background=null,double maximumScale=2)
    {
        if(OperatingSystem.IsWindows())return await WindowsWebPageSnapshot.CaptureAsync(view,token,maximumScale);
        if(!OperatingSystem.IsMacOS()||view.TryGetPlatformHandle() is not IAppleWKWebViewPlatformHandle handle)throw new PlatformNotSupportedException("当前平台尚未接入网页翻页快照。");
        // WK rounds each output dimension independently; leave room below the hard 2048 limit.
        var size=view.Bounds.Size;var scale=Math.Min(Math.Min(2,maximumScale),2040/Math.Max(1,Math.Max(size.Width,size.Height)));
        var pixels=PixelSize.FromSize(size,scale);
        var lease=ResourceLease<WebPageSnapshot>.Create(()=>new(){Token=token,Background=background??Avalonia.Media.Colors.White},frame=>frame.Dispose(),"turn-snapshot",checked((long)pixels.Width*pixels.Height*12+65536));
        IntPtr block=IntPtr.Zero;var pool=Native.Pool();
        try
        {
            token.ThrowIfCancellationRequested();
            var config=Native.Send(Native.Send(Native.Class("WKSnapshotConfiguration"),Native.Sel("alloc")),Native.Sel("init"));
            try
            {
                Native.SetRect(config,Native.Sel("setRect:"),new(){Width=size.Width,Height=size.Height});
                var displayScale=TopLevel.GetTopLevel(view)?.RenderScaling??1;
                Native.Arg(config,Native.Sel("setSnapshotWidth:"),Native.Number(Native.Class("NSNumber"),Native.Sel("numberWithDouble:"),pixels.Width/displayScale));
                Native.Integer(config,Native.Sel("setAfterScreenUpdates:"),0);
                block=Native.Block(lease.Value);
                Native.Snapshot(handle.WKWebView,Native.Sel("takeSnapshotWithConfiguration:completionHandler:"),config,block);
            }
            finally{Native.Send(config,Native.Sel("release"));}
        }
        catch{lease.Dispose();if(block!=IntPtr.Zero)Native.ReleaseBlock(block);throw;}
        finally{Native.Pop(pool);}
        try
        {
            // Cancellation stops publication, but native ownership survives until callback.
            await lease.Value.Completion.Task;
            token.ThrowIfCancellationRequested();
            return lease;
        }
        catch{lease.Dispose();throw;}
        finally{Native.ReleaseBlock(block);}
    }
    private static class Native
    {
        private const string ObjC="/usr/lib/libobjc.A.dylib",Blocks="/usr/lib/system/libsystem_blocks.dylib";
        private static readonly IntPtr Stack=NativeLibrary.GetExport(NativeLibrary.Load(Blocks),"_NSConcreteStackBlock");
        private static readonly Invoke Call=Complete;
        private static readonly Copy Copied=(_,_)=>{};
        private static readonly Free Freed=p=>GCHandle.FromIntPtr(Marshal.PtrToStructure<Literal>(p).Context).Free();
        private static readonly IntPtr Descriptor=MakeDescriptor();
        private static IntPtr MakeDescriptor(){var p=Marshal.AllocHGlobal(Marshal.SizeOf<Description>());Marshal.StructureToPtr(new Description{Size=(nuint)Marshal.SizeOf<Literal>(),Copy=Marshal.GetFunctionPointerForDelegate(Copied),Free=Marshal.GetFunctionPointerForDelegate(Freed)},p,false);return p;}
        public static IntPtr Block(WebPageSnapshot state)
        {
            var handle=GCHandle.Alloc(state);var p=Marshal.AllocHGlobal(Marshal.SizeOf<Literal>());
            try{Marshal.StructureToPtr(new Literal{Isa=Stack,Flags=1<<25,Invoke=Marshal.GetFunctionPointerForDelegate(Call),Descriptor=Descriptor,Context=GCHandle.ToIntPtr(handle)},p,false);var heap=CopyBlock(p);if(heap==IntPtr.Zero)throw new IOException("无法创建网页快照回调。");return heap;}
            catch{handle.Free();throw;}finally{Marshal.FreeHGlobal(p);}
        }
        private static void Complete(IntPtr block,IntPtr image,IntPtr error)
        {
            var state=(WebPageSnapshot)GCHandle.FromIntPtr(Marshal.PtrToStructure<Literal>(block).Context).Target!;
            var pool=Pool();
            try
            {
                if(state.Token.IsCancellationRequested){state.Completion.TrySetCanceled(state.Token);return;}
                if(image==IntPtr.Zero||error!=IntPtr.Zero)throw new IOException("原生网页快照生成失败。");
                var rect=new MacImagePixels.NativeRect();
                var cg=CGImage(image,Sel("CGImageForProposedRect:context:hints:"),ref rect,IntPtr.Zero,IntPtr.Zero);
                state.Image=MacImagePixels.Copy(cg,background:state.Background)??throw new IOException("网页快照尺寸超过限制或没有像素。");
                state.Completion.TrySetResult(true);
            }
            catch(Exception e){state.Completion.TrySetException(e);}
            finally{Pop(pool);}
        }
        [StructLayout(LayoutKind.Sequential)]private struct Literal{public IntPtr Isa;public int Flags,Reserved;public IntPtr Invoke,Descriptor,Context;}
        [StructLayout(LayoutKind.Sequential)]private struct Description{public nuint Reserved,Size;public IntPtr Copy,Free;}
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void Invoke(IntPtr block,IntPtr image,IntPtr error);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void Copy(IntPtr target,IntPtr source);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void Free(IntPtr block);
        [DllImport(Blocks,EntryPoint="_Block_copy")]private static extern IntPtr CopyBlock(IntPtr p);
        [DllImport(Blocks,EntryPoint="_Block_release")]public static extern void ReleaseBlock(IntPtr p);
        [DllImport(ObjC)]public static extern IntPtr objc_getClass(string name);
        public static IntPtr Class(string name)=>objc_getClass(name);
        [DllImport(ObjC,EntryPoint="sel_registerName")]public static extern IntPtr Sel(string name);
        [DllImport(ObjC,EntryPoint="objc_autoreleasePoolPush")]public static extern IntPtr Pool();
        [DllImport(ObjC,EntryPoint="objc_autoreleasePoolPop")]public static extern void Pop(IntPtr pool);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern IntPtr Send(IntPtr target,IntPtr sel);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern IntPtr Arg(IntPtr target,IntPtr sel,IntPtr arg);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern void Integer(IntPtr target,IntPtr sel,nint value);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern nint Flag(IntPtr target,IntPtr sel);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern void Scalar(IntPtr target,IntPtr sel,double value);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern IntPtr MakeColor(IntPtr target,IntPtr sel,double red,double green,double blue,double alpha);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern IntPtr Number(IntPtr target,IntPtr sel,double value);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern void SetRect(IntPtr target,IntPtr sel,MacImagePixels.NativeRect rect);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern void Snapshot(IntPtr target,IntPtr sel,IntPtr config,IntPtr block);
        [DllImport(ObjC,EntryPoint="objc_msgSend")]public static extern IntPtr CGImage(IntPtr target,IntPtr sel,ref MacImagePixels.NativeRect rect,IntPtr context,IntPtr hints);
    }
}
