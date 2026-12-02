using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;

namespace LazyCat.Services;

/// <summary>Quick Look content thumbnails, without AppKit icons or temporary image files.</summary>
public sealed class MacSystemThumbnailProvider : ISystemThumbnailProvider
{
    public bool PreferAllFiles => true;
    public async Task<Bitmap?> ReadAsync(ContentLocation location, int width, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsMacOSVersionAtLeast(10, 15) || !location.IsLocal) return null;
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Thumbnails, token, ContentWorkPriority.Visible).ConfigureAwait(false);
        // Keep native setup and image conversion off the UI thread as well as generation.
        return await Task.Run(() => ReadNativeAsync(location.FilePath, Math.Clamp(width, 1, 1024), token), token)
            .ConfigureAwait(false);
    }

    private static async Task<Bitmap?> ReadNativeAsync(string path, int width, CancellationToken token)
    {
        Native.EnsureLoaded();
        IntPtr request = IntPtr.Zero, block = IntPtr.Zero;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var completion = new Completion(deadline.Token);
        try
        {
            var pool = Native.objc_autoreleasePoolPush();
            IntPtr generator;
            try
            {
                using var policy = BackgroundFileRead.DenyHydration(always: true);
                if (!FileAvailability.CanPreviewPath(path)) return null;
                token.ThrowIfCancellationRequested();
                var name = Native.SendString(Native.Class("NSString"), Native.Selector("stringWithUTF8String:"), path);
                var url = Native.SendArg(Native.Class("NSURL"), Native.Selector("fileURLWithPath:"), name);
                generator = Native.Send(Native.Class("QLThumbnailGenerator"), Native.Selector("sharedGenerator"));
                if (url == IntPtr.Zero || generator == IntPtr.Zero) return null;
                request = Native.CreateRequest(Native.Send(Native.Class("QLThumbnailGenerationRequest"), Native.Selector("alloc")),
                    Native.Selector("initWithFileAtURL:size:scale:representationTypes:"), url, new NativeSize { Width = width, Height = width }, 1, 4);
                if (request == IntPtr.Zero) return null;
                // Request only .thumbnail (4), never .icon. iconMode defaults to NO.
                block = Native.CreateBlock(completion);
                Native.Generate(generator, Native.Selector("generateBestRepresentationForRequest:completionHandler:"), request, block);
            }
            finally { Native.objc_autoreleasePoolPop(pool); }

            using var cancellation = deadline.Token.Register(() =>
            {
                var cancelPool = Native.objc_autoreleasePoolPush();
                try { Native.SendVoidArg(generator, Native.Selector("cancelRequest:"), request); }
                finally { Native.objc_autoreleasePoolPop(cancelPool); }
            });
            // Apple's API guarantees completion even on failure/cancellation. Keep the
            // native request/block alive until then; do not leave detached generation jobs.
            var bitmap = await completion.Result.Task.ConfigureAwait(false);
            if (deadline.IsCancellationRequested)
            {
                bitmap?.Dispose();
                token.ThrowIfCancellationRequested();
                return null; // Internal deadline permits Avalonia/icon fallback.
            }
            return bitmap;
        }
        finally
        {
            if (block != IntPtr.Zero) Native.BlockRelease(block);
            if (request != IntPtr.Zero) Native.Send(request, Native.Selector("release"));
        }
    }

    private sealed class Completion(CancellationToken token)
    {
        public CancellationToken Token { get; } = token;
        public TaskCompletionSource<Bitmap?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public double Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public double X, Y, Width, Height; }

    private static class Native
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private const string Blocks = "/usr/lib/system/libsystem_blocks.dylib";
        private const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        private static readonly IntPtr Framework = NativeLibrary.Load("/System/Library/Frameworks/QuickLookThumbnailing.framework/QuickLookThumbnailing");
        private static readonly IntPtr StackBlock = NativeLibrary.GetExport(NativeLibrary.Load(Blocks), "_NSConcreteStackBlock");
        private static readonly BlockInvoke InvokeCallback = Invoke;
        private static readonly BlockCopy CopyCallback = (_, _) => { }; // The runtime already copied the context pointer.
        private static readonly BlockDispose DisposeCallback = block => GCHandle.FromIntPtr(Marshal.PtrToStructure<BlockLiteral>(block).Context).Free();
        private static readonly IntPtr Descriptor = CreateDescriptor();

        public static void EnsureLoaded() => _ = Framework;
        public static IntPtr Class(string name) => objc_getClass(name);
        public static IntPtr Selector(string name) => sel_registerName(name);

        // Only the initial stack -> heap copy is made here. All subsequent native
        // copies retain the same heap block. Its final dispose releases the GCHandle,
        // so even cancellation cannot leave a callback pointing to collected state.
        public static IntPtr CreateBlock(Completion completion)
        {
            var handle = GCHandle.Alloc(completion);
            var literal = Marshal.AllocHGlobal(Marshal.SizeOf<BlockLiteral>());
            try
            {
                Marshal.StructureToPtr(new BlockLiteral
                {
                    Isa = StackBlock, Flags = 1 << 25, Invoke = Marshal.GetFunctionPointerForDelegate(InvokeCallback),
                    Descriptor = Descriptor, Context = GCHandle.ToIntPtr(handle)
                }, literal, false);
                var heap = BlockCopyNative(literal);
                if (heap == IntPtr.Zero) throw new InvalidOperationException("Cannot allocate Quick Look completion block.");
                return heap;
            }
            catch { handle.Free(); throw; }
            finally { Marshal.FreeHGlobal(literal); }
        }

        private static IntPtr CreateDescriptor()
        {
            var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<BlockDescriptor>());
            Marshal.StructureToPtr(new BlockDescriptor
            {
                Size = (nuint)Marshal.SizeOf<BlockLiteral>(), Copy = Marshal.GetFunctionPointerForDelegate(CopyCallback),
                Dispose = Marshal.GetFunctionPointerForDelegate(DisposeCallback)
            }, pointer, false);
            return pointer; // Process-lifetime ABI descriptor and rooted delegates.
        }

        private static void Invoke(IntPtr block, IntPtr representation, IntPtr error)
        {
            var completion = (Completion)GCHandle.FromIntPtr(Marshal.PtrToStructure<BlockLiteral>(block).Context).Target!;
            Bitmap? bitmap = null;
            var pool = objc_autoreleasePoolPush();
            try
            {
                if (!completion.Token.IsCancellationRequested && representation != IntPtr.Zero
                    && SendInteger(representation, Selector("type")) == 2)
                    bitmap = CopyImage(Send(representation, Selector("CGImage")));
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"Quick Look thumbnail unavailable: {ex.Message}"); }
            finally
            {
                objc_autoreleasePoolPop(pool);
                if (!completion.Result.TrySetResult(bitmap)) bitmap?.Dispose();
            }
        }

        private static Bitmap? CopyImage(IntPtr image) => MacImagePixels.Copy(image,1024);

        [StructLayout(LayoutKind.Sequential)] private struct BlockLiteral
        { public IntPtr Isa; public int Flags, Reserved; public IntPtr Invoke, Descriptor, Context; }
        [StructLayout(LayoutKind.Sequential)] private struct BlockDescriptor
        { public nuint Reserved, Size; public IntPtr Copy, Dispose; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void BlockInvoke(IntPtr block, IntPtr representation, IntPtr error);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void BlockCopy(IntPtr destination, IntPtr source);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void BlockDispose(IntPtr block);
        [DllImport(Blocks, EntryPoint = "_Block_copy")] private static extern IntPtr BlockCopyNative(IntPtr block);
        [DllImport(Blocks, EntryPoint = "_Block_release")] public static extern void BlockRelease(IntPtr block);
        [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC)] public static extern IntPtr objc_autoreleasePoolPush();
        [DllImport(ObjC)] public static extern void objc_autoreleasePoolPop(IntPtr pool);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern nint SendInteger(IntPtr receiver, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendArg(IntPtr receiver, IntPtr selector, IntPtr argument);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern void SendVoidArg(IntPtr receiver, IntPtr selector, IntPtr argument);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr SendString(IntPtr receiver, IntPtr selector, string value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr CreateRequest(IntPtr receiver, IntPtr selector, IntPtr url, NativeSize size, double scale, nuint types);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern void Generate(IntPtr receiver, IntPtr selector, IntPtr request, IntPtr block);
        [DllImport(Graphics)] private static extern nuint CGImageGetWidth(IntPtr image);
        [DllImport(Graphics)] private static extern nuint CGImageGetHeight(IntPtr image);
        [DllImport(Graphics)] private static extern IntPtr CGColorSpaceCreateDeviceRGB();
        [DllImport(Graphics)] private static extern void CGColorSpaceRelease(IntPtr color);
        [DllImport(Graphics)] private static extern IntPtr CGBitmapContextCreate(IntPtr data, nuint width, nuint height, nuint bits, nuint rowBytes, IntPtr color, uint info);
        [DllImport(Graphics)] private static extern void CGContextClearRect(IntPtr context, NativeRect rect);
        [DllImport(Graphics)] private static extern void CGContextDrawImage(IntPtr context, NativeRect rect, IntPtr image);
        [DllImport(Graphics)] private static extern void CGContextRelease(IntPtr context);
    }
}
