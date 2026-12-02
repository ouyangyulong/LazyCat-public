using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class MediaProbeApp : App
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
                try { await Task.Delay(300); window.Activate(); await CheckMediaReader(window, Fixture); desktop.Shutdown(0); }
                catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); }
            };
        }
    }
    private static async Task CheckMediaReader(MainWindow window, string fixture)
    {
        WritePropertyFixtures(fixture);
        var folder = Directory.CreateDirectory(Path.Combine(fixture, "media")).FullName;
        foreach (var name in new[] { "01.bmp", "04.bmp" }) File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(folder, name));
        using (var pixels = new SkiaSharp.SKBitmap(120, 80))
        {
            pixels.Erase(SkiaSharp.SKColors.Blue);
            using var jpeg = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            File.WriteAllBytes(Path.Combine(folder, "02.mov"), MakeThumbnailMovie(jpeg.ToArray(), 60000));
        }
        var audio = Path.Combine(folder, "03.wav");
        using (var writer = new BinaryWriter(File.Create(audio)))
        {
            const int bytes = 8000 * 2 * 60;
            writer.Write("RIFF"u8); writer.Write(bytes + 36); writer.Write("WAVEfmt "u8); writer.Write(16);
            writer.Write((ushort)1); writer.Write((ushort)1); writer.Write(8000); writer.Write(16000);
            writer.Write((ushort)2); writer.Write((ushort)16); writer.Write("data"u8); writer.Write(bytes); writer.Write(new byte[bytes]);
        }
        var plainAudio = Path.Combine(Directory.CreateDirectory(Path.Combine(fixture, "untagged")).FullName, "audio.wav");
        File.Copy(audio, plainAudio);
        WriteFixtureAudioArtwork(audio);
        File.WriteAllText(Path.Combine(folder, "05.mp3"), "invalid audio");
        Check(await MacMediaSupport.ReadAsync(ContentLocation.Local(audio), default), "System capability accepts an audio-only WAV track");
        Check(!await MacMediaSupport.ReadAsync(ContentLocation.Local(Path.Combine(folder, "05.mp3")), default), "Corrupt audio remains unsupported despite its extension");
        Check(!new ImagePageDecoder(new ContentSources()).CanPrefetch(ContentLocation.Local(audio)), "Music never starts image prefetch decoding");
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Field(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] arguments) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, arguments);
        MacMediaPreviewHost? Host() => (MacMediaPreviewHost?)Field("mediaPreview");
        var provisional = new MacMediaPreviewHost(window, Path.Combine(folder, "02.mov"), true, _ => { }, (_, _, _) => { },
            () => true, () => false, 1, _ => { });
        typeof(MacMediaPreviewHost).GetMethod("CreateSurface", flags)!.Invoke(provisional, null);
        try
        {
            Check(VideoNative.SurfaceHidden(provisional) && VideoNative.ViewBounds(provisional).Size == default,
                "The native video surface is empty and hidden before reading-area layout");
            Check(VideoNative.SurfaceClips(provisional), "The native surface clips its picture to the arranged reading area");
        }
        finally { typeof(MacMediaPreviewHost).GetMethod("Release", flags)!.Invoke(provisional, null); }

        await (Task)Call("OpenFilePath", plainAudio)!;
        await WaitVideo(() => Host() is { } audioHost && VideoNative.HasDefaultAudioGraphic(audioHost));
        var untagged = Host()!;
        Check(!VideoNative.HasArtwork(untagged), "Untagged music uses the same AVKit audio graphic and active player without a second transport");
        await (Task)Call("ReturnFromReading")!;
        await WaitVideo(() => !untagged.IsCreated);
        Check(!VideoNative.HasDefaultAudioGraphic(untagged), "Closing the track releases the native default audio view");
        var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null, [typeof(string), typeof(string)], null)!;
        await (Task)open.Invoke(window, [folder, null])!;
        var entries = (List<FileEntry>)Field("currentEntries")!;
        await WaitVideo(() => entries.Single(e => e.Name == "03.wav").ShowMediaIndicator);
        Check(entries.Single(e => e.Name == "03.wav").ShowMediaIndicator && !entries.Single(e => e.Name == "05.mp3").ShowMediaIndicator,
            "Music grid hints reflect actual system support");
        var grid = window.FindControl<FileGrid>("FileList")!;
        await Task.Delay(500);
        using (var screenshot = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)grid.Bounds.Width, (int)grid.Bounds.Height)))
        { screenshot.Render(grid); screenshot.Save(Path.Combine(fixture, "media-grid.png")); }
        grid.Select(entries.Single(e => e.Name == "03.wav")); grid.Focus();
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Space, Source = grid });
        await WaitVideo(()=>Field("quickLook") is MacQuickLookPreview {IsVisible:true});
        Check(Field("quickLook") is MacQuickLookPreview { IsVisible: true }, "Grid space previews music with Quick Look");
        await (Task)Call("OpenSelectedEntry")!;
        await WaitVideo(() => Host()?.IsCreated == true);
        var reading = (ReadingSession)Field("reading")!;
        var nativeWindow = window.TryGetPlatformHandle()!.Handle;
        Check(reading.Pages.Select(e => e.Name).SequenceEqual(new[] { "01.bmp", "02.mov", "03.wav", "04.bmp", "05.mp3" }),
            "Images, video, music and unsupported media share sorted file navigation");
        var host = Host()!;
        await WaitVideo(() => VideoNative.Seconds(VideoNative.Player(host)) > .15);
        Check(VideoNative.Rate(VideoNative.Player(host)) > 0 && window.FindControl<TextBlock>("StatusText")!.Text == "音乐播放",
            "Opening music automatically plays it in the existing reader");
        await WaitVideo(() => VideoNative.HasArtwork(host));
        Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("mac-audio-artwork-display") == 32 * 24 * 4,
            "Playing music displays the embedded album cover and owns its native pixels");
        var artworkFrame = VideoNative.MediaFrame(host);
        Check(artworkFrame.Width * window.RenderScaling == 32 && artworkFrame.Height * window.RenderScaling == 24,
            "A small album cover displays at its original device-pixel size without enlargement");
        Check(!VideoNative.HasDefaultAudioGraphic(host), "A track with artwork shows its own cover instead of creating a fallback view");
        var fitted = MediaViewport.FitPixels(new Size(320, 240), new PixelSize(240, 120), enlarge: false);
        Check(fitted == new PixelRect(40, 0, 160, 120), "An oversized album cover scales down proportionally and stays centered");
        VideoNative.Route(host, nativeWindow, 49, " "); await Task.Delay(200);
        Check(VideoNative.Rate(VideoNative.Player(host)) == 0, "Space pauses music without opening another preview window");
        VideoNative.Route(host, nativeWindow, 49, " ");
        Check(VideoNative.Rate(VideoNative.Player(host)) > 0, "Space resumes music");
        // A short right click selects the preceding file, using the real native
        // surface hit test rather than calling MovePhysical directly.
        await MediaMouse.Click(host, nativeWindow, right: true);
        await WaitVideo(() => reading.Current?.Name == "02.mov" && Host()?.IsCreated == true && !ReferenceEquals(host, Host()));
        Check(VideoNative.Player(host) == IntPtr.Zero && !VideoNative.HasArtwork(host)
            && ResourceBudget.Shared.Snapshot().GetValueOrDefault("mac-audio-artwork-display") == 0,
            "Short right click moves to video and releases the old audio and cover");
        host = Host()!;
        await WaitVideo(() => VideoNative.Seconds(VideoNative.Player(host)) > .15);
        T Transport<T>(string name) where T : Control => (T)typeof(MediaTransportBar).GetField(name, flags)!.GetValue(host.Transport)!;
        var bar = Transport<Border>("bar");
        var title = Transport<Border>("title");
        await WaitVideo(() => bar.IsEffectivelyVisible && title.Bounds.Width > 0 && !VideoNative.SurfaceHidden(host));
        var nativeSurface = (Control)typeof(MacMediaPreviewHost).GetField("nativeView", flags)!.GetValue(host)!;
        var navigation = window.FindControl<Grid>("NavigationBar")!;
        Check(nativeSurface.PointToScreen(default).Y >= navigation.PointToScreen(new Point(0, navigation.Bounds.Height)).Y
            && VideoNative.ViewBounds(host).Size == nativeSurface.Bounds.Size,
            "The native view is revealed at the layout size below the navigation bar");
        string? alignmentFailure = null;
        bool EdgesAligned()
        {
            var frame = VideoNative.MediaFrame(host);
            var picture = VideoNative.MediaFrame(host, "videoRect");
            var firstPixel = (frame.X + picture.X) * window.RenderScaling;
            var lastPixel = (frame.X + picture.Right) * window.RenderScaling;
            // The layout scale and the screen-coordinate mapping can differ
            // when the window moves between displays with different densities.
            var left = nativeSurface.PointToScreen(new Point(frame.X + picture.X, 0)).X;
            var right = nativeSurface.PointToScreen(new Point(frame.X + picture.Right, 0)).X;
            var aligned = picture.Width > 0 && Math.Abs(firstPixel - Math.Round(firstPixel)) < .001
                && Math.Abs(lastPixel - Math.Round(lastPixel)) < .001
                && new[] { title, bar }.All(row => row.PointToScreen(default).X == left
                && row.PointToScreen(new Point(row.Bounds.Width, 0)).X == right);
            alignmentFailure = aligned ? null : $"surface={nativeSurface.Bounds}; video={frame}; picture={picture}; expected={left}..{right}; "
                + $"title={title.PointToScreen(default).X}..{title.PointToScreen(new Point(title.Bounds.Width, 0)).X}; "
                + $"bar={bar.PointToScreen(default).X}..{bar.PointToScreen(new Point(bar.Bounds.Width, 0)).X}";
            return aligned;
        }
        Check(title.Bounds.Width == bar.Bounds.Width && title.Bounds.Height == 24 && bar.Bounds.Height == 36
            && host.Transport.TranslatePoint(default, host) is { Y: > 0 }, "Mac uses the shared 24/36 point transport below the video");
        try { await WaitVideo(EdgesAligned); }
        catch (InvalidOperationException failure)
        { throw new InvalidOperationException($"Initial video edges did not align. {alignmentFailure}", failure); }
        Check(true, "Native video and both transport rows share the same left and right device pixels");
        var size = window.ClientSize;
        var initialBarWidth = bar.Bounds.Width;
        // A small window can already be at its configured minimum. Enlarge the
        // height first so this fixture fits to width on both sides of the resize.
        window.Width = Math.Max(size.Width, window.MinWidth) + 101;
        window.Height = Math.Max(size.Height + 1, (nativeSurface.Bounds.Width + 101) * 2 / 3 + 200);
        await WaitVideo(() => window.ClientSize.Width > size.Width && bar.Bounds.Width > initialBarWidth && EdgesAligned());
        var normalBarWidth = bar.Bounds.Width;
        window.Width = window.MinWidth + 1;
        try { await WaitVideo(() => EdgesAligned() && bar.Bounds.Width < normalBarWidth && bar.Bounds.Width > 0); }
        catch (InvalidOperationException failure)
        { throw new InvalidOperationException($"Narrow window {window.Bounds.Width}; bar {normalBarWidth} -> {bar.Bounds.Width}; {alignmentFailure}", failure); }
        Check(title.Bounds.Width == bar.Bounds.Width, "Narrow Mac windows keep both transport rows aligned to the video");
        window.Width = size.Width;
        window.Height = size.Height;
        var reader = window.FindControl<Panel>("ReaderArea")!;
        bool HasThemeBackground() => reader.Background is Avalonia.Media.ISolidColorBrush brush
            && VideoNative.BackgroundMatches(host, brush.Color);
        window.RequestedThemeVariant = ThemeVariant.Dark;
        await WaitVideo(() => reader.ActualThemeVariant == ThemeVariant.Dark && HasThemeBackground());
        Check(bar.IsEffectivelyVisible, "Dark theme applies the reader color to the native stage and keeps the transport visible");
        window.RequestedThemeVariant = ThemeVariant.Light;
        await WaitVideo(() => reader.ActualThemeVariant == ThemeVariant.Light && HasThemeBackground() && VideoNative.VideoFrameReady(host));
        Check(true, "Light theme keeps decoded video visible with the same native background color as the reader");
        var play = Transport<Button>("play");
        var player = VideoNative.Player(host);
        play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(VideoNative.Rate(player) == 0 && reading.Current?.Name == "02.mov", "The shared play button pauses without turning a page");
        var seek = Transport<Slider>("seek");
        seek.Value = 7;
        await WaitVideo(() => Math.Abs(VideoNative.Seconds(player) - 7) < .25);
        var speed = Transport<ComboBox>("speed");
        Check(speed.ItemCount == 7, "Mac exposes the same seven playback rates");
        speed.SelectedIndex = 3;
        speed.Focus();
        speed.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
        await WaitVideo(() => Math.Abs(VideoNative.Rate(player) - 1.5) < .01);
        var volume = Transport<Slider>("volume");
        var volumePopup = Transport<Avalonia.Controls.Primitives.Popup>("volumePopup");
        Transport<Button>("volumeButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitVideo(() => volumePopup.IsOpen && volume.IsEffectivelyVisible);
        volume.Value = .42;
        Check(Math.Abs(VideoNative.Volume(player) - .42) < .01, "The shared vertical slider changes AVPlayer volume");
        volume.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Check(!volumePopup.IsOpen && Host() == host, "Escape closes the volume popup and keeps Mac video playing");
        Transport<Button>("loop").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        seek.Value = 59;
        await WaitVideo(() => VideoNative.Seconds(player) > 58);
        await WaitVideo(() => VideoNative.Seconds(player) < 2 && VideoNative.Rate(player) > 0);
        Check(VideoNative.Rate(player) > 0, "Single-file loop restarts AVPlayer at the selected rate");
        speed.SelectedIndex = 1;
        window.FindControl<Panel>("ReaderArea")!.Focus();
        Check(VideoNative.RouteEvent(host, MediaMouse.Event(host, nativeWindow, 3)) == IntPtr.Zero, "Video surface right press starts LazyCat's hold gesture");
        await Task.Delay(270);
        Check(MediaMouse.HoldVisible(host) && MediaMouse.HoldFraction(host) is > 0 and < 1,
            "A native hold ring is visible and advances above the video before its menu opens");
        MediaMouse.SaveHold(host, Path.Combine(fixture, "native-hold-ring.png"));
        await WaitVideo(() => Field("activeContextMenu") is ContextMenu { IsOpen: true });
        var menu = (ContextMenu)Field("activeContextMenu")!;
        Check(menu.PlacementRect is { Width: 1, Height: 1 }, "Native hold menus use the actual press location rather than a stale Avalonia pointer");
        await WaitVideo(() => TopLevel.GetTopLevel(menu) is { IsVisible: true, Bounds.Width: > 0 });
        var menuRoot = TopLevel.GetTopLevel(menu)!;
        Check(menuRoot != window && MediaMouse.NativeVisible(menuRoot), "The file menu is visible in a native popup above the embedded media view");
        var menuDown = MediaMouse.Event(host, menuRoot.TryGetPlatformHandle()!.Handle, 1);
        Check(VideoNative.RouteEvent(host, menuDown) == menuDown && menu.IsOpen,
            "Native clicks in the menu popup pass through to its own menu items");
        Check(reading.Current?.Name == "02.mov" && !menu.Items.OfType<MenuItem>().Any(e => e.Header?.ToString() == "缩放"),
            "Holding right opens LazyCat's file menu for the current video, without image zoom actions");
        VideoNative.RouteEvent(host, MediaMouse.Event(host, nativeWindow, 4));
        Check(reading.Current?.Name == "02.mov", "Releasing a long right press does not also turn a page");
        var menuKey = VideoNative.Key(nativeWindow, 124, "");
        Check(VideoNative.RouteEvent(host, menuKey) == menuKey, "An open file menu retains arrow keys instead of navigating media");
        Check(!MediaMouse.HoldVisible(host), "Opening the hold menu hides its native waiting ring");
        await MediaMouse.Click(host, nativeWindow, right: false);
        Check(!menu.IsOpen && reading.Current?.Name == "02.mov" && Field("pagePress") is null,
            "The first outside left click closes the media menu without navigating or starting another hold");
        VideoNative.RouteEvent(host, MediaMouse.Event(host, nativeWindow, 3));
        await WaitVideo(() => Field("activeContextMenu") is ContextMenu { IsOpen: true });
        VideoNative.RouteEvent(host, MediaMouse.Event(host, nativeWindow, 4));
        menu = (ContextMenu)Field("activeContextMenu")!;
        await MediaMouse.Click(host, nativeWindow, right: true);
        Check(!menu.IsOpen && reading.Current?.Name == "02.mov" && Field("pagePress") is null,
            "The first outside right click also closes the menu without navigating");
        VideoNative.RouteEvent(host, MediaMouse.Event(host, nativeWindow, 3));
        VideoNative.RouteEvent(host, MediaMouse.Event(host, nativeWindow, 7, offset: 20));
        await Task.Delay(680);
        VideoNative.RouteEvent(host, MediaMouse.Event(host, nativeWindow, 4, offset: 20));
        Check(reading.Current?.Name == "02.mov" && Field("activeContextMenu") is not ContextMenu { IsOpen: true },
            "Dragging cancels the long-press menu and never turns a page");
        await MediaMouse.Click(host, nativeWindow, right: false);
        await WaitVideo(() => reading.Current?.Name == "03.wav" && Host()?.IsCreated == true && !ReferenceEquals(host, Host()));
        Check(reading.Current?.Name == "03.wav", "Short left click moves from video to music");
        host = Host()!;
        Call("PageLayoutClick", null, null);
        Check(reading.DoublePage && reading.Group.Count == 1 && ReferenceEquals(host, Host()), "Music stays a single item when double-page layout changes");
        Call("ReadingDirectionClick", null, null);
        await MediaMouse.Click(host, nativeWindow, right: false);
        await WaitVideo(() => reading.Current?.Name == "02.mov" && Host()?.IsCreated == true && !ReferenceEquals(host, Host()));
        Check(reading.Current?.Name == "02.mov", "Mouse media navigation respects right-to-left reading direction");
        Call("ReadingDirectionClick", null, null);
        host = Host()!;
        VideoNative.RouteEvent(host, MediaMouse.Event(host, nativeWindow, 3));
        await (Task)Call("ReturnFromReading")!;
        await Task.Delay(680);
        Check(grid.IsVisible && Field("activeContextMenu") is not ContextMenu { IsOpen: true } && VideoNative.Player(host) == IntPtr.Zero,
            "Leaving during a hold cancels its pending menu and stops media");
        grid.Select(entries.Single(e => e.Name == "05.mp3")); await (Task)Call("OpenSelectedEntry")!;
        await WaitVideo(() => reading.Current?.Name == "05.mp3" && Field("bitmap") is Avalonia.Media.Imaging.Bitmap bitmap && FilePlaceholderPages.IsPlaceholder(bitmap));
        Check(Host() is null, "Unsupported music retains the normal file-icon reading fallback");
        await (Task)Call("ReturnFromReading")!;
        grid.Select(entries.Single(e => e.Name == "03.wav")); await (Task)Call("OpenSelectedEntry")!;
        await WaitVideo(() => Host()?.IsCreated == true);
        await (Task)Call("ReturnFromReading")!;
        var transitionFolder = Directory.CreateDirectory(Path.Combine(fixture, "handoff")).FullName;
        File.Copy(Path.Combine(folder, "01.bmp"), Path.Combine(transitionFolder, "01.bmp"));
        File.Copy(Path.Combine(folder, "02.mov"), Path.Combine(transitionFolder, "02.mov"));
        File.Copy(Path.Combine(folder, "04.bmp"), Path.Combine(transitionFolder, "03.bmp"));
        await (Task)open.Invoke(window, [transitionFolder, null])!;
        entries = (List<FileEntry>)Field("currentEntries")!;
        grid.Select(entries.Single(e => e.Name == "02.mov")); await (Task)Call("OpenSelectedEntry")!;
        await WaitVideo(() => Host()?.IsCreated == true);
        if (reading.DoublePage) Call("PageLayoutClick", null, null);
        var effect = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
        host = Host()!;
        var imageRightDown = MediaMouse.Retain(MediaMouse.Event(host, nativeWindow, 3));
        var imageRightUp = MediaMouse.Retain(MediaMouse.Event(host, nativeWindow, 4));
        await MediaMouse.Click(host, nativeWindow, right: false);
        await Task.Delay(65);
        Check(reading.Current?.Name == "03.bmp" && Host() is null && VideoNative.Player(host) == IntPtr.Zero
            && effect.IsVisible && effect.Progress is > 0 and < 1 && effect.ContentReady && effect.IncomingLeft is not null,
            "Video-to-next-image navigation stops playback and animates the decoded incoming image");
        using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)effect.Bounds.Width, (int)effect.Bounds.Height)))
        { image.Render(effect); image.Save(Path.Combine(fixture, "video-to-image-turn.png")); }
        await WaitVideo(() => !effect.IsVisible && window.FindControl<Image>("PageImage")!.Source is not null);
        Check(!window.FindControl<ContentControl>("VideoContainer")!.IsVisible && window.FindControl<Control>("PageSpread")!.IsVisible,
            "After video-to-image animation the normal image surface is restored without a native overlay");
        await Task.Delay(100);
        try
        {
            MediaMouse.Dispatch(imageRightDown);
            await Task.Delay(270);
            Check(window.FindControl<ReadingHoldIndicator>("ReadingHoldProgress") is { IsVisible: true, Progress: > 0 and < 1 },
                "After video-to-image handoff the same hold timing displays the managed image waiting ring");
            MediaMouse.Dispatch(imageRightUp);
        }
        finally { MediaMouse.Release(imageRightDown); MediaMouse.Release(imageRightUp); }
        await Task.Delay(65);
        Check(effect.IsVisible && effect.Progress is > 0 and < 1 && effect.CurrentLeft.Image is not null && Host() is null,
            "A real image-area right click animates its outgoing image before attaching the previous video");
        await WaitVideo(() => Host()?.IsCreated == true);
        Check(!effect.IsVisible && window.FindControl<ContentControl>("VideoContainer")!.IsVisible,
            "After the image-to-video animation the new native player appears and starts once");
        host = Host()!;
        await MediaMouse.Click(host, nativeWindow, right: true);
        await WaitVideo(() => reading.Current?.Name == "01.bmp" && Host() is null && !effect.IsVisible);
        Check(window.FindControl<Image>("PageImage")!.Source is not null, "A reverse click after handoff returns to an image without stale gestures");
        Call("MovePhysical", 1);
        await WaitVideo(() => Host()?.IsCreated == true);
        await CheckMediaTurnCycles(window, fixture);
        if (Environment.GetEnvironmentVariable("BOOK_MEDIA_MANUAL") is not null)
        {
            Console.WriteLine("READY FOR MEDIA UI CHECK");
            var last = "";
            for (var i = 0; i < 3000; i++)
            {
                await Task.Delay(100);
                var state = "press=" + Field("pagePress") + " active=" + window.IsActive + " menu=" + (Field("activeContextMenu") is ContextMenu { IsOpen: true });
                if (state != last) { Console.WriteLine("GESTURE " + state); last = state; }
            }
        }
        host = Host()!;
        window.Close(); await WaitVideo(() => !host.IsCreated);
        Check(VideoNative.Player(host) == IntPtr.Zero && VideoNative.Monitor(host) == IntPtr.Zero, "Closing the window releases music, surface and native event subscription");
    }

    private static void WriteFixtureAudioArtwork(string path)
    {
        using var pixels = new SkiaSharp.SKBitmap(32, 24);
        pixels.Erase(SkiaSharp.SKColors.CornflowerBlue);
        using var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        using var tags = TagLib.File.Create(path);
        tags.Tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(encoded.ToArray()))
            { Type = TagLib.PictureType.FrontCover, MimeType = "image/png" }];
        tags.Save();
    }
    private static class MediaMouse
    {
        [StructLayout(LayoutKind.Sequential)] private struct Point { public double X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct Rect { public double X, Y, Width, Height; }
        const string ObjC = "/usr/lib/libobjc.A.dylib";
        private static IntPtr Field(MacMediaPreviewHost host, string name) =>
            (IntPtr)typeof(MacMediaPreviewHost).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
        public static bool HoldVisible(MacMediaPreviewHost host)
        {
            var layer = Field(host, "holdLayer");
            return layer != IntPtr.Zero && !Bool(layer, Sel("isHidden"))
                && Send(layer, Sel("superlayer")) == Send(VideoNative.View(host), Sel("layer"));
        }
        public static double HoldFraction(MacMediaPreviewHost host) => Double(Field(host, "holdProgress"), Sel("strokeEnd"));
        public static void SaveHold(MacMediaPreviewHost host, string file)
        {
            const int size = (int)ReadingHoldIndicator.DisplaySize;
            const int pixelsPerSide = size * 2;
            var layer = Field(host, "holdLayer");
            Rect frame;
            if (RuntimeInformation.ProcessArchitecture == Architecture.X64) RectStret(out frame, layer, Sel("frame"));
            else frame = GetRect(layer, Sel("frame"));
            Check(frame.Width == size && frame.Height == size, "Native hold feedback uses the shared 20-point size");
            using var pixels = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(pixelsPerSide, pixelsPerSide, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Premul));
            var space = CGColorSpaceCreateDeviceRGB();
            var context = CGBitmapContextCreate(pixels.GetPixels(), pixelsPerSide, pixelsPerSide, 8, pixelsPerSide * 4, space, (4u << 12) | 1u);
            try
            {
                CGContextScaleCTM(context, 2, 2);
                Arg(layer, Sel("renderInContext:"), context);
                Check(pixels.Pixels.Count(c => c.Alpha > 0) > 100 && pixels.Pixels.Any(c => c.Red > 220 && c.Green > 220 && c.Blue > 220),
                    "Native hold feedback renders a visible outlined ring and white elapsed arc");
                using var png = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100); File.WriteAllBytes(file, png.ToArray());
            }
            finally { CGContextRelease(context); CGColorSpaceRelease(space); }
        }
        const string Graphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        [DllImport(Graphics)] private static extern IntPtr CGColorSpaceCreateDeviceRGB();
        [DllImport(Graphics)] private static extern IntPtr CGBitmapContextCreate(IntPtr data, nuint width, nuint height, nuint bits, nuint row, IntPtr space, uint info);
        [DllImport(Graphics)] private static extern void CGContextRelease(IntPtr context);
        [DllImport(Graphics)] private static extern void CGContextScaleCTM(IntPtr context, double x, double y);
        [DllImport(Graphics)] private static extern void CGColorSpaceRelease(IntPtr space);
        [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern double Double(IntPtr self, IntPtr selector);
        public static async Task Click(MacMediaPreviewHost host, IntPtr window, bool right)
        {
            await WaitVideo(() => VideoNative.Seconds(VideoNative.Player(host)) > .15);
            Dispatch(Event(host, window, right ? 3u : 1u));
            Dispatch(Event(host, window, right ? 4u : 2u));
        }
        public static IntPtr Retain(IntPtr value) => Send(value, Sel("retain"));
        public static void Release(IntPtr value) => Send(value, Sel("release"));
        public static void Dispatch(IntPtr e) => Arg(Send(Class("NSApplication"), Sel("sharedApplication")), Sel("sendEvent:"), e);
        public static bool NativeVisible(TopLevel root)
        {
            var handle = root.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            return handle != IntPtr.Zero && Bool(handle, Sel("respondsToSelector:"), Sel("isVisible")) && Bool(handle, Sel("isVisible"));
        }
        public static IntPtr Event(MacMediaPreviewHost host, IntPtr window, nuint type, double offset = 0)
        {
            var view = VideoNative.View(host);
            Rect bounds;
            if (RuntimeInformation.ProcessArchitecture == Architecture.X64) RectStret(out bounds, view, Sel("bounds"));
            else bounds = GetRect(view, Sel("bounds"));
            var point = Convert(view, Sel("convertPoint:toView:"), new Point { X = bounds.Width / 2 + offset, Y = bounds.Height / 2 }, IntPtr.Zero);
            return Mouse(Class("NSEvent"), Sel("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:"),
                type, point, 0, 0, Send(window, Sel("windowNumber")), IntPtr.Zero, 1, 1, .5f);
        }
        [DllImport(ObjC, EntryPoint="objc_getClass")] private static extern IntPtr Class(string name);
        [DllImport(ObjC, EntryPoint="sel_registerName")] private static extern IntPtr Sel(string name);
        [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern IntPtr Send(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern IntPtr Arg(IntPtr self, IntPtr selector, IntPtr value);
        [DllImport(ObjC, EntryPoint="objc_msgSend")][return: MarshalAs(UnmanagedType.I1)] private static extern bool Bool(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint="objc_msgSend")][return: MarshalAs(UnmanagedType.I1)] private static extern bool Bool(IntPtr self, IntPtr selector, IntPtr arg);
        [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern Rect GetRect(IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint="objc_msgSend_stret")] private static extern void RectStret(out Rect value, IntPtr self, IntPtr selector);
        [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern Point Convert(IntPtr self, IntPtr selector, Point point, IntPtr target);
        [DllImport(ObjC, EntryPoint="objc_msgSend")] private static extern IntPtr Mouse(IntPtr self, IntPtr selector, nuint type, Point point, nuint flags, double timestamp, nint window, IntPtr context, nint number, nint count, float pressure);
    }
}
