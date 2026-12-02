using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using LazyCat;
using LazyCat.Core;
using LazyCat.Controls;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class VideoProbeApp : App
    {
        public static string Fixture = "";
        protected override MainWindow CreateMainWindow() => new(new RecentFilesStore(Path.Combine(Fixture, "recent.json")), locationProvider: () => []);
        public override void OnFrameworkInitializationCompleted()
        {
            base.OnFrameworkInitializationCompleted();
            var desktop = (Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = (MainWindow)desktop.MainWindow!;
            window.Opened += async (_, _) =>
            {
                try { await Task.Delay(300); window.Activate(); await CheckVideoReader(window, Fixture); desktop.Shutdown(0); }
                catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); }
            };
        }
    }
    private static async Task CheckVideoReader(MainWindow window, string fixture)
    {
        WritePropertyFixtures(fixture);
        var folder = Directory.CreateDirectory(Path.Combine(fixture, "media")).FullName;
        File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(folder, "01.bmp"));
        File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(folder, "04.bmp"));
        using (var pixels = new SkiaSharp.SKBitmap(120, 80))
        {
            pixels.Erase(SkiaSharp.SKColors.Blue);
            using var jpeg = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            foreach (var name in new[] { "02.mov", "03.mov" })
                File.WriteAllBytes(Path.Combine(folder, name), MakeThumbnailMovie(jpeg.ToArray(), 60000));
        }
        File.WriteAllText(Path.Combine(folder, "05.mp4"), "not a video");
        if (Environment.GetEnvironmentVariable("BOOK_VIDEO_FIXTURE") is { } motion)
            foreach (var name in new[] { "02.mov", "03.mov" }) File.Copy(motion, Path.Combine(folder, name), true);
        var valid = ContentLocation.Local(Path.Combine(folder, "02.mov"));
        var invalid = ContentLocation.Local(Path.Combine(folder, "05.mp4"));
        Check(await MacMediaSupport.ReadAsync(valid, default), "A local QuickTime file has a playable video track");
        Check(!await MacMediaSupport.ReadAsync(invalid, default), "A corrupt file extension cannot enable playback");
        Check(!await MacMediaSupport.ReadAsync(ContentLocation.Local(Path.Combine(folder, "01.bmp")), default)
            && !await MacMediaSupport.ReadAsync(ContentLocation.Local(Path.Combine(folder, "missing.mp4")), default),
            "Images and missing files never enable the video reader");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { await MacMediaSupport.ReadAsync(valid, cancelled.Token); Check(false, "Canceled capability request is rejected"); }
            catch (OperationCanceledException) { Check(true, "Canceled capability request is rejected"); }
        }
        var imageDecoder = new ImagePageDecoder(new ContentSources());
        Check(!imageDecoder.CanPrefetch(valid) && !imageDecoder.CanPrefetch(new ContentLocation(Path.Combine(fixture, "book.zip"), "movie.mov")),
            "Local and virtual video entries never start image prefetch decoders");
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Field(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] arguments) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, arguments);
        MacMediaPreviewHost? Host() => (MacMediaPreviewHost?)Field("mediaPreview");
        var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null, [typeof(string), typeof(string)], null)!;
        await (Task)open.Invoke(window, [folder, null])!;
        await Task.Delay(1800);
        var entries = (List<FileEntry>)Field("currentEntries")!;
        Check(entries.Single(item => item.Name == "02.mov").ShowMediaIndicator && !entries.Single(item => item.Name == "05.mp4").ShowMediaIndicator,
            "Visible grid indicators reflect capability without playing thumbnails");
        Check(entries.Single(item => item.Name == "05.mp4").Thumbnail is null, "Unsupported videos retain type icons");
        var grid = window.FindControl<FileGrid>("FileList")!;
        grid.Select(entries.Single(item => item.Name == "02.mov"));
        grid.Focus();
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Space, Source = grid });
        Check(Field("quickLook") is MacQuickLookPreview { IsVisible: true }, "Grid space retains the separate native Quick Look preview");
        var surface = typeof(MacMediaPreviewHost).GetField("nativeView", flags)!;
        Size SurfaceSize(MacMediaPreviewHost preview) => ((Control)surface.GetValue(preview)!).Bounds.Size;
        Size? firstSurface = null;
        bool hiddenOnFirstLayout = false;
        Rect? firstVisibleFrame = null;
        void CaptureStartupLayout(object? sender, EventArgs args)
        {
            if (Host() is not { IsCreated: true } preview) return;
            var size = SurfaceSize(preview);
            if (firstSurface is null && size.Width > 0 && size.Height > 0)
            {
                firstSurface = size;
                hiddenOnFirstLayout = VideoNative.VideoLayerHidden(preview);
            }
            if (VideoNative.VideoLayerHidden(preview) || VideoNative.SurfaceHidden(preview)) return;
            var frame = VideoNative.MediaFrame(preview);
            if (frame.Width > 0 && frame.Height > 0) firstVisibleFrame ??= frame;
        }
        window.LayoutUpdated += CaptureStartupLayout;
        await (Task)Call("OpenSelectedEntry")!;
        await WaitVideo(() => Host()?.IsCreated == true);
        var host = Host()!;
        var player = VideoNative.Player(host);
        var nativeWindow = window.TryGetPlatformHandle()!.Handle;
        var reading = (ReadingSession)Field("reading")!;
        Check(host.IsCreated && VideoNative.View(host) != IntPtr.Zero, "Opening a video embeds the native playback surface in LazyCat");
        Check(reading.Pages.Select(item => item.Name).SequenceEqual(new[] { "01.bmp", "02.mov", "03.mov", "04.bmp", "05.mp4" }),
            "Images, videos and fallback video items share file ordering");
        await WaitVideo(() => VideoNative.Seconds(player) > .25);
        Check(VideoNative.Rate(player) > 0, "Entering video reading automatically starts native playback");
        await Task.Delay(600);
        window.LayoutUpdated -= CaptureStartupLayout;
        var reader = window.FindControl<Panel>("ReaderArea")!;
        Check(firstSurface == SurfaceSize(host) && reader.Bounds.Height - firstSurface?.Height == MediaTransportBar.TotalHeight,
            "The first video layout reserves the full transport height before the controls appear");
        Check(hiddenOnFirstLayout && firstVisibleFrame == VideoNative.MediaFrame(host),
            "The Mac video stays hidden until its first visible frame has the final size and position");
        var props = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
        Check(props.FindControl<TextBlock>("PropertyHint")!.Text?.Contains("暂不支持") != true,
            "A playing video has no unsupported-format property notice; metadata errors remain separate");
        Check(VideoNative.Route(host, nativeWindow, 49, " ") == IntPtr.Zero, "Video space is consumed without opening Quick Look");
        await Task.Delay(180);
        var pausedAt = VideoNative.Seconds(player);
        await Task.Delay(350);
        Check(VideoNative.Rate(player) == 0 && Math.Abs(VideoNative.Seconds(player) - pausedAt) < .08,
            "Space pauses both native playback and its timeline");
        VideoNative.Route(host, nativeWindow, 49, " ");
        await WaitVideo(() => VideoNative.Seconds(player) > pausedAt + .15);
        Check(VideoNative.Rate(player) > 0, "A second space resumes the same video");
        Check(Field("quickLook") is not MacQuickLookPreview { IsVisible: true }, "Video space never creates a separate Quick Look panel");
        host.TogglePlayback();
        var beforeArrows = VideoNative.Seconds(player);
        Check(VideoNative.Route(host, nativeWindow, 125, "") == IntPtr.Zero && VideoNative.Route(host, nativeWindow, 126, "") == IntPtr.Zero
            && Math.Abs(VideoNative.Seconds(player) - beforeArrows) < .08, "Up and down cannot seek or adjust video controls");
        Call("PageLayoutClick", null, null);
        Call("ReadingDirectionClick", null, null);
        Check(ReferenceEquals(Host(), host) && reading.DoublePage && reading.RightToLeft && reading.Group.Count == 1,
            "Layout and reading-direction changes preserve the player; video remains a single page");
        Call("ReadingDirectionClick", null, null);
        var input = window.FindControl<TextBox>("PageJumpInput")!;
        input.Focus();
        var inputKey = VideoNative.Key(nativeWindow, 123, "");
        Check(VideoNative.RouteEvent(host, inputKey) == inputKey, "Text-input arrows retain normal editing behavior");
        VideoNative.FocusView(nativeWindow, host);
        Check(VideoNative.Route(host, nativeWindow, 124, "") == IntPtr.Zero, "Native player focus still reserves right arrow for next-file navigation");
        await WaitVideo(() => reading.Current?.Name == "03.mov" && Host()?.IsCreated == true && !ReferenceEquals(host, Host()));
        await WaitVideo(() => !host.IsCreated);
        Check(!host.IsCreated && VideoNative.Player(host) == IntPtr.Zero, "Switching videos releases the previous view, player and event monitor");
        host = Host()!;
        await WaitVideo(() => VideoNative.Seconds(VideoNative.Player(host)) > .15);
        Check(VideoNative.Rate(VideoNative.Player(host)) > 0 && reading.Group.Count == 1, "The next video starts automatically without double-page pairing");
        Call("ReadingDirectionClick", null, null);
        VideoNative.Route(host, nativeWindow, 123, "");
        await WaitVideo(() => reading.Current?.Name == "04.bmp" && Host() is null && Field("bitmap") is not null);
        Check(!host.IsCreated, "Right-to-left navigation from video to image restores the normal reader and releases media");
        Call("ReadingDirectionClick", null, null);
        Call("MovePhysical", 1);
        await WaitVideo(() => reading.Current?.Name == "05.mp4" && Host() is null && Field("bitmap") is Avalonia.Media.Imaging.Bitmap bitmap && FilePlaceholderPages.IsPlaceholder(bitmap));
        Check(Host() is null, "Unsupported video reading uses the existing file-icon fallback");
        reading.MoveTo(1); Call("ShowPage");
        await WaitVideo(() => Host()?.IsCreated == true);
        host = Host()!;
        window.Width += 40; await Task.Delay(450);
        Check(ReferenceEquals(Host(), host), "Resizing keeps the same native video and playback position");
        // Input posted by the native monitor must survive the first transition
        // detaching the player, just as image navigation retains every move.
        Call("HandleMediaKey", Avalonia.Input.Key.Right);
        Call("HandleMediaKey", Avalonia.Input.Key.Right);
        Call("HandleMediaKey", Avalonia.Input.Key.Left);
        await WaitVideo(() => reading.Current?.Name == "03.mov" && Host()?.IsCreated == true);
        Check(reading.Current?.Name == "03.mov", "Rapid navigation retains each accepted move across video transitions");
        host = Host()!; player = VideoNative.Player(host);
        await WaitVideo(() => VideoNative.Seconds(player) > .15);
        VideoNative.SeekEnd(player);
        await WaitVideo(() => VideoNative.Seconds(player) > 59.8 && VideoNative.Rate(player) == 0);
        host.TogglePlayback();
        await WaitVideo(() => VideoNative.Seconds(player) < 2 && VideoNative.Rate(player) > 0);
        Check(VideoNative.Seconds(player) < 2, "Space at the end restarts the current video");
        if (Environment.GetEnvironmentVariable("BOOK_VIDEO_MANUAL") is not null)
        { Console.WriteLine("READY FOR NATIVE VIDEO UI CHECK"); await Task.Delay(300000); }
        await (Task)Call("ReturnFromReading")!;
        await WaitVideo(() => !host.IsCreated);
        Check(!host.IsCreated && VideoNative.Player(host) == IntPtr.Zero && grid.IsVisible, "Returning to grid closes video playback and restores preview mode");
        // The same path must be re-probed after its source changes.
        File.WriteAllText(valid.FilePath, "replaced with invalid media");
        Check(!await MacMediaSupport.ReadAsync(valid, default), "Replacing a video invalidates cached playback capability");
        reading.MoveTo(2); Call("ShowPage");
        await WaitVideo(() => Host()?.IsCreated == true);
        host = Host()!;
        window.Close();
        await WaitVideo(() => !host.IsCreated);
        Check(VideoNative.Player(host) == IntPtr.Zero && VideoNative.Monitor(host) == IntPtr.Zero,
            "Closing Book during video playback releases the player and native event monitor");
    }
    private static async Task WaitVideo(Func<bool> ready)
    {
        var end = DateTime.UtcNow.AddSeconds(12);
        while (!ready() && DateTime.UtcNow < end) await Task.Delay(50);
        if (!ready()) throw new InvalidOperationException("Video condition timed out.");
    }
    private static class VideoNative
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        [StructLayout(LayoutKind.Sequential)] private struct Point { public double X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct Frame { public double X, Y, Width, Height; }
        [StructLayout(LayoutKind.Sequential)] private struct Time { public long Value; public int Scale; public uint Flags; public long Epoch; }
        public static IntPtr Player(MacMediaPreviewHost host) => Handle(host, "player");
        public static IntPtr Monitor(MacMediaPreviewHost host) => Handle(host, "monitor");
        public static IntPtr View(MacMediaPreviewHost host) => Handle(host, "preview");
        public static bool SurfaceHidden(MacMediaPreviewHost host) => Bool(View(host), Sel("isHidden"));
        public static bool SurfaceClips(MacMediaPreviewHost host) => Bool(Send(View(host), Sel("layer")), Sel("masksToBounds"));
        public static bool HasDefaultAudioGraphic(MacMediaPreviewHost host)
        {
            var view = Handle(host, "defaultAudioView");
            return view != IntPtr.Zero && Send(view, Sel("superview")) == View(host) && !Bool(view, Sel("isHidden"))
                && Send(view, Sel("player")) == Player(host) && Send(view, Sel("controlsStyle")) == IntPtr.Zero;
        }
        public static Avalonia.Rect ViewBounds(MacMediaPreviewHost host) => ReadRect(View(host), "bounds");
        public static bool HasArtwork(MacMediaPreviewHost host) => Send(Handle(host, "mediaLayer"), Sel("contents")) != IntPtr.Zero;
        public static bool VideoLayerHidden(MacMediaPreviewHost host) => Bool(Handle(host, "mediaLayer"), Sel("isHidden"));
        public static bool VideoFrameReady(MacMediaPreviewHost host) => Bool(Handle(host, "mediaLayer"), Sel("isReadyForDisplay"));
        public static Avalonia.Rect MediaFrame(MacMediaPreviewHost host, string property = "frame") =>
            ReadRect(Handle(host, "mediaLayer"), property);
        private static Avalonia.Rect ReadRect(IntPtr target, string property)
        {
            Frame frame;
            if (RuntimeInformation.ProcessArchitecture == Architecture.X64) FrameStret(out frame, target, Sel(property));
            else frame = GetFrame(target, Sel(property));
            return new(frame.X, frame.Y, frame.Width, frame.Height);
        }
        public static bool BackgroundMatches(MacMediaPreviewHost host, Avalonia.Media.Color expected)
        {
            var color = Send(Send(View(host), Sel("layer")), Sel("backgroundColor"));
            if (color == IntPtr.Zero || CGColorGetNumberOfComponents(color) != 4) return false;
            var components = new double[4];
            Marshal.Copy(CGColorGetComponents(color), components, 0, components.Length);
            return components.Zip(new[] { expected.R, expected.G, expected.B, expected.A })
                .All(channel => Math.Abs(channel.First * 255 - channel.Second) < 1);
        }
        private static IntPtr Handle(MacMediaPreviewHost host, string name) => (IntPtr)typeof(MacMediaPreviewHost).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(host)!;
        public static float Rate(IntPtr player) => Float(player, Sel("rate"));
        public static float Volume(IntPtr player) => Float(player, Sel("volume"));
        public static void SeekEnd(IntPtr player) => Seek(player, Sel("seekToTime:toleranceBefore:toleranceAfter:"),
            new Time { Value = 59900, Scale = 1000, Flags = 1 }, new Time { Scale = 1, Flags = 1 }, new Time { Scale = 1, Flags = 1 });
        public static double Seconds(IntPtr player)
        {
            Time time;
            if (RuntimeInformation.ProcessArchitecture == Architecture.X64) TimeStret(out time, player, Sel("currentTime"));
            else time = GetTime(player, Sel("currentTime"));
            return time.Scale > 0 ? time.Value / (double)time.Scale : 0;
        }
        public static IntPtr Route(MacMediaPreviewHost host, IntPtr window, ushort key, string characters) => RouteEvent(host, Key(window, key, characters));
        public static IntPtr RouteEvent(MacMediaPreviewHost host, IntPtr e) => (IntPtr)typeof(MacMediaPreviewHost).GetMethod("Handle", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(host, [e])!;
        public static void FocusView(IntPtr window, MacMediaPreviewHost host) => Arg(window, Sel("makeFirstResponder:"), View(host));
        public static IntPtr Key(IntPtr window, ushort code, string characters)
        {
            var text = Text(Class("NSString"), Sel("stringWithUTF8String:"), characters);
            return KeyEvent(Class("NSEvent"), Sel("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"),
                10, default, 0, 0, Send(window, Sel("windowNumber")), IntPtr.Zero, text, text, 0, code);
        }
        [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern IntPtr Class(string name);
        [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern IntPtr Sel(string value);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")]
        [return: MarshalAs(UnmanagedType.I1)] private static extern bool Bool(IntPtr self, IntPtr selector);
        private const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        [DllImport(Graphics)] private static extern nuint CGColorGetNumberOfComponents(IntPtr color);
        [DllImport(Graphics)] private static extern IntPtr CGColorGetComponents(IntPtr color);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Arg(IntPtr self, IntPtr selector, IntPtr argument);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Text(IntPtr self, IntPtr selector, string text);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern float Float(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern Time GetTime(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void Seek(IntPtr self, IntPtr selector, Time time, Time before, Time after);
        [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")] private static extern void TimeStret(out Time value, IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern Frame GetFrame(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")] private static extern void FrameStret(out Frame frame, IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr KeyEvent(IntPtr self, IntPtr selector, nuint type, Point point, nuint flags, double timestamp, nint window, IntPtr context, IntPtr characters, IntPtr plain, byte repeat, ushort code);
    }
}
