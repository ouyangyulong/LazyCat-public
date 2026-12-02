using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;
using LazyCat.Core;

namespace LazyCat.Services;

// One controller in the actual AppKit responder chain. Quick Look owns its panel.
public sealed class MacQuickLookPreview : IDisposable
{
    private readonly IntPtr controller, view;
    private IntPtr[] urls = [];
    private bool disposed;
    private bool ownsPanel;
    private readonly LatestOperationScope opening = new();
    private ResourceBudget.Reservation? nativeEstimate;
    private static readonly Dictionary<IntPtr, MacQuickLookPreview> owners = new();
    private static readonly Dictionary<IntPtr, MacQuickLookPreview> windows = new();
    public MacQuickLookPreview(Window owner)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var window = owner.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (window == IntPtr.Zero) throw new InvalidOperationException("Window is not open.");
        Native.EnsureLoaded();
        view = window;
        if (windows.ContainsKey(window)) throw new InvalidOperationException("This window already has a preview controller.");
        Native.InstallWindowController(window);
        controller = Native.Send(Native.Send(Native.ControllerClass, Native.Sel("alloc")), Native.Sel("init"));
        owners.Add(controller, this);
        windows.Add(window, this);
    }
    public bool IsVisible => !disposed && Native.Exists()
        && ownsPanel
        && Native.Integer(Native.Panel, Native.Sel("isVisible")) != 0;
    public int ItemCount => urls.Length;
    public async Task<bool> ToggleAsync(IReadOnlyList<ContentLocation> locations, CancellationToken token = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (IsVisible) { Close(); return true; }
        var operation = opening.Begin(token);
        try
        {
            using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.NativePreview, operation.Token);
            opening.ThrowIfNotCurrent(operation);
            ObjectDisposedException.ThrowIf(disposed, this);
            return Show(locations);
        }
        catch { if(opening.IsCurrent(operation))Close(); throw; }
        finally { opening.Complete(operation); }
    }
    private bool Show(IReadOnlyList<ContentLocation> locations)
    {
        var paths = locations.Where(item => item.IsLocal && (!Directory.Exists(item.FilePath) || MacFileSystem.IsPackage(item.FilePath))
                && FileAvailability.CanPreviewPath(item.FilePath)).Select(item => item.FilePath).Distinct(FileOrdering.PathComparer).ToArray();
        if (paths.Length == 0) return false;
        // An admission estimate, not a hard bound on Quick Look's process/decoder.
        nativeEstimate ??= ResourceBudget.Shared.Reserve("quicklook-native-estimate", 32L << 20);
        SetPaths(paths);
        Native.SetIndex(Native.Send(Native.Class("NSApplication"), Native.Sel("sharedApplication")),
            Native.Sel("activateIgnoringOtherApps:"), 1);
        Native.Send(view, Native.Sel("makeMainWindow"));
        Native.Arg(view, Native.Sel("makeKeyAndOrderFront:"), IntPtr.Zero);
        var panel = Native.Panel;
        // Presenting the shared panel makes Quick Look ask the active responder
        // for control. A hidden panel need not have a current controller yet.
        Native.Arg(panel, Native.Sel("makeKeyAndOrderFront:"), IntPtr.Zero);
        Native.Send(panel, Native.Sel("updateController"));
        // The shared panel may retain the same window controller while hidden;
        // in that case reopening does not necessarily send begin again.
        if (Native.Send(panel, Native.Sel("currentController")) == view)
        {
            ownsPanel = true;
            Native.Arg(panel, Native.Sel("setDataSource:"), controller);
            Native.Arg(panel, Native.Sel("setDelegate:"), controller);
        }
        if (ownsPanel)
        {
            Native.Send(panel, Native.Sel("reloadData"));
            Native.SetIndex(panel, Native.Sel("setCurrentPreviewItemIndex:"), 0);
        }
        return true;
    }
    private void SetPaths(string[] paths)
    {
        var pool = Native.Pool();
        var next = new List<IntPtr>();
        try
        {
            foreach (var path in paths)
            {
                var name = Native.String(Native.Class("NSString"), Native.Sel("stringWithUTF8String:"), path);
                var url = Native.Arg(Native.Class("NSURL"), Native.Sel("fileURLWithPath:"), name);
                if (url != IntPtr.Zero) next.Add(Native.Send(url, Native.Sel("retain")));
            }
            var old = urls; urls = next.ToArray();
            foreach (var url in old) Native.Send(url, Native.Sel("release"));
        }
        finally { Native.Pop(pool); }
    }
    public void Close()
    {
        Dispatcher.UIThread.VerifyAccess();
        opening.Cancel();
        if (disposed) return;
        if (Native.Exists() && (ownsPanel || urls.Length > 0 && Native.Send(Native.Panel, Native.Sel("currentController")) == IntPtr.Zero))
        {
            Native.Arg(Native.Panel, Native.Sel("orderOut:"), IntPtr.Zero);
            if (ownsPanel)
            {
                Native.Arg(Native.Panel, Native.Sel("setDataSource:"), IntPtr.Zero);
                Native.Arg(Native.Panel, Native.Sel("setDelegate:"), IntPtr.Zero);
            }
            SetPaths([]);
            Native.Send(Native.Panel, Native.Sel("updateController"));
            ownsPanel = false;
        }
        else SetPaths([]);
        nativeEstimate?.Dispose(); nativeEstimate = null;
    }
    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (disposed) return;
        Close(); opening.Dispose(); disposed = true;
        windows.Remove(view);
        owners.Remove(controller);
        Native.Send(controller, Native.Sel("release"));
    }

    private static class Native
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private static readonly IntPtr framework = NativeLibrary.Load("/System/Library/Frameworks/Quartz.framework/Frameworks/QuickLookUI.framework/QuickLookUI");
        private static readonly HashSet<IntPtr> hookedWindows = new();
        private static readonly Accept accept = (self, _, _) => windows.TryGetValue(self, out var owner) && owner.urls.Length > 0;
        private static readonly Control begin = (self, _, panel) =>
        {
            if (!windows.TryGetValue(self, out var owner)) return;
            owner.ownsPanel = true;
            Arg(panel, Sel("setDataSource:"), owner.controller); Arg(panel, Sel("setDelegate:"), owner.controller);
        };
        private static readonly Control end = (self, _, panel) =>
        {
            if (windows.TryGetValue(self, out var owner))
            {
                owner.ownsPanel = false;
                owner.nativeEstimate?.Dispose(); owner.nativeEstimate = null;
            }
            Arg(panel, Sel("setDataSource:"), IntPtr.Zero); Arg(panel, Sel("setDelegate:"), IntPtr.Zero);
        };
        private static readonly Count count = (self, _, _) => owners.TryGetValue(self, out var owner) ? owner.urls.Length : 0;
        private static readonly Item item = (self, _, _, index) => owners.TryGetValue(self, out var owner)
            && index >= 0 && index < owner.urls.Length ? owner.urls[(int)index] : IntPtr.Zero;
        private static readonly Event handle = Handle;
        public static readonly IntPtr ControllerClass = RegisterController();
        public static void EnsureLoaded() => _ = framework;
        public static IntPtr Panel => Send(Class("QLPreviewPanel"), Sel("sharedPreviewPanel"));
        public static bool Exists() => Integer(Class("QLPreviewPanel"), Sel("sharedPreviewPanelExists")) != 0;
        public static void InstallWindowController(IntPtr window)
        {
            var type = ObjectClass(window);
            if (hookedWindows.Contains(type)) return;
            // Add the documented controller methods to Avalonia's window delegate
            // (the window itself). Do not replace its delegate, class or responder chain.
            if (!AddMethod(type, Sel("acceptsPreviewPanelControl:"), Marshal.GetFunctionPointerForDelegate(accept), "B@:@")
                || !AddMethod(type, Sel("beginPreviewPanelControl:"), Marshal.GetFunctionPointerForDelegate(begin), "v@:@")
                || !AddMethod(type, Sel("endPreviewPanelControl:"), Marshal.GetFunctionPointerForDelegate(end), "v@:@"))
                throw new InvalidOperationException("The window already has a Quick Look controller.");
            hookedWindows.Add(type);
        }
        private static bool Handle(IntPtr self, IntPtr selector, IntPtr panel, IntPtr e)
        {
            if (!owners.TryGetValue(self, out var owner) || Integer(e, Sel("type")) != 10) return false;
            var key = Integer(e, Sel("keyCode"));
            if (key != 53 && (key != 49 || (Integer(e, Sel("modifierFlags")) & 0x1e0000) != 0)) return false;
            owner.Close(); return true;
        }
        private static IntPtr RegisterController()
        {
            _ = framework;
            var type = Allocate(Class("NSResponder"), "LazyCatQuickLookController", 0);
            if (type == IntPtr.Zero) throw new InvalidOperationException("Cannot create Quick Look responder.");
            void Method(string name, Delegate callback, string signature)
            {
                if (!AddMethod(type, Sel(name), Marshal.GetFunctionPointerForDelegate(callback), signature))
                    throw new InvalidOperationException("Cannot register Quick Look callback: " + name);
            }
            Method("numberOfPreviewItemsInPreviewPanel:", count, "q@:@");
            Method("previewPanel:previewItemAtIndex:", item, "@@:@q");
            Method("previewPanel:handleEvent:", handle, "B@:@@");
            Register(type); return type;
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private delegate bool Accept(IntPtr self, IntPtr selector, IntPtr panel);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Control(IntPtr self, IntPtr selector, IntPtr panel);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint Count(IntPtr self, IntPtr selector, IntPtr panel);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Item(IntPtr self, IntPtr selector, IntPtr panel, nint index);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] private delegate bool Event(IntPtr self, IntPtr selector, IntPtr panel, IntPtr e);
        [DllImport(ObjC, EntryPoint = "objc_getClass")] public static extern IntPtr Class(string name);
        [DllImport(ObjC, EntryPoint = "object_getClass")] private static extern IntPtr ObjectClass(IntPtr value);
        [DllImport(ObjC, EntryPoint = "sel_registerName")] public static extern IntPtr Sel(string name);
        [DllImport(ObjC, EntryPoint = "objc_allocateClassPair")] private static extern IntPtr Allocate(IntPtr superclass, string name, nuint extra);
        [DllImport(ObjC, EntryPoint = "objc_registerClassPair")] private static extern void Register(IntPtr type);
        [DllImport(ObjC, EntryPoint = "class_addMethod")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool AddMethod(IntPtr type, IntPtr selector, IntPtr method, string signature);
        [DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPush")] public static extern IntPtr Pool();
        [DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPop")] public static extern void Pop(IntPtr pool);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Arg(IntPtr self, IntPtr selector, IntPtr arg);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern nint Integer(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr String(IntPtr self, IntPtr selector, string value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern void SetIndex(IntPtr self, IntPtr selector, nint index);
    }
}
