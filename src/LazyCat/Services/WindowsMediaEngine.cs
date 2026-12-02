using System.Runtime.InteropServices;
using Avalonia.Threading;
using LazyCat.Core;

namespace LazyCat.Services;

// Media Foundation rendering mode: the OS owns decoding, audio and video buffers.
// The reservation is an estimate of native working memory, not a hard decoder limit.
public sealed unsafe class WindowsMediaEngine : IDisposable
{
    private IntPtr engine, extended;
    private readonly Notify notify;
    private ResourceBudget.Reservation? estimate;
    private bool started, disposed;
    internal event Action<uint, uint, int>? Changed;
    internal bool IsDisposed => disposed;
    internal double Position => engine == IntPtr.Zero ? 0 : ((delegate* unmanaged[Stdcall]<IntPtr, double>)Slot(engine, 16))(engine);
    internal double Duration => engine == IntPtr.Zero ? 0 : ((delegate* unmanaged[Stdcall]<IntPtr, double>)Slot(engine, 19))(engine);
    internal bool Paused => engine == IntPtr.Zero || ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(engine, 20))(engine) != 0;
    internal bool Ended => engine != IntPtr.Zero && ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(engine, 27))(engine) != 0;
    internal bool HasVideo => engine != IntPtr.Zero && ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(engine, 38))(engine) != 0;
    internal bool HasAudio => engine != IntPtr.Zero && ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(engine, 39))(engine) != 0;
    internal double Volume => engine == IntPtr.Zero ? 0 : ((delegate* unmanaged[Stdcall]<IntPtr, double>)Slot(engine, 36))(engine);
    internal bool Muted => engine != IntPtr.Zero && ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(engine, 34))(engine) != 0;
    internal bool Loop => engine != IntPtr.Zero && ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(engine, 30))(engine) != 0;
    internal double PlaybackRate => engine == IntPtr.Zero ? 1 : ((delegate* unmanaged[Stdcall]<IntPtr, double>)Slot(engine, 23))(engine);
    internal void SetLoop(bool value) => Check(((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Slot(engine, 31))(engine, value ? 1 : 0));
    internal void SetPlaybackRate(double value)
    {
        if (value is not (0.5 or 1 or 1.2 or 1.5 or 1.7 or 2 or 2.5)) throw new ArgumentOutOfRangeException(nameof(value));
        Check(((delegate* unmanaged[Stdcall]<IntPtr, double, int>)Slot(engine, 24))(engine, value));
    }
    internal ReadingImageSize PictureSize
    {
        get
        {
            if (engine == IntPtr.Zero) return default;
            uint width = 0, height = 0;
            _ = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, uint*, int>)Slot(engine, 41))(engine, &width, &height);
            if (width == 0 || height == 0) _ = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, uint*, int>)Slot(engine, 40))(engine, &width, &height);
            return new((int)Math.Min(width, int.MaxValue), (int)Math.Min(height, int.MaxValue));
        }
    }

    internal WindowsMediaEngine(IntPtr window)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        notify = new Notify((kind, detail, result) => Dispatcher.UIThread.Post(() => { if (!disposed) Changed?.Invoke(kind, detail, result); }));
        IntPtr attributes = IntPtr.Zero, factory = IntPtr.Zero, callback = IntPtr.Zero;
        try
        {
            estimate = ResourceBudget.Shared.Reserve("media-native-estimate", 32L << 20);
            Check(MFStartup(0x20070, 0)); started = true;
            Check(MFCreateAttributes(out attributes, 2));
            callback = Marshal.GetIUnknownForObject(notify);
            var callbackKey = new Guid("c60381b8-83a4-41f8-a3d0-de05076849a9");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr, int>)Slot(attributes, 27))(attributes, &callbackKey, callback));
            var windowKey = new Guid("d988879b-67c9-4d92-baa7-6eadd446039d");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)Slot(attributes, 22))(attributes, &windowKey, (ulong)window));
            var clsid = new Guid("b44392da-499b-446b-a4cb-005fead0e6d5");
            var iid = new Guid("4d645ace-26aa-4688-9be1-df3516990b93");
            Check(CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out factory));
            IntPtr value;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr*, int>)Slot(factory, 3))(factory, 0, attributes, &value));
            engine = value;
            var ex = new Guid("83015ead-b1e6-40d0-a98a-37145ffe1ad1");
            Check(Marshal.QueryInterface(engine, in ex, out extended));
        }
        catch { Dispose(); throw; }
        finally
        {
            if (callback != IntPtr.Zero) Marshal.Release(callback);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            if (attributes != IntPtr.Zero) Marshal.Release(attributes);
        }
    }

    internal void Open(string path, bool autoPlay = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        // The native file resolver accepts a Unicode filesystem path directly;
        // percent-escaped file URLs are not interpreted consistently by it.
        var text = Marshal.StringToBSTR(Path.GetFullPath(path));
        try { Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(engine, 6))(engine, text)); }
        finally { Marshal.FreeBSTR(text); }
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Slot(engine, 29))(engine, autoPlay ? 1 : 0));
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Slot(engine, 10))(engine, 4)); // PRELOAD_AUTOMATIC
        Check(Call(12));
    }
    internal void Play() => Check(Call(32));
    internal void Pause() => Check(Call(33));
    internal void Toggle()
    {
        if (!Paused && !Ended) { Pause(); return; }
        if (Ended) Seek(0);
        Play();
    }
    internal void Seek(double seconds)
    {
        if (!double.IsFinite(seconds) || !double.IsFinite(Duration) || Duration <= 0) return;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, double, int>)Slot(engine, 17))(engine, Math.Clamp(seconds, 0, Duration)));
    }
    internal void SetVolume(double value)
    {
        if (!double.IsFinite(value)) return;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, double, int>)Slot(engine, 37))(engine, Math.Clamp(value, 0, 1)));
    }
    internal void SetMuted(bool value) => Check(((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Slot(engine, 35))(engine, value ? 1 : 0));
    internal void Resize(int width, int height, uint background)
    {
        if (extended == IntPtr.Zero || width <= 0 || height <= 0) return;
        var rect = new VideoRect { Right = width, Bottom = height };
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, VideoRect*, uint*, int>)Slot(extended, 47))(extended, IntPtr.Zero, &rect, &background));
    }
    private int Call(int slot) => engine == IntPtr.Zero ? unchecked((int)0x80004005) : ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(engine, slot))(engine);
    private static IntPtr Slot(IntPtr value, int index) => (*(IntPtr**)value)[index];
    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; Changed = null;
        if (engine != IntPtr.Zero)
        {
            _ = Call(33); _ = Call(42); // Pause, Shutdown: release the source before its view.
            if (extended != IntPtr.Zero) { Marshal.Release(extended); extended = IntPtr.Zero; }
            Marshal.Release(engine); engine = IntPtr.Zero;
        }
        if (started) { _ = MFShutdown(); started = false; }
        estimate?.Dispose(); estimate = null;
        GC.KeepAlive(notify);
    }
    [StructLayout(LayoutKind.Sequential)] private struct VideoRect { public int Left, Top, Right, Bottom; }
    [ComVisible(true), Guid("fee7c112-e776-42b5-9bbf-0048524e2bd5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INotify { [PreserveSig] int EventNotify(uint kind, nuint param1, uint param2); }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class Notify(Action<uint, uint, int> changed) : INotify
    {
        public int EventNotify(uint kind, nuint param1, uint param2)
        {
            // This event must be acknowledged on the callback thread, even during shutdown.
            if (kind == 1008) { SetEvent((IntPtr)param1); return 0; }
            try
            {
                if (kind is 5 or 1014) System.Diagnostics.Trace.WriteLine($"Media Foundation event {kind}: code={param1}, HRESULT=0x{param2:x8}");
                changed(kind, unchecked((uint)param1), unchecked((int)param2));
            }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); }
            return 0;
        }
    }
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFShutdown();
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateAttributes(out IntPtr attributes, uint size);
    [DllImport("ole32.dll", ExactSpelling = true)] private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr value);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool SetEvent(IntPtr handle);
}
