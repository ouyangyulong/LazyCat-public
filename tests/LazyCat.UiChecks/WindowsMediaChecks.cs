using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class WindowsMediaProbeApp : App
    {
        internal static string Fixture = "";
        internal static bool Preview;
        protected override MainWindow CreateMainWindow() => new(new RecentFilesStore(Path.Combine(Fixture, "recent.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(Fixture, "window.json")), locationProvider: () => []);
        public override void OnFrameworkInitializationCompleted()
        {
            base.OnFrameworkInitializationCompleted();
            var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var window = (MainWindow)desktop.MainWindow!;
            window.Opened += async (_, _) =>
            {
                try { await Task.Delay(300); window.Activate(); await CheckWindowsMedia(window, Fixture); desktop.Shutdown(0); }
                catch (Exception ex) { Console.Error.WriteLine(ex); desktop.Shutdown(1); }
            };
        }
    }
    private static async Task CheckWindowsMedia(MainWindow window, string fixture)
    {
        System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.ConsoleTraceListener());
        var folder = Directory.CreateDirectory(Path.Combine(fixture, "media")).FullName;
        WritePropertyFixtures(fixture);
        File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(folder, "01.bmp"), true);
        var audio = Path.Combine(folder, "02 音乐.wav");
        using (var writer = new BinaryWriter(File.Create(audio)))
        {
            const int length = 8000 * 2 * 20;
            writer.Write("RIFF"u8); writer.Write(length + 36); writer.Write("WAVEfmt "u8); writer.Write(16);
            writer.Write((ushort)1); writer.Write((ushort)1); writer.Write(8000); writer.Write(16000);
            writer.Write((ushort)2); writer.Write((ushort)16); writer.Write("data"u8); writer.Write(length); writer.Write(new byte[length]);
        }
        WriteFixtureAudioArtwork(audio);
        var video = Path.Combine(folder, "03 视频.avi"); WriteMediaAvi(video);
        var unplayable = Path.Combine(folder, "04 损坏.mkv");
        File.WriteAllText(unplayable, "not a media file");
        var portrait = Path.Combine(folder, "05 竖屏.avi"); WriteMediaAvi(portrait, 176, 320);
        File.WriteAllText(Path.Combine(folder, "06 文档.txt"), "text neighbour");
        using (var archive = System.IO.Compression.ZipFile.Open(Path.Combine(folder, "07 压缩包.zip"), System.IO.Compression.ZipArchiveMode.Create))
            archive.CreateEntry("entry.txt");
        File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(folder, "08.bmp"), true);
        File.Copy(video, Path.Combine(folder, "09 视频.avi"), true);
        Check(await WindowsMediaSupport.ReadAsync(ContentLocation.Local(audio), default), "Background capability accepts playable audio without launching an external app");
        Check(await WindowsMediaSupport.ReadAsync(ContentLocation.Local(video), default), "Background capability accepts playable video");
        Check(await WindowsMediaSupport.ReadAsync(ContentLocation.Local(portrait), default), "Background capability accepts portrait video");
        Check(!await WindowsMediaSupport.ReadAsync(ContentLocation.Local(unplayable), default), "Corrupt video does not receive a playable grid indicator");
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            try { await WindowsMediaSupport.ReadAsync(ContentLocation.Local(audio), canceled.Token); throw new Exception("Expected cancellation"); }
            catch (OperationCanceledException) { Check(true, "Canceled capability work does not publish a cached result"); }
        }
        var originalHash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(audio));
        var inactiveOwner = new Window { Width = 160, Height = 120, ShowInTaskbar = false, Title = "Media focus probe" };
        try
        {
            inactiveOwner.Show(window); inactiveOwner.Activate(); await Task.Delay(200);
            var foreground = GetMediaForegroundWindow();
            var focusAudio = Path.Combine(fixture, "focus-check.wav"); File.Copy(audio, focusAudio, true);
            Check(await WindowsMediaSupport.ReadAsync(ContentLocation.Local(focusAudio), default), "Background capability works while another window has focus");
            await Task.Delay(200);
            Check(GetMediaForegroundWindow() == foreground, "Creating and disposing a silent capability probe does not change the foreground window");
        }
        finally { inactiveOwner.Close(); }
        window.Activate();
        var mainHandle = window.TryGetPlatformHandle()!.Handle;
        GetMediaWindowRect(mainHandle, out var normalRect);
        SendMessage(mainHandle, 0xa3, new IntPtr(2), IntPtr.Zero); // WM_NCLBUTTONDBLCLK, HTCAPTION
        await WaitVideo(() => window.WindowState == WindowState.Maximized);
        SendMessage(mainHandle, 0xa3, new IntPtr(2), IntPtr.Zero);
        await WaitVideo(() => window.WindowState == WindowState.Normal);
        await Task.Delay(250);
        GetMediaWindowRect(mainHandle, out var restoredRect);
        Check(normalRect.Equals(restoredRect), $"Title-bar double-click restores the previous window rectangle (before={normalRect.Left},{normalRect.Top}..{normalRect.Right},{normalRect.Bottom}, after={restoredRect.Left},{restoredRect.Top}..{restoredRect.Right},{restoredRect.Bottom})");
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Field(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        WindowsMediaPreviewHost? Host() => Field("mediaPreview") as WindowsMediaPreviewHost;
        var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null, [typeof(string), typeof(string)], null)!;
        await (Task)open.Invoke(window, [folder, null])!;
        var grid = window.FindControl<FileGrid>("FileList")!;
        var entries = (List<FileEntry>)Field("currentEntries")!;
        grid.Select(entries.Single(e => e.Location.FilePath == audio));
        await (Task)Call("OpenSelectedEntry")!;
        await WaitVideo(() => Host() is { Ready: true } or { Error: not null });
        var host = Host()!;
        Check(host.Ready, "Windows audio initializes using system media components: " + host.Error);
        var player = host.Engine!;
        Check(player.PlaybackRate == 1, "A fresh application session starts playback at 1x");
        await WaitVideo(() => player.Position > .15);
        Check(player.HasAudio && !player.HasVideo && player.Duration > 19, "Audio-only playback loads its real duration and starts automatically");
        await WaitVideo(() =>
        {
            GetMediaClientRect(host.NativeWindow, out var bounds);
            var dc = GetMediaDc(host.NativeWindow);
            if (dc == IntPtr.Zero) return false;
            try { return GetMediaPixel(dc, bounds.Right / 2, bounds.Bottom / 2) == 0x00ed9564; }
            finally { ReleaseMediaDc(host.NativeWindow, dc); }
        });
        Check(true, "An embedded album cover paints at the center of the playing audio surface");
        host.TogglePlayback(); var paused = player.Position; await Task.Delay(400);
        Check(player.Paused && Math.Abs(player.Position - paused) < .15, "Space-equivalent toggle pauses playback without changing source");
        host.TogglePlayback(); await WaitVideo(() => !player.Paused && player.Position > paused + .1);
        Check(!player.Paused, "Playback resumes after pause");
        var otherWindow = new Window { Width = 180, Height = 120, ShowInTaskbar = false, Title = "Playback focus probe" };
        try
        {
            otherWindow.Show(); otherWindow.Activate(); await Task.Delay(150);
            var foreground = GetMediaForegroundWindow();
            await Task.Delay(650);
            Check(GetMediaForegroundWindow() == foreground && !window.IsActive,
                "Playing and refreshing media controls do not steal the foreground from another window");
        }
        finally { otherWindow.Close(); window.Activate(); }
        player.Seek(6); await WaitVideo(() => player.Position > 5.8);
        Check(player.Position < 8, "Progress seeking changes the system playback position");
        player.SetVolume(.25); player.SetMuted(true);
        Check(Math.Abs(player.Volume - .25) < .01 && player.Muted, "Volume and mute reach the native player");
        player.SetMuted(false);
        var toolbar = (Border)typeof(MediaTransportBar).GetField("bar", flags)!.GetValue(host.Transport)!;
        player.Pause(); await Task.Delay(250);
        Check(Math.Abs(toolbar.Bounds.Width - host.Bounds.Width) < 1, "Transport spans the full reading width inside the main window");
        var beforeDirection = player.Position;
        window.Width += 60; Call("ShowPageCore", true, null, default(CancellationToken));
        await Task.Delay(250);
        Check(ReferenceEquals(host, Host()) && Math.Abs(player.Position - beforeDirection) < .2, "Window resize and preserve-layout do not reopen media");
        host.ShowHoldIndicator(new Point(30, 30), .5, Avalonia.Media.Colors.Blue);
        var hold = (Popup)typeof(WindowsMediaPreviewHost).GetField("hold", flags)!.GetValue(host)!;
        Check(hold.IsOpen && !hold.IsUsingOverlayLayer, "Shared hold feedback is visible above native media");
        host.HideHoldIndicator(); Check(!hold.IsOpen, "Canceling a hold removes its native popup");
        ((ComboBox)typeof(MediaTransportBar).GetField("speed", flags)!.GetValue(host.Transport)!).SelectedIndex = 3;
        Call("MovePhysical", 1);
        await WaitVideo(() => !ReferenceEquals(host, Host()) && Host()?.Ready == true);
        Check(Host()!.Engine!.PlaybackRate == 1.5, "Switching media carries the selected playback rate into the next engine");
        Check(player.IsDisposed && toolbar.GetVisualRoot() is null && !hold.IsOpen, "Switching files releases the previous player, toolbar and hold popup");
        Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("audio-artwork-display") == 0,
            "Switching away from music releases the artwork reservation");
        host = Host()!; player = host.Engine!;
        Check(host.Ready && player is not null && player.HasVideo, "MJPEG AVI opens in the Windows system video decoder: " + host.Error);
        await WaitVideo(() => player!.Position > .1);
        GetMediaClientRect(host.VideoWindow, out var videoRect);
        Check(Math.Abs(videoRect.Right / (double)videoRect.Bottom - player!.PictureSize.Aspect) < .005,
            $"Native video surface retains the source aspect ratio inside the reader (surface={videoRect.Right}x{videoRect.Bottom}, picture={player!.PictureSize})");
        window.Width = 820; window.Height = 1000; await Task.Delay(300);
        GetMediaClientRect(host.VideoWindow, out videoRect);
        Check(Math.Abs(videoRect.Right / (double)videoRect.Bottom - player!.PictureSize.Aspect) < .005,
            "Narrow tall window preserves video proportions instead of stretching to its height");
        player!.Pause();
        toolbar = (Border)typeof(MediaTransportBar).GetField("bar", flags)!.GetValue(host.Transport)!;
        await Task.Delay(250);
        var nativeSurface = (Control)typeof(WindowsMediaPreviewHost).GetField("surface", flags)!.GetValue(host)!;
        var nameLabel = (TextBlock)typeof(MediaTransportBar).GetField("fileName", flags)!.GetValue(host.Transport)!;
        bool TransportMatchesVideo(WindowsMediaPreviewHost currentHost)
        {
            var currentBar = (Control)typeof(MediaTransportBar).GetField("bar", flags)!.GetValue(currentHost.Transport)!;
            var currentTitle = (Control)typeof(MediaTransportBar).GetField("title", flags)!.GetValue(currentHost.Transport)!;
            return GetMediaWindowRect(currentHost.VideoWindow, out var pixels)
                && new[] { currentBar, currentTitle }.All(row =>
                    row.PointToScreen(default).X == pixels.Left
                    && row.PointToScreen(new Point(row.Bounds.Width, 0)).X == pixels.Right);
        }
        Check(TransportMatchesVideo(host), "Both compact rows match the centered video width in device pixels");
        Check(nameLabel.Text == Path.GetFileName(video) && nameLabel.TextAlignment == Avalonia.Media.TextAlignment.Center,
            "Upper rectangular row centers the complete video filename");
        var title = (Control)typeof(MediaTransportBar).GetField("title", flags)!.GetValue(host.Transport)!;
        Check(toolbar.TranslatePoint(default, host) is { } barPosition
            && title.TranslatePoint(default, host) is { } titlePosition && titlePosition.Y >= nativeSurface.Bounds.Bottom - 1
            && barPosition.Y >= titlePosition.Y + title.Bounds.Height - 1,
            "Both transport rows are below the video with no overlap");
        var readerArea = window.FindControl<Panel>("ReaderArea")!;
        window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        await WaitVideo(() => (readerArea.Background as Avalonia.Media.ISolidColorBrush)?.Color == Avalonia.Media.Color.Parse("#E7E8EA"));
        Check(ReferenceEquals(host.Background, readerArea.Background), "Light video area uses the reader's pale gray background");
        window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        await WaitVideo(() => (readerArea.Background as Avalonia.Media.ISolidColorBrush)?.Color == Avalonia.Media.Color.Parse("#303238"));
        Check(ReferenceEquals(host.Background, readerArea.Background), "Video follows the dark reader background on theme change");
        window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        var titleViewport = (ScrollViewer)typeof(MediaTransportBar).GetField("titleScroll", flags)!.GetValue(host.Transport)!;
        var shortTitle = nameLabel.Text;
        nameLabel.Text = string.Concat(Enumerable.Repeat("这是一个超出视频宽度的长标题。", 16));
        await WaitVideo(() => titleViewport.Offset.X > 8);
        Check(titleViewport.Extent.Width > titleViewport.Viewport.Width && titleViewport.Offset.X > 8,
            "A long media title scrolls horizontally within the video width");
        nameLabel.Text = shortTitle;
        await WaitVideo(() => titleViewport.Offset.X == 0 && titleViewport.Extent.Width <= titleViewport.Viewport.Width + 1);
        Check(titleViewport.Offset.X == 0, "A short title stays centered without scrolling");
        var rateBox = (ComboBox)typeof(MediaTransportBar).GetField("speed", flags)!.GetValue(host.Transport)!;
        Check(rateBox.ItemCount == 7 && MediaTransportBar.PlaybackRates.SequenceEqual(new[] { .5, 1, 1.2, 1.5, 1.7, 2, 2.5 }), "Speed menu contains exactly the seven requested rates");
        for (var rate = 0; rate < MediaTransportBar.PlaybackRates.Length; rate++)
        {
            rateBox.SelectedIndex = rate;
            Check(Math.Abs(player.PlaybackRate - MediaTransportBar.PlaybackRates[rate]) < .001, $"Playback applies {MediaTransportBar.PlaybackRates[rate]}x speed");
        }
        rateBox.SelectedIndex = 1;
        rateBox.Focus();
        rateBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
        Check(ReferenceEquals(host, Host()) && rateBox.SelectedIndex == 2, "Speed dropdown keyboard selection does not navigate to another file");
        rateBox.SelectedIndex = 1;
        rateBox.Focus(); player.Pause();
        rateBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
        Check(!player.Paused, "Space after focusing the speed selector starts playback exactly once");
        rateBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
        Check(player.Paused, "Space after focusing the speed selector pauses playback exactly once");
        var volumeSlider = (Slider)typeof(MediaTransportBar).GetField("volume", flags)!.GetValue(host.Transport)!;
        var volumeButton = (Button)typeof(MediaTransportBar).GetField("volumeButton", flags)!.GetValue(host.Transport)!;
        var volumePopup = (Popup)typeof(MediaTransportBar).GetField("volumePopup", flags)!.GetValue(host.Transport)!;
        Check(!toolbar.IsVisualAncestorOf(volumeSlider) && !volumePopup.IsOpen, "Toolbar shows a volume icon with the slider closed");
        volumeButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await WaitVideo(() => volumePopup.IsOpen && volumeSlider.IsEffectivelyVisible && TopLevel.GetTopLevel(volumeSlider) is not null);
        var volumeThumb = volumeSlider.GetVisualDescendants().OfType<Thumb>().Single();
        volumeSlider.Value = 1;
        await Task.Delay(100);
        var fullVolumeThumbY = volumeThumb.TranslatePoint(default, volumeSlider)!.Value.Y;
        volumeSlider.Value = .42;
        await Task.Delay(100);
        Check(volumeSlider.Bounds.Height > volumeSlider.Bounds.Width
            && volumeThumb.TranslatePoint(default, volumeSlider)!.Value.Y > fullVolumeThumbY + 10,
            "Volume is a vertical slider with higher volume at the top");
        Check(Math.Abs(player.Volume - .42) < .001, "The anchored volume popup adjusts playback volume");
        volumeSlider.Focus();
        volumeSlider.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
        Check(!player.Paused, "Space after operating the volume control resumes playback");
        volumeSlider.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Check(!volumePopup.IsOpen && ReferenceEquals(host, Host()), "Escape dismisses the volume popup while keeping the video open");
        var loopButton = (Button)typeof(MediaTransportBar).GetField("loop", flags)!.GetValue(host.Transport)!;
        loopButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        player.Seek(player.Duration - .1); await WaitVideo(() => player.Position > player.Duration - .3); player.Play();
        await WaitVideo(() => player.Position < 2);
        Check(player.Loop && !player.Ended, "Loop control repeats the current file at its end");
        loopButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(!player.Loop, "Loop control switches back to single playback");
        Check(toolbar.GetVisualDescendants().OfType<Thumb>().All(thumb => thumb.TranslatePoint(default, toolbar) is { } p
            && p.Y >= 0 && p.Y + thumb.Bounds.Height <= toolbar.Bounds.Height + 1), "Progress thumb fits fully inside the transport bar");
        Check(toolbar.GetVisualDescendants().OfType<Button>().Where(button => button is not RepeatButton).All(button => button.Content is Avalonia.Controls.Shapes.Path glyph
            && glyph.Bounds.Width >= 14 && glyph.Bounds.Height >= 14 && glyph.TranslatePoint(default, button) is { } origin
            && new Rect(button.Bounds.Size).Contains(new Rect(origin, glyph.Bounds.Size))),
            "Playback and mute use complete fixed-size vector icons");
        Check(toolbar.GetVisualDescendants().OfType<Thumb>().All(thumb => thumb.Bounds.Width <= 12.1 && thumb.Bounds.Height <= 12.1
            && thumb.TranslatePoint(default, toolbar) is { } center && Math.Abs(center.Y + thumb.Bounds.Height / 2 - toolbar.Bounds.Height / 2) < 1),
            "Progress thumb is smaller and centered on the control row");
        var transportFields = new[] { "playGlyph", "loopGlyph", "seek", "elapsed", "speed", "muteGlyph" };
        Check(transportFields.All(field => typeof(MediaTransportBar).GetField(field, flags)!.GetValue(host.Transport) is Control control
            && control.TranslatePoint(new Point(0, control.Bounds.Height / 2), toolbar) is { } center
            && Math.Abs(center.Y - toolbar.Bounds.Height / 2) < .65), "All visible transport controls share the same vertical center");
        using (var preview = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height)))
        { preview.Render(window); preview.Save(Path.Combine(fixture, "media-controls.png")); }
        player.Play();
        Check(!window.FindControl<MenuItem>("RotateLeftMenu")!.IsEnabled && !window.FindControl<Control>("PageSpread")!.IsVisible,
            "Video uses its native surface and does not expose image rotation");
        if (WindowsMediaProbeApp.Preview)
        {
            player!.Pause();
            File.WriteAllText(Path.Combine(fixture, "preview-ready.txt"), "ready");
            var until = DateTime.UtcNow.AddMinutes(3);
            while (!File.Exists(Path.Combine(fixture, "preview-done.txt")) && DateTime.UtcNow < until) await Task.Delay(100);
            player.Play();
        }
        var positionBeforeUp = player!.Position;
        SendMessage(host.NativeWindow, 0x100, (IntPtr)0x26, IntPtr.Zero);
        Check(player.Position >= positionBeforeUp && player.Position < positionBeforeUp + 1, "Up-arrow does not seek the native video");
        SendMessage(host.NativeWindow, 0x100, (IntPtr)0x20, IntPtr.Zero);
        Check(player.Paused, "Native surface space key pauses exactly once");
        player.Seek(player.Duration - .1); player.Play(); await WaitVideo(() => player.Ended);
        host.TogglePlayback(); await WaitVideo(() => !player.Ended && player.Position < 2);
        Check(!player.Paused, "Playback after reaching the end restarts from the beginning");
        var reading = (ReadingSession)Field("reading")!;
        reading.RightToLeft = false;
        await (Task)Call("TogglePageLayoutAsync")!;
        Check(ReferenceEquals(host, Host()), "Changing the double-page preference does not recreate the media player");
        if (reading.DoublePage) await (Task)Call("TogglePageLayoutAsync")!;
        var videoPlayer = player;
        IntPtr MousePoint(int x, int y) => (IntPtr)((y << 16) | (x & 0xffff));
        void Mouse(uint message, int x = 30, int y = 30) => SendMessage(Host()!.VideoWindow, message, IntPtr.Zero, MousePoint(x, y));
        Mouse(0x204);
        Check(GetMediaFocus() == host.VideoWindow, "Video mouse press focuses the native surface before navigation");
        Mouse(0x205);
        await WaitVideo(() => Host()?.Ready == true && reading.Current?.Name == Path.GetFileName(audio));
        var reader = window.FindControl<Control>("ReaderArea")!;
        Check(GetMediaFocus() == window.TryGetPlatformHandle()?.Handle && reader.IsFocused,
            "Page turn restores both native and managed focus to the reading window");
        var audioPlayer = Host()!.Engine!;
        var wasPaused = audioPlayer.Paused;
        reader.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
        Check(audioPlayer.Paused != wasPaused, "Space toggles playback immediately after the page turn without a click");
        Check(videoPlayer.IsDisposed, "Short native right click moves to the previous file and disposes the video");
        Mouse(0x201); Mouse(0x202);
        await WaitVideo(() => Host()?.Ready == true && reading.Current?.Name == Path.GetFileName(video));
        host = Host()!; player = host.Engine!;
        Check(player.HasVideo, "Short native left click moves to the next video");
        Mouse(0x204); await Task.Delay(260);
        hold = (Popup)typeof(WindowsMediaPreviewHost).GetField("hold", flags)!.GetValue(host)!;
        Check(hold.IsOpen, $"Native right hold displays the shared waiting ring (press={Field("pagePress")}, dragged={Field("pageDragged")}, active={window.IsActive}, pending={Field("pageTurnPending")})");
        Mouse(0x200, 60, 60); Mouse(0x205, 60, 60); await Task.Delay(450);
        Check(ReferenceEquals(host, Host()) && !hold.IsOpen && Field("activeContextMenu") is not ContextMenu { IsOpen: true },
            "Dragging cancels a right hold without navigating or opening a menu");
        Mouse(0x204); await Task.Delay(750);
        Check(Field("activeContextMenu") is ContextMenu { IsOpen: true }, "Holding right opens the existing file menu above video");
        Mouse(0x205);
        Mouse(0x201); Mouse(0x202); await Task.Delay(250);
        Check(ReferenceEquals(host, Host()) && Field("activeContextMenu") is not ContextMenu { IsOpen: true },
            "The click dismissing a media menu is consumed without an extra file turn");
        ((ComboBox)typeof(MediaTransportBar).GetField("speed", flags)!.GetValue(host.Transport)!).SelectedIndex = 4;
        var videoContainer = window.FindControl<ContentControl>("VideoContainer")!;
        var observedFailedHost = false;
        var showedTransport = false;
        void WatchFailedHost(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property != ContentControl.ContentProperty || videoContainer.Content is not WindowsMediaPreviewHost candidate) return;
            observedFailedHost = true;
            foreach (var name in new[] { "title", "bar" })
            {
                var row = (Border)typeof(MediaTransportBar).GetField(name, flags)!.GetValue(candidate.Transport)!;
                showedTransport |= row.IsVisible;
                row.PropertyChanged += (_, visibility) =>
                {
                    if (visibility.Property == Visual.IsVisibleProperty && row.IsVisible) showedTransport = true;
                };
            }
        }
        videoContainer.PropertyChanged += WatchFailedHost;
        Call("MovePhysical", 1);
        await WaitVideo(() => Host() is { Error: not null, Content: Grid { IsHitTestVisible: false } } failed && failed.NativeWindow == IntPtr.Zero);
        videoContainer.PropertyChanged -= WatchFailedHost;
        var fallback = Host()!;
        Check(observedFailedHost && !showedTransport, "Unsupported media never exposes either transport row during load or fallback");
        Check(player.IsDisposed && fallback.Engine is null && fallback.NativeWindow == IntPtr.Zero,
            "Corrupt media releases the decoder and native surface");
        Check(fallback.GetVisualDescendants().Any(control => control is PathIcon or Image)
            && !fallback.GetVisualDescendants().Any(control => control is Button or Slider or TextBlock)
            && window.FindControl<TextBlock>("StatusText")!.Text == ""
            && ContentDisplayIssues.Get(reading.Current!.Location, ContentDisplayScope.Reading) is null,
            "Unsupported media shows only a file icon without transport or an error notice");
        Call("MovePhysical", 1); await WaitVideo(() => Host()?.Ready == true);
        host = Host()!; player = host.Engine!;
        Check(player.PlaybackRate == 1.7, "A failed media file preserves the rate for the next playable file");
        GetMediaClientRect(host.VideoWindow, out videoRect);
        Check(player.PictureSize.Aspect < 1 && Math.Abs(videoRect.Right / (double)videoRect.Bottom - player.PictureSize.Aspect) < .005,
            "Portrait video retains its narrow source proportions");
        window.Width = 1200; window.Height = 650; await Task.Delay(300);
        GetMediaClientRect(host.VideoWindow, out videoRect);
        Check(Math.Abs(videoRect.Right / (double)videoRect.Bottom - player.PictureSize.Aspect) < .005,
            "Portrait video remains proportional after switching to a wide short window");
        Check(TransportMatchesVideo(host), "Compact controls stay aligned to the portrait video after resize");
        foreach (var fileName in new[] { "06 文档.txt", "07 压缩包.zip" })
        {
            Call("MovePhysical", 1);
            await WaitVideo(() => Host() is null && reading.Current?.Name == fileName
                && FilePlaceholderPages.FileName(Field("bitmap") as Avalonia.Media.Imaging.Bitmap) == fileName);
            Check(true, $"Mixed folder navigation stops on {fileName} with its file-type preview");
        }
        Call("MovePhysical", 1);
        await WaitVideo(() => Host() is null && reading.Current?.Name == "08.bmp" && Field("bitmap") is Avalonia.Media.Imaging.Bitmap displayed
            && !FilePlaceholderPages.IsPlaceholder(displayed));
        await (Task)Call("ApplyReadingPreferencesAsync", new ReadingPreferences(Style: PageTurnStyle.ContinuousScroll))!;
        var strip = window.FindControl<ReadingPageStrip>("PageStrip")!;
        await WaitVideo(() => strip.IsVisible && strip.RealizedPages > 0);
        Call("MovePhysical", 1);
        await WaitVideo(() => reading.Current?.Name == "09 视频.avi" && Host()?.Ready == true && !strip.IsVisible);
        Check(true, "An explicit next-page turn from continuous images opens the adjacent video");
        await (Task)Call("ApplyReadingPreferencesAsync", new ReadingPreferences())!;
        Call("GoToReadingPage", 4);
        await WaitVideo(() => reading.Current?.Location.FilePath == portrait && Host()?.Ready == true);
        Call("MovePhysical", -1); await WaitVideo(() => Host() is { Error: not null });
        Call("MovePhysical", -1); Call("MovePhysical", -1); Call("MovePhysical", -1);
        await WaitVideo(() => ((ReadingSession)Field("reading")!).Current?.Name == "01.bmp" && Host() is null && Field("bitmap") is not null);
        Check(!window.FindControl<Control>("VideoContainer")!.IsVisible, "Rapid mixed navigation rejects stale players and returns to the image");
        grid.Select(entries.Single(e => e.Location.FilePath == audio));
        await (Task)Call("OpenSelectedEntry")!;
        await WaitVideo(() => Host()?.Ready == true); host = Host()!; player = host.Engine!;
        Call("ShowFolderView"); await WaitVideo(() => Host() is null);
        Check(player.IsDisposed && ResourceBudget.Shared.Snapshot().GetValueOrDefault("media-native-estimate") == 0, "Returning to the folder releases the player and native estimate");
        Check(originalHash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(audio))), "Playback leaves the audio source unchanged");
        await (Task)Call("OpenSelectedEntry")!;
        await WaitVideo(() => Host()?.Ready == true); player = Host()!.Engine!;
        window.Close();
        Check(player.IsDisposed && ResourceBudget.Shared.Snapshot().GetValueOrDefault("media-native-estimate") == 0, "Closing the window stops playback and releases native resources");
    }
    private static void WriteMediaAvi(string path, int width = 320, int height = 180)
    {
        using var pixels = new SkiaSharp.SKBitmap(width, height); pixels.Erase(SkiaSharp.SKColors.CornflowerBlue);
        using var jpeg = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90); var frame = jpeg.ToArray();
        using var data = new MemoryStream(); using var w = new BinaryWriter(data);
        void Four(string text) => w.Write(System.Text.Encoding.ASCII.GetBytes(text));
        long Begin(string name) { Four(name); var start = data.Position; w.Write(0); return start; }
        void End(long start) { var end = data.Position; data.Position = start; w.Write((int)(end - start - 4)); data.Position = end; if ((end & 1) != 0) w.Write((byte)0); }
        const int frames = 200;
        var riff = Begin("RIFF"); Four("AVI "); var hdrl = Begin("LIST"); Four("hdrl");
        var avih = Begin("avih"); w.Write(100000); w.Write(frame.Length * 10); w.Write(0); w.Write(0x10); w.Write(frames); w.Write(0); w.Write(1); w.Write(frame.Length); w.Write(width); w.Write(height); w.Write(new byte[16]); End(avih);
        var strl = Begin("LIST"); Four("strl"); var strh = Begin("strh"); Four("vids"); Four("MJPG"); w.Write(0); w.Write((short)0); w.Write((short)0); w.Write(0); w.Write(1); w.Write(10); w.Write(0); w.Write(frames); w.Write(frame.Length); w.Write(-1); w.Write(0); w.Write((short)0); w.Write((short)0); w.Write((short)width); w.Write((short)height); End(strh);
        var strf = Begin("strf"); w.Write(40); w.Write(width); w.Write(height); w.Write((short)1); w.Write((short)24); Four("MJPG"); w.Write(frame.Length); w.Write(new byte[16]); End(strf); End(strl); End(hdrl);
        var movi = Begin("LIST"); var start = data.Position; Four("movi"); var offsets = new List<int>();
        for (var i = 0; i < frames; i++) { offsets.Add((int)(data.Position - start)); var chunk = Begin("00dc"); w.Write(frame); End(chunk); } End(movi);
        var idx = Begin("idx1"); foreach (var offset in offsets) { Four("00dc"); w.Write(0x10); w.Write(offset); w.Write(frame.Length); } End(idx); End(riff);
        File.WriteAllBytes(path, data.ToArray());
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [StructLayout(LayoutKind.Sequential)] private struct MediaClientRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint = "GetClientRect")] private static extern bool GetMediaClientRect(IntPtr hwnd, out MediaClientRect rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] private static extern bool GetMediaWindowRect(IntPtr hwnd, out MediaClientRect rect);
    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")] private static extern IntPtr GetMediaForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "GetFocus")] private static extern IntPtr GetMediaFocus();
    [DllImport("user32.dll", EntryPoint = "GetDC")] private static extern IntPtr GetMediaDc(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "ReleaseDC")] private static extern int ReleaseMediaDc(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll", EntryPoint = "GetPixel")] private static extern uint GetMediaPixel(IntPtr dc, int x, int y);
}
