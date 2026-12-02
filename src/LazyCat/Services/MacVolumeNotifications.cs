using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace LazyCat.Services;

internal sealed class MacVolumeNotifications : IDisposable
{
    private readonly IntPtr observer, center;
    private static readonly Dictionary<IntPtr, Action> actions = new();
    private static readonly Callback callback = Received;
    private static readonly Lazy<IntPtr> observerClass = new(CreateClass);
    private bool disposed;
    private MacVolumeNotifications(Action changed)
    {
        Dispatcher.UIThread.VerifyAccess();
        var pool = Pool();
        try
        {
            var workspace = Send(Class("NSWorkspace"), Sel("sharedWorkspace"));
            center = Send(workspace, Sel("notificationCenter"));
            observer = Send(Send(observerClass.Value, Sel("alloc")), Sel("init"));
            actions.Add(observer, changed);
            foreach (var name in new[] { "NSWorkspaceDidMountNotification", "NSWorkspaceDidUnmountNotification",
                         "NSWorkspaceDidRenameVolumeNotification", "NSWorkspaceDidWakeNotification" })
                Add(center, Sel("addObserver:selector:name:object:"), observer, Sel("lazycatVolumeChanged:"),
                    String(Class("NSString"), Sel("stringWithUTF8String:"), name), IntPtr.Zero);
        }
        finally { Pop(pool); }
    }
    public static IDisposable? TrySubscribe(Action changed)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try { return new MacVolumeNotifications(changed); }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); return null; }
    }
    private static void Received(IntPtr self, IntPtr selector, IntPtr notification)
    {
        // NSWorkspace notifications belong to the main thread; never run I/O here.
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => Received(self, selector, notification)); return; }
        if (actions.TryGetValue(self, out var action)) action();
    }
    private static IntPtr CreateClass()
    {
        NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        var type = Allocate(Class("NSObject"), "LazyCatVolumeObserver", 0);
        if (type == IntPtr.Zero) throw new InvalidOperationException("Cannot create volume observer.");
        if (!AddMethod(type, Sel("lazycatVolumeChanged:"), Marshal.GetFunctionPointerForDelegate(callback), "v@:@"))
            throw new InvalidOperationException("Cannot register volume callback.");
        Register(type); return type;
    }
    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (disposed) return; disposed = true;
        SendArg(center, Sel("removeObserver:"), observer);
        actions.Remove(observer); Send(observer, Sel("release"));
    }
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Callback(IntPtr self, IntPtr selector, IntPtr notification);
    [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern IntPtr Class(string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern IntPtr Sel(string name);
    [DllImport(ObjC, EntryPoint = "objc_allocateClassPair")] private static extern IntPtr Allocate(IntPtr superclass, string name, nuint extra);
    [DllImport(ObjC, EntryPoint = "objc_registerClassPair")] private static extern void Register(IntPtr type);
    [DllImport(ObjC, EntryPoint = "class_addMethod")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool AddMethod(IntPtr type, IntPtr selector, IntPtr method, string signature);
    [DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPush")] private static extern IntPtr Pool();
    [DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPop")] private static extern void Pop(IntPtr pool);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr self, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendArg(IntPtr self, IntPtr selector, IntPtr arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr String(IntPtr self, IntPtr selector, string value);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void Add(IntPtr self, IntPtr selector, IntPtr observer, IntPtr callback, IntPtr name, IntPtr filter);
}
