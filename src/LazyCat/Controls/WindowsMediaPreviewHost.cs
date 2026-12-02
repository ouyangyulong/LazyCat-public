using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

// Native video occupies its own layout row. The two transport rows below it
// belong to the main Avalonia window and never cover or activate the video.
public sealed class WindowsMediaPreviewHost : UserControl, IMediaPreviewHost
{
    private readonly Window owner;
    private readonly string path;
    private readonly Action<Key> navigate;
    private readonly Action<ReadingPointerPhase, Point, MouseButton> pointer;
    private readonly Func<bool> canHandleInput, dismissContextMenu;
    private readonly Action playbackFailed;
    private readonly Action playbackReady;
    private readonly Action<double> playbackRateChanged;
    private static readonly PlatformSystemIconProvider icons = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly Popup hold;
    private readonly NativeSurface surface;
    internal MediaTransportBar Transport { get; }
    private readonly ReadingHoldIndicator ring = new() { Width = ReadingHoldIndicator.DisplaySize, Height = ReadingHoldIndicator.DisplaySize };
    private IntPtr window, videoWindow;
    private WindowsMediaEngine? engine;
    private MouseButton pressed, dismissButton;
    private bool stopped;
    private string? error;
    private CancellationTokenSource? fallbackIconLoad;
    private Avalonia.Media.Imaging.Bitmap? fallbackIcon;
    private CancellationTokenSource? artworkLoad;
    private ResourceLease<WriteableBitmap>? audioArtwork;
    private long openedAt;
    internal bool Ready { get; private set; }
    internal string? Error => error;
    internal WindowsMediaEngine? Engine => engine;
    internal IntPtr NativeWindow => window;
    internal IntPtr VideoWindow => videoWindow;

    public WindowsMediaPreviewHost(Window owner, string path, Action<Key> navigate,
        Action<ReadingPointerPhase, Point, MouseButton> pointer, Func<bool> canHandleInput,
        Func<bool> dismissContextMenu, double playbackRate, Action<double> playbackRateChanged,
        Action playbackFailed, Action playbackReady)
    {
        this.owner = owner; this.path = path; this.navigate = navigate; this.pointer = pointer;
        this.canHandleInput = canHandleInput; this.dismissContextMenu = dismissContextMenu;
        this.playbackFailed = playbackFailed; this.playbackReady = playbackReady; this.playbackRateChanged = playbackRateChanged;
        Focusable = false;
        Transport = new MediaTransportBar(owner, path, playbackRate, canHandleInput, navigate);
        Transport.PlayRequested += TogglePlayback;
        Transport.LoopRequested += () => Run(() => engine?.SetLoop(!engine.Loop));
        Transport.RateRequested += rate => Run(() =>
        {
            if (engine is null) return;
            engine.SetPlaybackRate(rate);
            playbackRateChanged(rate);
        });
        Transport.VolumeRequested += level => Run(() => { engine?.SetVolume(level); engine?.SetMuted(false); });
        Transport.SeekRequested += position => Run(() => engine?.Seek(position));
        surface = new NativeSurface(this);
        var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        layout.Children.Add(surface);
        Grid.SetRow(Transport, 1);
        layout.Children.Add(Transport);
        Content = layout;
        hold = MakePopup(ring);
        LogicalChildren.Add(hold);
        timer.Tick += Tick;
        owner.Deactivated += OwnerDeactivated;
        DetachedFromVisualTree += (_, _) => Stop();
    }

    private Popup MakePopup(Control child) => new()
    {
        PlacementTarget = this, Placement = PlacementMode.AnchorAndGravity, PlacementAnchor = PopupAnchor.TopLeft,
        PlacementGravity = PopupGravity.BottomRight, PlacementRect = new Rect(0, 0, 1, 1), Child = child,
        IsLightDismissEnabled = false, WindowManagerAddShadowHint = false,
        TakesFocusFromNativeControl = false
    };
    private IPlatformHandle CreateSurface(IPlatformHandle parent)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        window = Native.Create(parent.Handle, this);
        try
        {
            videoWindow = Native.Create(window, this, visible: false);
            engine = new WindowsMediaEngine(videoWindow);
            engine.Changed += MediaChanged;
            engine.Open(path);
            openedAt = Environment.TickCount64;
            timer.Start();
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or Win32Exception or IOException or OutOfMemoryException)
        { Fail("当前系统无法播放此媒体。", ex); }
        return new PlatformHandle(window, "HWND");
    }
    private void DestroySurface(IPlatformHandle control)
    {
        if (error is null) Stop();
        if (videoWindow != IntPtr.Zero) { Native.Remove(videoWindow); videoWindow = IntPtr.Zero; }
        Native.Remove(control.Handle); window = IntPtr.Zero;
    }
    private void MediaChanged(uint kind, uint detail, int result)
    {
        if (stopped || error is not null) return;
        if (kind == 5 || kind == 1014)
        {
            Fail(result switch
            {
                unchecked((int)0x80070002) or unchecked((int)0x80070003) => "媒体文件已不存在或无法找到。",
                unchecked((int)0x80070005) => "没有权限读取此媒体文件。",
                unchecked((int)0x80070020) => "媒体文件正在被其他程序占用。",
                unchecked((int)0xc00d36c4) or unchecked((int)0xc00d5212) => "系统不支持此媒体格式或编码。",
                _ => "无法播放此媒体，文件可能不受支持或无法读取。"
            });
            return;
        }
        // Metadata can arrive before the renderer rejects the codec. Video
        // waits for playing or the first frame; audio can use CanPlay.
        if (kind is 13 or 1009 || kind == 14 && engine is { HasVideo: false })
        {
            var wasReady = Ready;
            if (engine is { HasAudio: false, HasVideo: false }) { Fail("此文件没有可播放的音视频轨道。"); return; }
            if (!wasReady && Transport.SelectedRate != 1)
            {
                Run(() => engine!.SetPlaybackRate(Transport.SelectedRate));
                if (error is not null) return;
            }
            Ready = true;
            ResizeVideo();
            Native.InvalidateRect(window, IntPtr.Zero, true);
            if (!wasReady && error is null)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (stopped || !Ready) return;
                    Transport.SetReady(true);
                    playbackReady();
                    if (engine is { HasAudio: true, HasVideo: false }) _ = LoadAudioArtworkAsync();
                }, DispatcherPriority.Background);
            }
        }
        RefreshTransport();
    }
    private void Fail(string message, Exception? ex = null)
    {
        if (stopped || error is not null) return;
        error = message; Ready = false;
        ClearAudioArtwork();
        if (ex is not null) System.Diagnostics.Trace.WriteLine("Windows media: " + ex);
        engine?.Dispose(); engine = null;
        if (videoWindow != IntPtr.Zero) Native.ShowWindow(videoWindow, 0);
        timer.Stop(); hold.IsOpen = false;
        Transport.SetReady(false);
        // Surface creation can report a synchronous error while Avalonia is
        // attaching the HWND. Let that attachment finish before replacing it.
        Dispatcher.UIThread.Post(() =>
        {
            if (stopped) return;
            playbackFailed();
            var placeholder = new Grid { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Width = 96, Height = 96, IsHitTestVisible = false };
            var glyph = new PathIcon { Width = 60, Height = 72,
                Data = Geometry.Parse("M 0,0 L 32,0 L 48,16 L 48,60 L 0,60 Z M 32,0 L 32,16 L 48,16") };
            glyph[!ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("LazyCatReaderSecondaryTextBrush");
            placeholder.Children.Add(glyph);
            Content = placeholder;
            _ = LoadFallbackIconAsync(placeholder);
        });
    }

    private async Task LoadAudioArtworkAsync()
    {
        using var load = artworkLoad = new CancellationTokenSource();
        try
        {
            var image = await AudioArtwork.ReadAsync(path, owner.Screens.ScreenFromTopLevel(owner)?.Bounds.Size ?? default, load.Token);
            if (stopped || !Ready || load.IsCancellationRequested || window == IntPtr.Zero) { image?.Dispose(); return; }
            audioArtwork = image;
            if (image is not null) Native.InvalidateRect(window, IntPtr.Zero, false);
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        finally { artworkLoad = null; }
    }

    private void ClearAudioArtwork()
    {
        artworkLoad?.Cancel();
        audioArtwork?.Dispose();
        audioArtwork = null;
    }

    private async Task LoadFallbackIconAsync(Grid placeholder)
    {
        using var load = fallbackIconLoad = new CancellationTokenSource();
        try
        {
            var item = new ContentItem(ContentLocation.Local(path), Path.GetFileName(path), false, null);
            var icon = await icons.ReadTypeAsync(item, load.Token);
            if (stopped || load.IsCancellationRequested) { icon?.Dispose(); return; }
            if (icon is null) return;
            fallbackIcon = icon;
            placeholder.Children.Clear();
            placeholder.Children.Add(new Image { Source = icon, Stretch = Stretch.Uniform });
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        finally { fallbackIconLoad = null; }
    }
    private void Run(Action action)
    {
        if (stopped || error is not null) return;
        try { action(); RefreshTransport(); }
        catch (COMException ex) { Fail("无法完成播放操作，请重新打开文件。", ex); }
    }
    public void TogglePlayback() => Run(() => engine?.Toggle());
    internal bool OwnsPopupInput(object? source) =>
        (window == IntPtr.Zero || Native.GetFocus() != window && Native.GetFocus() != videoWindow)
        && Transport.OwnsPopupInput(source);
    private void Tick(object? sender, EventArgs e)
    {
        if (stopped) return;
        if (!Ready && Environment.TickCount64 - openedAt > 15000)
        { Fail("媒体加载超时，请重新打开或切换文件。"); return; }
        Run(() => { });
        if (engine is null) return;
        Transport.SetEnabled(Ready);
    }
    private void RefreshTransport()
    {
        if (engine is null || stopped) return;
        Transport.UpdateState(Ready, engine.Duration, engine.Position, engine.Paused || engine.Ended, engine.Loop, engine.Volume);
    }
    private void ResizeVideo()
    {
        if (window == IntPtr.Zero || engine is null) return;
        if (!Native.GetClientRect(window, out var rect) || rect.Right <= 0 || rect.Bottom <= 0) return;
        Run(() =>
        {
            if (engine is null || videoWindow == IntPtr.Zero) return;
            var picture = engine.PictureSize;
            var frame = picture.Aspect > 0
                ? MediaViewport.FitPixels(new(picture.Width, picture.Height), new(rect.Right, rect.Bottom), enlarge: true)
                : new PixelRect(0, 0, rect.Right, rect.Bottom);
            Transport.SetVideoWidth(frame.X / owner.RenderScaling, frame.Width / owner.RenderScaling);
            if (Ready && engine.HasVideo)
                Native.SetWindowPos(videoWindow, IntPtr.Zero, frame.X, frame.Y,
                    frame.Width, frame.Height, 0x0054); // SWP_SHOWWINDOW | SWP_NOACTIVATE | SWP_NOZORDER
            var color = ReadingBackground;
            engine.Resize(frame.Width, frame.Height, 0xff000000u | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B);
            Native.InvalidateRect(window, IntPtr.Zero, true);
        });
    }
    private Color ReadingBackground => (Background as ISolidColorBrush)?.Color ?? Color.Parse("#E7E8EA");
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != BackgroundProperty || window == IntPtr.Zero || stopped) return;
        if (engine is not null) ResizeVideo();
        else Native.InvalidateRect(window, IntPtr.Zero, true);
    }
    private void OwnerDeactivated(object? sender, EventArgs e)
    { CancelPointer(); hold.IsOpen = false; }
    private void CancelPointer()
    {
        if (pressed == MouseButton.None) return;
        var button = pressed; pressed = MouseButton.None;
        if (Native.GetCapture() == window || Native.GetCapture() == videoWindow) Native.ReleaseCapture();
        pointer(ReadingPointerPhase.Canceled, default, button);
    }
    public void Stop()
    {
        if (stopped) return;
        stopped = true; CancelPointer(); timer.Stop(); timer.Tick -= Tick;
        ClearAudioArtwork();
        fallbackIconLoad?.Cancel();
        fallbackIcon?.Dispose(); fallbackIcon = null;
        Transport.Stop();
        hold.IsOpen = false;
        owner.Deactivated -= OwnerDeactivated;
        engine?.Dispose(); engine = null; Ready = false;
        if (videoWindow != IntPtr.Zero) Native.ShowWindow(videoWindow, 0);
    }

    internal void ReturnFocusToReader(Control reader)
    {
        if (!owner.IsActive) return;
        var focus = Native.GetFocus();
        var nativeFocus = focus != IntPtr.Zero && (focus == window || focus == videoWindow || Native.IsChild(window, focus));
        if (nativeFocus && owner.TryGetPlatformHandle() is { Handle: var ownerHandle })
            Native.SetFocus(ownerHandle);
        if (nativeFocus || IsKeyboardFocusWithin || Transport.VolumeHasFocus) reader.Focus();
    }
    public void ShowHoldIndicator(Point position, double progress, Color color)
    {
        if (stopped) return;
        hold.HorizontalOffset = position.X; hold.VerticalOffset = position.Y;
        ring.Progress = progress; ring.RingBrush = new SolidColorBrush(color); hold.IsOpen = true;
    }
    public void HideHoldIndicator() => hold.IsOpen = false;

    private IntPtr Message(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam)
    {
        if (message == 5 && hwnd == window) ResizeVideo();
        if (message == 15 && (hwnd == window || engine is null || !engine.HasVideo))
        {
            Native.Paint(hwnd, Ready && engine?.HasVideo == false ? Path.GetFileName(path) : "",
                ReadingBackground, hwnd == window ? audioArtwork?.Value : null);
            return IntPtr.Zero;
        }
        if (stopped) return Native.DefWindowProc(hwnd, message, wparam, lparam);
        if (message is 0x100 or 0x104)
        {
            if (!canHandleInput()) return IntPtr.Zero;
            if (Native.GetKeyState(0x10) < 0 || Native.GetKeyState(0x11) < 0 || Native.GetKeyState(0x12) < 0)
                return ForwardKey(hwnd, message, wparam, lparam);
            var key = (int)wparam switch { 0x20 => Key.Space, 0x25 => Key.Left, 0x27 => Key.Right, 0x24 => Key.Home, 0x23 => Key.End, 0x1b => Key.Escape, 8 => Key.Back, 0x7a => Key.F11, _ => Key.None };
            if (key == Key.Space) { if (((long)lparam & (1L << 30)) == 0) TogglePlayback(); }
            else if (key != Key.None) Dispatcher.UIThread.Post(() => { if (!stopped) navigate(key); });
            else if ((int)wparam is not (0x26 or 0x28)) return ForwardKey(hwnd, message, wparam, lparam);
            return IntPtr.Zero;
        }
        if (message is 0x201 or 0x204 or 0x202 or 0x205 or 0x200)
        {
            var nativePoint = new Native.NativePoint { X = (short)((long)lparam & 0xffff), Y = (short)(((long)lparam >> 16) & 0xffff) };
            if (hwnd != window) Native.MapWindowPoints(hwnd, window, ref nativePoint, 1);
            var point = new Point(nativePoint.X / owner.RenderScaling, nativePoint.Y / owner.RenderScaling);
            var button = message is 0x201 or 0x202 ? MouseButton.Left : MouseButton.Right;
            if (message is 0x201 or 0x204)
            {
                CancelPointer();
                if (Transport.DismissPopups())
                {
                    dismissButton = button; return IntPtr.Zero;
                }
                if (dismissContextMenu()) { dismissButton = button; return IntPtr.Zero; }
                if (!canHandleInput()) return IntPtr.Zero;
                Native.SetFocus(hwnd); Native.SetCapture(hwnd); pressed = button;
                pointer(ReadingPointerPhase.Pressed, point, button);
            }
            else if (message is 0x202 or 0x205)
            {
                if (dismissButton == button) { dismissButton = MouseButton.None; return IntPtr.Zero; }
                if (pressed == button)
                {
                    pressed = MouseButton.None; Native.ReleaseCapture();
                    pointer(ReadingPointerPhase.Released, point, button);
                }
            }
            else if (pressed != MouseButton.None) pointer(ReadingPointerPhase.Moved, point, pressed);
            return IntPtr.Zero;
        }
        if (message is 0x215 or 0x1f or 8) CancelPointer();
        return Native.DefWindowProc(hwnd, message, wparam, lparam);
    }

    private IntPtr ForwardKey(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam)
    {
        // Child HWND key messages do not bubble through Avalonia. Preserve the
        // existing window shortcuts (Ctrl+O, Tab, Alt+F4...) at their original owner.
        if (owner.TryGetPlatformHandle() is { Handle: var target } && target != IntPtr.Zero)
        { Native.PostMessage(target, message, wparam, lparam); return IntPtr.Zero; }
        return Native.DefWindowProc(hwnd, message, wparam, lparam);
    }

    private sealed class NativeSurface(WindowsMediaPreviewHost host) : NativeControlHost
    {
        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent) => host.CreateSurface(parent);
        protected override void DestroyNativeControlCore(IPlatformHandle control) => host.DestroySurface(control);
    }

    private static class Native
    {
        private static readonly Dictionary<IntPtr, WindowsMediaPreviewHost> hosts = new();
        private static readonly WndProc procedure = Dispatch;
        private static ushort atom;
        internal static IntPtr Create(IntPtr parent, WindowsMediaPreviewHost host, bool visible = true)
        {
            if (atom == 0)
            {
                var cls = new WindowClass { Size = (uint)Marshal.SizeOf<WindowClass>(), Procedure = Marshal.GetFunctionPointerForDelegate(procedure), Instance = GetModuleHandle(null), Name = "LazyCat.MediaSurface", Cursor = LoadCursor(IntPtr.Zero, (IntPtr)32512) };
                atom = RegisterClassEx(ref cls);
                if (atom == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            var style = 0x46000000u | (visible ? 0x10000000u : 0);
            var hwnd = CreateWindowEx(0, "LazyCat.MediaSurface", "", style, 0, 0, 640, 480, parent, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
            if (hwnd == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            hosts.Add(hwnd, host); return hwnd;
        }
        internal static void Remove(IntPtr hwnd) { hosts.Remove(hwnd); DestroyWindow(hwnd); }
        private static IntPtr Dispatch(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp)
        {
            try { return hosts.TryGetValue(hwnd, out var host) ? host.Message(hwnd, msg, wp, lp) : DefWindowProc(hwnd, msg, wp, lp); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine("Media window: " + ex); return DefWindowProc(hwnd, msg, wp, lp); }
        }
        internal static void Paint(IntPtr hwnd, string message, Color background, WriteableBitmap? artwork)
        {
            var dc = BeginPaint(hwnd, out var paint);
            try
            {
                GetClientRect(hwnd, out var rect);
                var brush = CreateSolidBrush((uint)background.R | ((uint)background.G << 8) | ((uint)background.B << 16));
                try { FillRect(dc, ref rect, brush); }
                finally { DeleteObject(brush); }
                if (artwork is not null)
                {
                    var original = DecodedPageInfo.Size(artwork);
                    var frame = MediaViewport.FitPixels(new(original.Width, original.Height), new(rect.Right, rect.Bottom), enlarge: false);
                    var size = artwork.PixelSize;
                    if (frame.Width > 0 && frame.Height > 0)
                    {
                        using var pixels = artwork.Lock();
                        var info = new BitmapInfo { Size = 40, Width = pixels.RowBytes / 4, Height = -size.Height, Planes = 1, Bits = 32 };
                        SetStretchBltMode(dc, 4); // HALFTONE
                        StretchDIBits(dc, frame.X, frame.Y, frame.Width, frame.Height,
                            0, 0, size.Width, size.Height, pixels.Address, ref info, 0, 0x00CC0020); // SRCCOPY
                    }
                    return;
                }
                if (string.IsNullOrEmpty(message)) return;
                var textColor = background.R * 299 + background.G * 587 + background.B * 114 > 150000 ? 0x00302b28u : 0x00eeeeeeu;
                SetTextColor(dc, textColor); SetBkMode(dc, 1);
                rect.Left += 24; rect.Right -= 24;
                DrawText(dc, message, -1, ref rect, 0x25 | 0x8000);
            }
            finally { EndPaint(hwnd, ref paint); }
        }
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WindowClass
        {
            public uint Size, Style; public IntPtr Procedure; public int ClassExtra, WindowExtra;
            public IntPtr Instance, Icon, Cursor, Background; public string? Menu, Name; public IntPtr SmallIcon;
        }
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] internal struct NativePoint { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
        {
            public uint Size;
            public int Width, Height;
            public ushort Planes, Bits;
            public uint Compression, ImageBytes;
            public int XPelsPerMeter, YPelsPerMeter;
            public uint Colors, ImportantColors;
        }
        [StructLayout(LayoutKind.Sequential)] private unsafe struct PaintData
        { public IntPtr Dc; public int Erase; public Rect Rect; public int Restore, IncUpdate; public fixed byte Reserved[32]; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WindowClass value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint ex, string cls, string text, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] internal static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, bool erase);
        [DllImport("user32.dll")] internal static extern IntPtr SetFocus(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern IntPtr GetFocus();
        [DllImport("user32.dll")] internal static extern IntPtr SetCapture(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool ReleaseCapture();
        [DllImport("user32.dll")] internal static extern IntPtr GetCapture();
        [DllImport("user32.dll")] internal static extern int MapWindowPoints(IntPtr from, IntPtr to, ref NativePoint point, uint count);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] internal static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")] internal static extern short GetKeyState(int key);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
        [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr hwnd, out PaintData data);
        [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr hwnd, ref PaintData data);
        [DllImport("user32.dll")] private static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
        [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr dc, uint color);
        [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] private static extern int StretchDIBits(IntPtr dc, int x, int y, int width, int height,
            int sourceX, int sourceY, int sourceWidth, int sourceHeight, IntPtr pixels, ref BitmapInfo info, uint usage, uint operation);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawText(IntPtr dc, string text, int count, ref Rect rect, uint format);
    }
}
