using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

// AVPlayerLayer draws the video inside a themed AppKit surface.
public sealed class MacMediaPreviewHost : UserControl, IMediaPreviewHost
{
    private readonly Window owner;
    private readonly string path;
    private readonly Action<Key> navigate;
    private readonly Action<ReadingPointerPhase, Point, MouseButton> pointer;
    private readonly Func<bool> canHandleInput, dismissContextMenu;
    private readonly NativeSurface nativeView;
    private readonly bool isVideo;
    private readonly LatestWorkQueue artwork = new();
    private ResourceLease<MacImagePixels.NativeImage>? artworkImage;
    private ReadingImageSize artworkSize;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private double playbackRate;
    private bool ready, stopped, playRequested, looping, surfacePresented;
    private IntPtr preview, player, window, monitor, mediaLayer, defaultAudioView, holdLayer, holdTrack, holdOutline, holdProgress;
    private Color holdTrackColor;
    private MouseButton dismissButton;
    private MouseButton pointerButton;
    private bool changedMouseEvents;
    // Reserve during construction, inside the caller's cancellable opening path,
    // rather than throwing a budget refusal from a later native layout callback.
    private ResourceBudget.Reservation? nativeEstimate;
    internal MediaTransportBar Transport { get; }
    public bool IsCreated => preview != IntPtr.Zero;

    public MacMediaPreviewHost(Window owner, string path, bool isVideo, Action<Key> navigate,
        Action<ReadingPointerPhase, Point, MouseButton> pointer, Func<bool> canHandleInput, Func<bool> dismissContextMenu,
        double playbackRate, Action<double> playbackRateChanged)
    {
        this.owner = owner; this.path = path; this.navigate = navigate; this.pointer = pointer;
        this.isVideo = isVideo;
        this.canHandleInput = canHandleInput; this.dismissContextMenu = dismissContextMenu; this.playbackRate = playbackRate;
        nativeEstimate = ResourceBudget.Shared.Reserve("media-native-estimate", 32L << 20);
        Focusable = false;
        Transport = new(owner, path, playbackRate, canHandleInput, navigate);
        Transport.PlayRequested += TogglePlayback;
        Transport.LoopRequested += () => { looping = !looping; RefreshTransport(); };
        Transport.SeekRequested += Seek;
        Transport.VolumeRequested += level => Native.SetFloat(player, Native.Sel("setVolume:"), (float)level);
        Transport.RateRequested += rate =>
        {
            this.playbackRate = rate;
            playbackRateChanged(rate);
            if (playRequested) Play();
        };
        nativeView = new(this);
        nativeView.SizeChanged += (_, _) => ResizeTransport();
        nativeView.LayoutUpdated += (_, _) => PresentNativeSurface();
        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions
            {
                new(GridLength.Star),
                new(isVideo ? new GridLength(MediaTransportBar.TotalHeight) : GridLength.Auto)
            }
        };
        layout.Children.Add(nativeView);
        Grid.SetRow(Transport, 1);
        layout.Children.Add(Transport);
        Content = layout;
        timer.Tick += (_, _) => RefreshTransport();
        owner.Deactivated += OwnerDeactivated;
        DetachedFromVisualTree += (_, _) => Stop();
    }

    private IPlatformHandle CreateSurface()
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        Native.EnsureLoaded();
        window = owner.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        var pool = Native.Pool();
        try
        {
            changedMouseEvents = !Native.Bool(window, Native.Sel("acceptsMouseMovedEvents"));
            if (changedMouseEvents) Native.SetInteger(window, Native.Sel("setAcceptsMouseMovedEvents:"), 1);
            preview = Native.Init(Native.Send(Native.SurfaceClass, Native.Sel("alloc")), Native.Sel("initWithFrame:"), default);
            if (preview == IntPtr.Zero) throw new IOException("无法创建系统媒体预览。");
            Native.SetInteger(preview, Native.Sel("setHidden:"), 1);
            Native.SetInteger(preview, Native.Sel("setWantsLayer:"), 1);
            Native.SetInteger(Native.Send(preview, Native.Sel("layer")), Native.Sel("setMasksToBounds:"), 1);
            ApplyReaderBackground();
            var name = Native.Text(Native.Class("NSString"), Native.Sel("stringWithUTF8String:"), path);
            var url = Native.Arg(Native.Class("NSURL"), Native.Sel("fileURLWithPath:"), name);
            player = Native.Arg(Native.Send(Native.Class("AVPlayer"), Native.Sel("alloc")), Native.Sel("initWithURL:"), url);
            if (player == IntPtr.Zero) throw new IOException("无法创建系统媒体播放器。");
            mediaLayer = Native.Send(Native.Send(Native.Class(isVideo ? "AVPlayerLayer" : "CALayer"), Native.Sel("alloc")), Native.Sel("init"));
            if (mediaLayer == IntPtr.Zero) throw new IOException("无法创建系统媒体画面。");
            if (isVideo)
            {
                Native.SetInteger(mediaLayer, Native.Sel("setHidden:"), 1);
                Native.Arg(mediaLayer, Native.Sel("setPlayer:"), player);
                // The layer already has the fitted rectangle. Fill its snapped
                // pixel edges without a second fractional aspect-fit inset.
                Native.Arg(mediaLayer, Native.Sel("setVideoGravity:"), Native.ResizeVideoGravity);
            }
            Native.Arg(Native.Send(preview, Native.Sel("layer")), Native.Sel("addSublayer:"), mediaLayer);
            Native.SetInteger(player, Native.Sel("setActionAtItemEnd:"), 1); // AVPlayerActionAtItemEndPause
            Play();
            timer.Start();
            Native.Active = this;
            const nuint eventMask = (1u << 10) | (1u << 1) | (1u << 2) | (1u << 3) | (1u << 4) | (1u << 5) | (1u << 6) | (1u << 7);
            monitor = Native.AddMonitor(Native.Class("NSEvent"), Native.Sel("addLocalMonitorForEventsMatchingMask:handler:"), eventMask, Native.EventBlock);
            if (monitor != IntPtr.Zero) Native.Send(monitor, Native.Sel("retain"));
            else throw new IOException("无法接入媒体阅读按键。");
            return new PlatformHandle(preview, "NSView");
        }
        catch { Release(); throw; }
        finally { Native.Pop(pool); }
    }
    public void Stop()
    {
        if (stopped) return;
        stopped = true;
        Native.SetInteger(preview, Native.Sel("setHidden:"), 1);
        timer.Stop();
        artwork.Cancel();
        Transport.Stop();
        owner.Deactivated -= OwnerDeactivated;
        CancelPointer(); dismissButton = MouseButton.None;
        if (holdLayer != IntPtr.Zero)
        {
            Native.Send(holdLayer, Native.Sel("removeFromSuperlayer"));
            Native.Send(holdLayer, Native.Sel("release")); holdLayer = holdTrack = holdOutline = holdProgress = IntPtr.Zero;
        }
        if (changedMouseEvents) { Native.SetInteger(window, Native.Sel("setAcceptsMouseMovedEvents:"), 0); changedMouseEvents = false; }
        if (monitor != IntPtr.Zero)
        {
            Native.Arg(Native.Class("NSEvent"), Native.Sel("removeMonitor:"), monitor);
            Native.Send(monitor, Native.Sel("release")); monitor = IntPtr.Zero;
        }
        if (ReferenceEquals(Native.Active, this)) Native.Active = null;
        if (defaultAudioView != IntPtr.Zero)
        {
            Native.Arg(defaultAudioView, Native.Sel("setPlayer:"), IntPtr.Zero);
            Native.Send(defaultAudioView, Native.Sel("removeFromSuperview"));
            Native.Send(defaultAudioView, Native.Sel("release")); defaultAudioView = IntPtr.Zero;
        }
        if (mediaLayer != IntPtr.Zero)
        {
            if (isVideo) Native.Arg(mediaLayer, Native.Sel("setPlayer:"), IntPtr.Zero);
            else Native.Arg(mediaLayer, Native.Sel("setContents:"), IntPtr.Zero);
            Native.Send(mediaLayer, Native.Sel("removeFromSuperlayer"));
            Native.Send(mediaLayer, Native.Sel("release")); mediaLayer = IntPtr.Zero;
        }
        artworkImage?.Dispose(); artworkImage = null;
        if (player != IntPtr.Zero)
        {
            Native.Send(player, Native.Sel("pause"));
            Native.Arg(player, Native.Sel("replaceCurrentItemWithPlayerItem:"), IntPtr.Zero);
            Native.Send(player, Native.Sel("release")); player = IntPtr.Zero;
        }
        if(preview==IntPtr.Zero){nativeEstimate?.Dispose();nativeEstimate=null;}
    }

    private void PresentNativeSurface()
    {
        if (surfacePresented || stopped || preview == IntPtr.Zero || !nativeView.IsEffectivelyVisible
            || nativeView.Bounds.Width <= 0 || nativeView.Bounds.Height <= 0
            || (isVideo && !ready)
            || !nativeView.TryUpdateNativeControlPosition()) return;
        // Wait for the fitted video rectangle as well as the native attachment.
        // Revealing the controls uses the row that layout already reserved.
        var sized = ResizeTransport(revealVideo: isVideo);
        if (isVideo && !sized) return;
        surfacePresented = true;
        Native.SetInteger(preview, Native.Sel("setHidden:"), 0);
    }
    private void Release()
    {
        Stop();
        if (preview != IntPtr.Zero)
        {
            // NativeControlHost still owns the parent/attachment until destroy.
            Native.Send(preview, Native.Sel("removeFromSuperview"));
            Native.Send(preview, Native.Sel("release")); preview = IntPtr.Zero;
        }
        nativeEstimate?.Dispose();nativeEstimate=null;
    }
    public void TogglePlayback()
    {
        if (stopped || player == IntPtr.Zero) return;
        var duration = Duration;
        var ended = AtEnd(Position, duration);
        if (playRequested && !ended)
        {
            playRequested = false;
            Native.Send(player, Native.Sel("pause"));
        }
        else
        {
            if (ended) Seek(0);
            Play();
        }
    }

    private double Position => Seconds(Native.Time(player, Native.Sel("currentTime")));
    private double Duration => Seconds(Native.Time(Native.Send(player, Native.Sel("currentItem")), Native.Sel("duration")));
    private static double Seconds(MediaTime time) => (time.Flags & 31) is 1 or 3 && time.Scale > 0
        ? time.Value / (double)time.Scale : double.NaN;
    private static bool AtEnd(double position, double duration) => duration > 0 && position >= duration - .02;

    private void Play()
    {
        playRequested = true;
        Native.SetFloat(player, Native.Sel("setRate:"), (float)playbackRate);
    }

    private void Seek(double position)
    {
        if (!ready || !double.IsFinite(position)) return;
        var zero = new MediaTime { Scale = 600, Flags = 1 };
        var time = zero;
        time.Value = (long)Math.Round(position * time.Scale);
        Native.Seek(player, Native.Sel("seekToTime:toleranceBefore:toleranceAfter:"), time, zero, zero);
    }

    private void RefreshTransport()
    {
        if (stopped || player == IntPtr.Zero) return;
        var status = Native.Integer(Native.Send(player, Native.Sel("currentItem")), Native.Sel("status"));
        if (status == 2) { timer.Stop(); Transport.SetReady(false); return; }
        if (status != 1) return;
        if (!ready)
        {
            ready = true;
            Transport.SetReady(true);
            if (!isVideo) _ = artwork.Replace(LoadArtworkAsync);
        }
        if (surfacePresented) ResizeTransport();
        else PresentNativeSurface();
        Transport.SetEnabled(true);
        var duration = Duration;
        var position = Position;
        if (playRequested && Native.Float(player, Native.Sel("rate")) == 0 && AtEnd(position, duration))
        {
            playRequested = looping;
            if (looping) { Seek(0); Play(); }
        }
        Transport.UpdateState(true, duration, position, !playRequested, looping, Native.Float(player, Native.Sel("volume")));
    }

    private bool ResizeTransport(bool revealVideo = false)
    {
        if (mediaLayer == IntPtr.Zero || !ready) return false;
        var bounds = nativeView.Bounds.Size;
        if (!isVideo)
        {
            var nativeBounds = Native.Rect(preview, Native.Sel("bounds"));
            bounds = new Size(nativeBounds.Width, nativeBounds.Height);
        }
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        var scale = owner.RenderScaling;
        var available = PixelSize.FromSize(bounds, scale);
        if (available.Width <= 0 || available.Height <= 0) return false;
        PixelRect pixels;
        if (isVideo)
        {
            var size = Native.GetSize(Native.Send(player, Native.Sel("currentItem")), Native.Sel("presentationSize"));
            if (size.Width <= 0 || size.Height <= 0 || !double.IsFinite(size.Width) || !double.IsFinite(size.Height)) return false;
            pixels = MediaViewport.FitPixels(new(size.Width, size.Height), available, enlarge: true);
        }
        else pixels = MediaViewport.FitPixels(new(artworkSize.Width, artworkSize.Height), available, enlarge: false);
        var frame = new NativeRect { X = pixels.X / scale, Y = pixels.Y / scale, Width = pixels.Width / scale, Height = pixels.Height / scale };
        var transaction = Native.Class("CATransaction");
        Native.Send(transaction, Native.Sel("begin"));
        try
        {
            Native.SetInteger(transaction, Native.Sel("setDisableActions:"), 1);
            Native.SetRect(mediaLayer, Native.Sel("setFrame:"), frame);
            if (revealVideo) Native.SetInteger(mediaLayer, Native.Sel("setHidden:"), 0);
        }
        finally { Native.Send(transaction, Native.Sel("commit")); }
        Transport.SetVideoWidth(isVideo ? frame.X : 0, isVideo ? frame.Width : available.Width / scale);
        return true;
    }

    private async Task LoadArtworkAsync(CancellationToken token)
    {
        try
        {
            using var image = await AudioArtwork.ReadAsync(path, owner.Screens.ScreenFromTopLevel(owner)?.Bounds.Size ?? default, token);
            if (token.IsCancellationRequested || mediaLayer == IntPtr.Zero) return;
            if (image is null)
            {
                ShowDefaultAudioGraphic();
                return;
            }
            artworkImage = MacImagePixels.MakeImage(image.Value);
            artworkSize = DecodedPageInfo.Size(image.Value);
            ResizeTransport();
            Native.Arg(mediaLayer, Native.Sel("setContents:"), artworkImage.Value.Handle);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (ContentDisplayIssues.IsReadFailure(error))
        {
            System.Diagnostics.Trace.WriteLine("Mac audio artwork: " + error.Message);
            if (!token.IsCancellationRequested && mediaLayer != IntPtr.Zero) ShowDefaultAudioGraphic();
        }
    }

    private void ShowDefaultAudioGraphic()
    {
        Native.EnsureAudioPlayerViewLoaded();
        var pool = Native.Pool();
        try
        {
            defaultAudioView = Native.Init(Native.Send(Native.Class("AVPlayerView"), Native.Sel("alloc")),
                Native.Sel("initWithFrame:"), Native.Rect(preview, Native.Sel("bounds")));
            if (defaultAudioView == IntPtr.Zero) return;
            Native.SetInteger(defaultAudioView, Native.Sel("setWantsLayer:"), 1);
            Native.SetInteger(defaultAudioView, Native.Sel("setControlsStyle:"), 0); // AVPlayerViewControlsStyleNone
            Native.SetInteger(defaultAudioView, Native.Sel("setUpdatesNowPlayingInfoCenter:"), 0);
            Native.SetInteger(defaultAudioView, Native.Sel("setAutoresizingMask:"), 2 | 16);
            Native.Arg(defaultAudioView, Native.Sel("setPlayer:"), player);
            Native.Arg(preview, Native.Sel("addSubview:"), defaultAudioView);
        }
        finally { Native.Pop(pool); }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BackgroundProperty) ApplyReaderBackground();
    }

    private void ApplyReaderBackground()
    {
        if (preview == IntPtr.Zero || Background is not ISolidColorBrush brush) return;
        var pool = Native.Pool();
        try
        {
            var color = brush.Color;
            var native = Native.MakeColor(Native.Class("NSColor"), Native.Sel("colorWithSRGBRed:green:blue:alpha:"),
                color.R / 255d, color.G / 255d, color.B / 255d, color.A / 255d * brush.Opacity);
            Native.Arg(Native.Send(preview, Native.Sel("layer")), Native.Sel("setBackgroundColor:"), Native.Send(native, Native.Sel("CGColor")));
        }
        finally { Native.Pop(pool); }
    }

    private void OwnerDeactivated(object? sender, EventArgs e) => CancelPointer();

    private sealed class NativeSurface(MacMediaPreviewHost host) : NativeControlHost
    {
        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent) => host.CreateSurface();
        protected override void DestroyNativeControlCore(IPlatformHandle control) => host.Release();
    }
    // Reuse tiny vector layers; never capture or decode a video frame to draw
    // hold feedback. Avalonia overlays cannot paint over a NativeControlHost.
    public void ShowHoldIndicator(Point position, double progress, Color color)
    {
        if (preview == IntPtr.Zero) return;
        const double size = ReadingHoldIndicator.DisplaySize;
        const double scale = size / ReadingHoldIndicator.DesignSize;
        var transaction = Native.Class("CATransaction");
        Native.Send(transaction, Native.Sel("begin"));
        Native.SetInteger(transaction, Native.Sel("setDisableActions:"), 1);
        try
        {
            if (holdLayer == IntPtr.Zero)
            {
                holdLayer = Native.Send(Native.Send(Native.Class("CALayer"), Native.Sel("alloc")), Native.Sel("init"));
                Native.SetDouble(holdLayer, Native.Sel("setZPosition:"), 1);
                var path = Native.CGPathCreateMutable();
                try
                {
                    Native.CGPathAddArc(path, IntPtr.Zero, size / 2, size / 2, ReadingHoldIndicator.Radius * scale,
                        Math.PI / 2, Math.PI / 2 - Math.Tau, true);
                    IntPtr Stroke(Color stroke, double width)
                    {
                        var layer = Native.Send(Native.Class("CAShapeLayer"), Native.Sel("layer"));
                        Native.SetRect(layer, Native.Sel("setFrame:"), new NativeRect { Width = size, Height = size });
                        Native.SetDouble(layer, Native.Sel("setContentsScale:"), owner.RenderScaling);
                        Native.Arg(layer, Native.Sel("setPath:"), path);
                        Native.Arg(layer, Native.Sel("setFillColor:"), IntPtr.Zero);
                        SetHoldStrokeColor(layer, stroke);
                        Native.SetDouble(layer, Native.Sel("setLineWidth:"), width * scale);
                        Native.Arg(holdLayer, Native.Sel("addSublayer:"), layer);
                        return layer;
                    }
                    Stroke(ReadingHoldIndicator.OutlineColor, ReadingHoldIndicator.OutlineWidth);
                    holdTrack = Stroke(color, ReadingHoldIndicator.TrackWidth);
                    holdTrackColor = color;
                    holdOutline = Stroke(ReadingHoldIndicator.ProgressOutlineColor, ReadingHoldIndicator.ProgressOutlineWidth);
                    holdProgress = Stroke(ReadingHoldIndicator.ProgressColor, ReadingHoldIndicator.ProgressWidth);
                }
                finally { Native.CGPathRelease(path); }
                Native.Arg(Native.Send(preview, Native.Sel("layer")), Native.Sel("addSublayer:"), holdLayer);
            }
            if (holdTrackColor != color)
            {
                SetHoldStrokeColor(holdTrack, color);
                holdTrackColor = color;
            }
            var bounds = Native.Rect(preview, Native.Sel("bounds"));
            Native.SetRect(holdLayer, Native.Sel("setFrame:"), new NativeRect { X = position.X, Y = bounds.Height - position.Y - size, Width = size, Height = size });
            Native.SetDouble(holdOutline, Native.Sel("setStrokeEnd:"), Math.Clamp(progress, 0, 1));
            Native.SetDouble(holdProgress, Native.Sel("setStrokeEnd:"), Math.Clamp(progress, 0, 1));
            Native.SetInteger(holdLayer, Native.Sel("setHidden:"), 0);
        }
        finally { Native.Send(transaction, Native.Sel("commit")); }
    }
    private static void SetHoldStrokeColor(IntPtr layer, Color color)
    {
        var nativeColor = Native.CGColorCreateGenericRGB(color.R / 255d, color.G / 255d, color.B / 255d, color.A / 255d);
        Native.Arg(layer, Native.Sel("setStrokeColor:"), nativeColor);
        Native.CGColorRelease(nativeColor);
    }
    public void HideHoldIndicator()
    {
        if (holdLayer == IntPtr.Zero) return;
        var transaction = Native.Class("CATransaction");
        Native.Send(transaction, Native.Sel("begin"));
        Native.SetInteger(transaction, Native.Sel("setDisableActions:"), 1);
        try { Native.SetInteger(holdLayer, Native.Sel("setHidden:"), 1); }
        finally { Native.Send(transaction, Native.Sel("commit")); }
    }
    private IntPtr Handle(IntPtr e)
    {
        var type = Native.Integer(e, Native.Sel("type"));
        // A native body click never reaches Avalonia's popup light-dismiss
        // layer. Close the menu here and consume the entire dismissal click.
        // Events in the popup's own NSWindow still reach its menu items.
        if (type is 2 or 4 && dismissButton == (type == 2 ? MouseButton.Left : MouseButton.Right))
        { dismissButton = MouseButton.None; return IntPtr.Zero; }
        if (dismissButton != MouseButton.None && type == (dismissButton == MouseButton.Left ? 6 : 7)) return IntPtr.Zero;
        if (type is 1 or 3 && Native.Send(e, Native.Sel("window")) == window && dismissContextMenu())
        {
            CancelPointer(); dismissButton = type == 1 ? MouseButton.Left : MouseButton.Right;
            return IntPtr.Zero;
        }
        if (!canHandleInput())
        {
            // The release that finishes opening a hold menu belongs to the
            // gesture; subsequent events belong to the menu, not the reader.
            if (pointerButton != MouseButton.None && Native.Integer(e, Native.Sel("type")) is 2 or 4)
            { CancelPointer(); return IntPtr.Zero; }
            return e;
        }
        if (Native.Integer(e, Native.Sel("type")) != 10) return HandlePointer(e);
        if (preview == IntPtr.Zero || Native.Send(e, Native.Sel("window")) != window) return e;
        var responder = Native.Send(window, Native.Sel("firstResponder"));
        var nativeFocus = Native.Bool(responder, Native.Sel("respondsToSelector:"), Native.Sel("isDescendantOf:"))
            && Native.Bool(responder, Native.Sel("isDescendantOf:"), preview);
        if (Transport.IsKeyboardFocusWithin || Transport.OwnsPopupInput(owner.FocusManager?.GetFocusedElement())) return e;
        if (!nativeFocus && owner.FocusManager?.GetFocusedElement() is TextBox) return e;
        var key = Native.KeyCode(e, Native.Sel("keyCode"));
        var modifiers = Native.Integer(e, Native.Sel("modifierFlags")) & 0x1e0000;
        if (key == 49 && modifiers == 0)
        {
            if (!Native.Bool(e, Native.Sel("isARepeat"))) TogglePlayback();
            return IntPtr.Zero;
        }
        Key? command = key switch { 123 => Key.Left, 124 => Key.Right, 115 => Key.Home, 119 => Key.End, 53 => Key.Escape, 51 => Key.Back, 103 => Key.F11, _ => null };
        if (key is 125 or 126) return IntPtr.Zero;
        if (command is null) return e;
        if (modifiers == 0) Dispatcher.UIThread.Post(() => navigate(command.Value));
        return IntPtr.Zero;
    }
    private void CancelPointer()
    {
        if (pointerButton == MouseButton.None) return;
        var button = pointerButton; pointerButton = MouseButton.None;
        pointer(ReadingPointerPhase.Canceled, default, button);
    }
    private IntPtr HandlePointer(IntPtr e)
    {
        var type = Native.Integer(e, Native.Sel("type"));
        if (preview == IntPtr.Zero) return e;
        if (Native.Send(e, Native.Sel("window")) != window)
        {
            // Hover/tracking events without a window don't end a held button.
            if (type is 1 or 2 or 3 or 4) CancelPointer();
            return e;
        }
        var location = Native.PointValue(e, Native.Sel("locationInWindow"));
        var local = Native.ConvertPoint(preview, Native.Sel("convertPoint:fromView:"), location, IntPtr.Zero);
        var bounds = Native.Rect(preview, Native.Sel("bounds"));
        var point = new Point(local.X, bounds.Height - local.Y);
        if (type is 1 or 3)
        {
            CancelPointer();
            if ((Native.Integer(e, Native.Sel("modifierFlags")) & 0x1e0000) != 0) return e;
            var parentPoint = Native.ConvertPoint(Native.Send(preview, Native.Sel("superview")), Native.Sel("convertPoint:fromView:"), location, IntPtr.Zero);
            var hit = Native.HitTest(preview, Native.Sel("hitTest:"), parentPoint);
            if (hit != preview) return e;
            if (Transport.DismissPopups())
            {
                dismissButton = type == 1 ? MouseButton.Left : MouseButton.Right;
                return IntPtr.Zero;
            }
            pointerButton = type == 1 ? MouseButton.Left : MouseButton.Right;
            pointer(ReadingPointerPhase.Pressed, point, pointerButton);
            return IntPtr.Zero;
        }
        if (pointerButton == MouseButton.None) return e;
        if (type is 2 or 4)
        {
            if (pointerButton != (type == 2 ? MouseButton.Left : MouseButton.Right)) return e;
            var button = pointerButton; pointerButton = MouseButton.None;
            pointer(ReadingPointerPhase.Released, point, button);
            return IntPtr.Zero;
        }
        if (type is 5 or 6 or 7)
        {
            if (local.X < 0 || local.X > bounds.Width || local.Y < 0 || local.Y > bounds.Height)
                CancelPointer();
            else pointer(ReadingPointerPhase.Moved, point, pointerButton);
            return type == 5 ? e : IntPtr.Zero;
        }
        return e;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public double X, Y, Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public double X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeSize { public double Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct MediaTime { public long Value; public int Scale; public uint Flags; public long Epoch; }
    private static class Native
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private static readonly IntPtr library = NativeLibrary.Load("/System/Library/Frameworks/AVFoundation.framework/AVFoundation");
        public static readonly IntPtr ResizeVideoGravity = Marshal.ReadIntPtr(NativeLibrary.GetExport(library, "AVLayerVideoGravityResize"));
        private static readonly EventHandler callback = (_, e) =>
        {
            try { return Active?.Handle(e) ?? e; }
            catch (Exception error) { System.Diagnostics.Trace.WriteLine(error); return IntPtr.Zero; }
        };
        public static MacMediaPreviewHost? Active;
        public static readonly IntPtr EventBlock = CreateBlock();
        private static readonly SurfaceHitTest surfaceHitTest = (self, _, point) =>
        {
            try
            {
                var local = ConvertPoint(self, Sel("convertPoint:fromView:"), point, Send(self, Sel("superview")));
                var bounds = Rect(self, Sel("bounds"));
                return local.X >= 0 && local.X < bounds.Width && local.Y >= 0 && local.Y < bounds.Height ? self : IntPtr.Zero;
            }
            catch { return IntPtr.Zero; }
        };
        private static readonly SurfaceAcceptsFocus acceptsFocus = (_, _) => true;
        public static readonly IntPtr SurfaceClass = RegisterSurface();
        public static void EnsureLoaded() => _ = library;
        private static readonly Lazy<IntPtr> audioPlayerView = new(() => NativeLibrary.Load("/System/Library/Frameworks/AVKit.framework/AVKit"));
        public static void EnsureAudioPlayerViewLoaded() => _ = audioPlayerView.Value;
        private static readonly IntPtr quartz = NativeLibrary.Load("/System/Library/Frameworks/QuartzCore.framework/QuartzCore");
        private static IntPtr RegisterSurface()
        {
            var type = Allocate(Class("NSView"), "LazyCatMediaReadingSurface", 0);
            if (type == IntPtr.Zero || !AddMethod(type, Sel("hitTest:"), Marshal.GetFunctionPointerForDelegate(surfaceHitTest), "@@:{CGPoint=dd}")
                || !AddMethod(type, Sel("acceptsFirstResponder"), Marshal.GetFunctionPointerForDelegate(acceptsFocus), "B@:"))
                throw new InvalidOperationException("无法创建媒体阅读交互层。");
            Register(type); return type;
        }
        public static NativeRect Rect(IntPtr target, IntPtr selector)
        {
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64) return GetRect(target, selector);
            GetRectStret(out var rect, target, selector); return rect;
        }
        public static MediaTime Time(IntPtr target, IntPtr selector)
        {
            if (target == IntPtr.Zero) return default;
            if (RuntimeInformation.ProcessArchitecture != Architecture.X64) return GetTime(target, selector);
            GetTimeStret(out var time, target, selector); return time;
        }
        private static IntPtr CreateBlock()
        {
            var descriptor = Marshal.AllocHGlobal(IntPtr.Size * 2);
            Marshal.WriteIntPtr(descriptor, IntPtr.Zero); Marshal.WriteIntPtr(descriptor, IntPtr.Size, (IntPtr)32);
            var literal = Marshal.AllocHGlobal(32);
            Marshal.WriteIntPtr(literal, NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/system/libsystem_blocks.dylib"), "_NSConcreteGlobalBlock"));
            Marshal.WriteInt32(literal, 8, 1 << 28); Marshal.WriteInt32(literal, 12, 0);
            Marshal.WriteIntPtr(literal, 16, Marshal.GetFunctionPointerForDelegate(callback)); Marshal.WriteIntPtr(literal, 24, descriptor);
            return literal; // Process-lifetime global block; no captured managed handle.
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr EventHandler(IntPtr block, IntPtr e);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr SurfaceHitTest(IntPtr self, IntPtr selector, NativePoint point);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)] private delegate bool SurfaceAcceptsFocus(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_allocateClassPair")] private static extern IntPtr Allocate(IntPtr parent, string name, nuint extra);
        [DllImport(ObjC, EntryPoint = "objc_registerClassPair")] private static extern void Register(IntPtr type);
        [DllImport(ObjC, EntryPoint = "class_addMethod")]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool AddMethod(IntPtr type, IntPtr selector, IntPtr method, string signature);
        [DllImport(ObjC, EntryPoint = "objc_getClass")] public static extern IntPtr Class(string value);
        [DllImport(ObjC, EntryPoint = "sel_registerName")] public static extern IntPtr Sel(string value);
        [DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPush")] public static extern IntPtr Pool();
        [DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPop")] public static extern void Pop(IntPtr value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern nint Integer(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Arg(IntPtr self, IntPtr selector, IntPtr arg);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Text(IntPtr self, IntPtr selector, string text);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern void SetInteger(IntPtr self, IntPtr selector, nint value);
        private const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        [DllImport(Graphics)] public static extern IntPtr CGPathCreateMutable();
        [DllImport(Graphics)] public static extern void CGPathAddArc(IntPtr path, IntPtr transform, double x, double y, double radius, double start, double end, [MarshalAs(UnmanagedType.I1)] bool clockwise);
        [DllImport(Graphics)] public static extern void CGPathRelease(IntPtr path);
        [DllImport(Graphics)] public static extern IntPtr CGColorCreateGenericRGB(double r, double g, double b, double a);
        [DllImport(Graphics)] public static extern void CGColorRelease(IntPtr color);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern void SetDouble(IntPtr self, IntPtr selector, double value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr MakeColor(IntPtr self, IntPtr selector, double red, double green, double blue, double alpha);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern NativeSize GetSize(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern void SetRect(IntPtr self, IntPtr selector, NativeRect value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Init(IntPtr self, IntPtr selector, NativeRect frame);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr AddMonitor(IntPtr self, IntPtr selector, nuint mask, IntPtr handler);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern float Float(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern void SetFloat(IntPtr self, IntPtr selector, float value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        [return: MarshalAs(UnmanagedType.I1)] public static extern bool Bool(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        [return: MarshalAs(UnmanagedType.I1)] public static extern bool Bool(IntPtr self, IntPtr selector, IntPtr argument);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern ushort KeyCode(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern MediaTime GetTime(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")] private static extern void GetTimeStret(out MediaTime time, IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern void Seek(IntPtr self, IntPtr selector, MediaTime time, MediaTime before, MediaTime after);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern NativeRect GetRect(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")] private static extern void GetRectStret(out NativeRect rect, IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern NativePoint PointValue(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern NativePoint ConvertPoint(IntPtr self, IntPtr selector, NativePoint point, IntPtr view);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr HitTest(IntPtr self, IntPtr selector, NativePoint point);
    }
}
