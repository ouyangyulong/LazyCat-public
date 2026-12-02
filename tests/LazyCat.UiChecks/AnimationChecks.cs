using System.ComponentModel;
using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;
using SkiaSharp;

internal static partial class Program
{
    private static void CheckAnimations(string fixture, bool windowUi)
    {
        foreach (var pair in AnimationFixtures)
        {
            var path = Path.Combine(fixture, pair.Key.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Convert.FromBase64String(pair.Value));
        }
        CheckInterruptedWebp(File.ReadAllBytes(Path.Combine(fixture, "02.webp")));
        var gif = File.ReadAllBytes(Path.Combine(fixture, "01.gif"));
        var loop = gif.AsSpan().IndexOf("NETSCAPE2.0"u8);
        var infinite = gif.ToArray(); infinite[loop + 13] = infinite[loop + 14] = 0;
        File.WriteAllBytes(Path.Combine(fixture, "forever.gif"), infinite);
        var once = gif.Take(loop - 3).Concat(gif.Skip(loop + 16)).ToArray();
        File.WriteAllBytes(Path.Combine(fixture, "once.gif"), once);
        var sources = new ContentSources(new LocalContentSource(), new ZipContentSource());
        CheckAnimationScheduling(fixture);
        CheckSlowCoverScheduling(fixture);
        CheckAnimationPerformance(Directory.CreateDirectory(Path.Combine(fixture, "sequential-check")).FullName,
            Path.Combine(fixture, "disposal.gif"));
        var decoder = new ImagePageDecoder(sources);
        var thumbnails = new ThumbnailService(sources);
        int Dominant(Bitmap image)
        {
            using var encoded = new MemoryStream(); image.Save(encoded); encoded.Position = 0;
            using var pixels = SKBitmap.Decode(encoded);
            var color = pixels.GetPixel(0, 0);
            return color.Red > color.Green && color.Red > color.Blue ? 0 : color.Green > color.Blue ? 1 : 2;
        }
        void Reference(Bitmap image, string expected, string description)
        {
            using var encoded = new MemoryStream(); image.Save(encoded); encoded.Position = 0;
            using var actual = SKBitmap.Decode(encoded);
            using var reference = SKBitmap.Decode(Path.Combine(fixture, expected));
            var same = actual.Width == reference.Width && actual.Height == reference.Height;
            for (var y = 0; same && y < actual.Height; y++)
            for (var x = 0; same && x < actual.Width; x++)
            {
                var a = actual.GetPixel(x, y); var b = reference.GetPixel(x, y);
                same = Math.Abs(a.Alpha - b.Alpha) <= 1 && (a.Alpha == 0 && b.Alpha == 0
                    || Math.Abs(a.Red - b.Red) <= 2 && Math.Abs(a.Green - b.Green) <= 2 && Math.Abs(a.Blue - b.Blue) <= 2);
                if (!same) Console.WriteLine($"PIXEL {x},{y}: actual={a}, expected={b}, {description}");
            }
            Check(same, description);
        }
        void Play(ContentLocation location, int count, bool repeating, Action<Bitmap, int> check)
        {
            var frames = 0;
            Exception? failure = null;
            var times = new List<long>(); var watch = System.Diagnostics.Stopwatch.StartNew();
            using var playback = new AnimatedImagePlayback(sources, location, new(48, 32), image =>
            {
                try { check(image, frames++); times.Add(watch.ElapsedMilliseconds); return true; }
                finally { image.Dispose(); }
            }, error => failure = error);
            if (repeating)
            {
                WaitUntil(() => frames >= count || playback.Completion.IsCompleted, 15000);
                playback.Dispose();
            }
            Pump(playback.Completion, 15000);
            if (failure is not null) throw new Exception("Animation failed: " + location, failure);
            Check(repeating ? frames >= count : frames == count, "Animation displays the complete sequence and loop count: " + location.DisplayPath);
            if (times.Count > 2)
                Check(times[1] - times[0] >= 45 && times[2] - times[1] >= 95, "Animation preserves distinct frame durations");
        }
        foreach (var name in new[] { "01.gif", "02.webp", "03.apng", "04.avif", "once.gif", "forever.gif" })
        {
            var location = ContentLocation.Local(Path.Combine(fixture, name));
            var task = decoder.DecodeAsync(location, default); Pump(task);
            using var first = task.Result;
            Check(!FilePlaceholderPages.IsPlaceholder(first) && first.PixelSize == new PixelSize(48, 32) && Dominant(first) == 0,
                "Animated format reads a correct first frame: " + name);
            Play(location, name == "once.gif" ? 3 : name == "forever.gif" ? 7 : 6, name is "04.avif" or "forever.gif",
                (image, index) => Check(Dominant(image) == index % 3, "Frame colors advance in order: " + name + " #" + index));
        }
        foreach (var name in new[] { "partial.apng", "poster.png" })
        {
            var location = ContentLocation.Local(Path.Combine(fixture, name));
            var first = decoder.DecodeAsync(location, default); Pump(first);
            using (var image = first.Result) Reference(image, "expected/partial-0.png", "APNG first frame excludes the separate poster: " + name);
            var frames = 0; Exception? failure = null;
            using var playback = new AnimatedImagePlayback(sources, location, new(8, 6), image =>
            {
                try { Reference(image, "expected/" + (name == "poster.png" ? "poster-" : "partial-") + frames % 4 + ".png",
                    "APNG transparent blend, partial region and disposal match reference composition: " + name + " #" + frames++); return true; }
                finally { image.Dispose(); }
            }, error => failure = error);
            Pump(playback.Completion, 15000);
            if (failure is not null) throw failure;
            Check(frames == 8, "APNG finite loops restart the canvas correctly");
        }
        var archive = Path.Combine(fixture, "animations.zip");
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
            foreach (var name in new[] { "01.gif", "02.webp", "03.apng", "04.avif" }) zip.CreateEntryFromFile(Path.Combine(fixture, name), name);
        foreach (var name in new[] { "01.gif", "02.webp", "03.apng", "04.avif" })
            Play(new(archive, name), 6, name == "04.avif", (image, index) => Check(Dominant(image) == index % 3,
                "Archive animation preserves frame order: " + name));

        var coverFolder = Directory.CreateDirectory(Path.Combine(fixture, "cover")).FullName;
        File.WriteAllBytes(Path.Combine(coverFolder, "01.gif"), gif);
        using (var loader = new VisibleThumbnailLoader(thumbnails))
        {
            var animated = new[] { "forever.gif", "02.webp", "03.apng", "04.avif" }.Select(name =>
                new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, name)), name, false, null))).ToArray();
            var folder = new FileEntry(new(ContentLocation.Local(coverFolder), "cover", true, null));
            var zip = new FileEntry(new(ContentLocation.Local(archive), "animations.zip", false, null));
            var still = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "still.gif")), "still.gif", false, null));
            var entries = animated.Concat(new[] { folder, zip, still }).ToArray();
            loader.SetVisible(entries);
            WaitUntil(() => entries.All(entry => entry.Thumbnail is not null), 15000);
            var firstFrames = entries.Select(entry => entry.Thumbnail).ToArray();
            Pump(Task.Delay(450));
            Check(entries.Select((entry, index) => ReferenceEquals(firstFrames[index], entry.Thumbnail)).All(same => same)
                && animated.All(entry => Dominant(entry.Thumbnail!) == 0),
                "All animated previews and folder/archive covers remain on their first frame without recurring updates");
            Pump(loader.PauseAsync());
            loader.Resume(); loader.SetVisible(entries);
            Pump(Task.Delay(150));
            Check(entries.Select((entry, index) => ReferenceEquals(firstFrames[index], entry.Thumbnail)).All(same => same),
                "File operation pause/resume retains static previews without starting players or reloading completed thumbnails");
            loader.Clear(); Pump(Task.Delay(100));
            Check(entries.All(entry => entry.Thumbnail is null),
                "Leaving the viewport releases preview images");
            foreach (var entry in entries) entry.Dispose();
        }
        var corrupt = File.ReadAllBytes(Path.Combine(fixture, "03.apng"));
        corrupt[corrupt.Length - 1] ^= 1;
        var corruptPath = Path.Combine(fixture, "bad-crc.apng"); File.WriteAllBytes(corruptPath, corrupt);
        var invalid = decoder.DecodeAsync(ContentLocation.Local(corruptPath), default); Pump(invalid);
        using (var image = invalid.Result) Check(FilePlaceholderPages.IsPlaceholder(image)
            && ContentDisplayIssues.Get(ContentLocation.Local(corruptPath), ContentDisplayScope.Reading) == "图片无法解析。",
            "APNG validates source chunk CRCs before publishing reconstructed pixels");
        var published = 0;
        var cancelledPlayback = new AnimatedImagePlayback(sources, ContentLocation.Local(Path.Combine(fixture, "forever.gif")), new(24, 16), image =>
            { published++; image.Dispose(); return true; });
        WaitUntil(() => published >= 2);
        cancelledPlayback.Dispose(); Pump(cancelledPlayback.Completion);
        var stoppedAt = published; Pump(Task.Delay(180));
        using (var exclusive = new FileStream(Path.Combine(fixture, "forever.gif"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(published == stoppedAt, "Stopped animation publishes no late frames and releases its local stream");
        if (!windowUi) return;
        // Portrait fixtures keep this test about two independent animation sessions.
        // The original wide fixtures above exercise every decoder and frame format.
        var portraits = Directory.CreateDirectory(Path.Combine(fixture, "portrait-pages")).FullName;
        using (var frames = new ImageMagick.MagickImageCollection(Path.Combine(fixture, "forever.gif")))
        {
            frames.Coalesce();
            foreach (var frame in frames) frame.Rotate(90);
            for (var page = 1; page <= 4; page++) frames.Write(Path.Combine(portraits, $"{page:00}.gif"));
        }
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")), new SortSettingsStore(Path.Combine(fixture, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumbs.json")), themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "playback.json")), windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Field(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        window.Show();
        try
        {
            Pump((Task)Call("OpenFilePath", Path.Combine(fixture, "forever.gif"))!);
            WaitUntil(() => Field("animatedFirstFrame") is Bitmap);
            var current = (Bitmap)Field("animatedFirstFrame")!;
            var reading = (ReadingSession)Field("reading")!; var index = reading.Index;
            WaitUntil(() => Field("animatedFirstFrame") is Bitmap frame && !ReferenceEquals(current, frame));
            Check(reading.Index == index && window.FindControl<Image>("PageImage")!.Source == Field("animatedFirstFrame"),
                "Reading advances animation frames without changing page number or starting page playback");
            Call("RotatePage", 90);
            WaitUntil(() => Field("animatedFirstFrame") is Bitmap && window.FindControl<Image>("PageImage")!.Source is RotatedPageImage);
            Check(true, "Animated reading continues through rotation and resolution reload");
            Pump((Task)Call("OpenFilePath", Path.Combine(portraits, "01.gif"))!);
            Call("PageLayoutClick", null, new Avalonia.Interactivity.RoutedEventArgs());
            WaitUntil(() => Field("animatedFirstFrame") is Bitmap && Field("animatedSecondFrame") is Bitmap);
            Check(window.FindControl<Image>("SecondPageImage")!.Source == Field("animatedSecondFrame"), "Both visible pages animate independently in double-page reading");
            Call("Move", 1);
            WaitUntil(() => Field("animatedFirstFrame") is Bitmap && Field("animatedSecondFrame") is Bitmap && !window.FindControl<LazyCat.Controls.PageTurnOverlay>("PageTurnEffect")!.IsVisible);
            Check(true, "Page turning replaces animation sessions without stale frames");
            Call("ShowFolderView"); Pump(Task.Delay(120));
            Check(Field("firstImageAnimation") is null && Field("secondImageAnimation") is null
                && Field("animatedFirstFrame") is null && Field("animatedSecondFrame") is null,
                "Returning to preview releases both reading animations and their frames");
            var grid = window.FindControl<LazyCat.Controls.FileGrid>("FileList")!;
            Check(!grid.GetVisualDescendants().OfType<Border>().Any(border => border.Classes.Contains("animation-badge")),
                "Preview grid contains no animation badges");
            using var preview = new RenderTargetBitmap(new PixelSize((int)grid.Bounds.Width, (int)grid.Bounds.Height), new Vector(96, 96));
            preview.Render(grid); preview.Save(Path.Combine(fixture, "preview-badges.png"));

            var comic = Path.Combine(fixture, "rapid-webp.cbz");
            using (var webpPages = ZipFile.Open(comic, ZipArchiveMode.Create))
                for (var page = 1; page <= 72; page++)
                    webpPages.CreateEntryFromFile(Path.Combine(fixture, "02.webp"), $"{page:00}.webp", CompressionLevel.NoCompression);
            var effects = window.FindControl<LazyCat.Controls.PageTurnOverlay>("PageTurnEffect")!;
            foreach (var style in new[] { PageTurnStyle.Paper, PageTurnStyle.Direct })
            {
                reading.DoublePage = false;
                Pump((Task)Call("ApplyReadingPreferencesAsync", new ReadingPreferences(Style: style))!);
                Pump((Task)Call("OpenFilePath", comic)!);
                Call("GoToReadingPage", 0);
                WaitUntil(() => reading.Index == 0 && Field("animatedFirstFrame") is Bitmap, 10000);
                for (var step = 0; step < 71; step++) { Call("Move", 1); Pump(Task.Delay(8)); }
                WaitUntil(() => reading.Index == 71 && !effects.IsVisible && Field("animatedFirstFrame") is Bitmap, 20000);
                Check(reading.Current?.Name == "72.webp", $"{style}: 71 rapid animated WebP turns reach the last archive page");
                for (var step = 0; step < 7; step++) { Call("Move", -1); Pump(Task.Delay(8)); }
                WaitUntil(() => reading.Index == 64 && !effects.IsVisible && Field("animatedFirstFrame") is Bitmap
                    && Field("pageTurnPending") is false, 15000);
                Check(reading.Current?.Name == "65.webp", $"{style}: seven rapid reverse turns reach the expected WebP page");
            }
            Call("Move", 1);
            window.Close();
            WaitUntil(() => !window.IsVisible && Field("firstImageAnimation") is null && !effects.IsVisible, 10000);
            Check(true, "Closing the reader during a WebP turn releases the renderer");
        }
        finally { if (window.IsVisible) window.Close(); Pump(Task.Delay(100)); }
    }

    private static void CheckInterruptedWebp(byte[] encoded)
    {
        if (OperatingSystem.IsWindows())
            CheckReader((stream, token) => StreamImageDecoder.Decode(stream, true, new(24, 16), token, out _, name: "page.webp"), "Archive page");
        CheckReader((stream, token) => new SkiaAnimationDecoder(stream, true, token), "Animated WebP");

        void CheckReader(Func<Stream, CancellationToken, IDisposable> open, string label)
        {
            var before = ResourceBudget.Shared.Snapshot().GetValueOrDefault("webp-encoded-image");
            using var cancellation = new CancellationTokenSource();
            using var canceledRead = new InterruptedWebpStream(encoded, cancellation);
            try
            {
                using var result = open(canceledRead, cancellation.Token);
                throw new Exception("A canceled WebP read returned a result.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            { Check(canceledRead.BodyRequested, label + " can cancel during the encoded body without entering native decode"); }

            using var truncatedRead = new InterruptedWebpStream(encoded, null);
            try
            {
                using var result = open(truncatedRead, default);
                throw new Exception("A short WebP read returned a result.");
            }
            catch (EndOfStreamException)
            { Check(truncatedRead.BodyRequested, label + " reports a short encoded read without a native failure"); }

            Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("webp-encoded-image") == before,
                label + " releases encoded memory after cancellation or a short read");
        }
    }

    private sealed class InterruptedWebpStream(byte[] encoded, CancellationTokenSource? cancellation)
        : MemoryStream(encoded, 0, encoded.Length, writable: false, publiclyVisible: true)
    {
        public bool BodyRequested { get; private set; }

        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, ReadLength(count));

        public override int Read(Span<byte> buffer)
        {
            var count = (int)Math.Min(ReadLength(buffer.Length), Length - Position);
            GetBuffer().AsSpan((int)Position, count).CopyTo(buffer);
            Position += count;
            return count;
        }

        private int ReadLength(int count)
        {
            if (BodyRequested) return 0;
            if (count <= 64) return count;
            BodyRequested = true;
            cancellation?.Cancel();
            return 16;
        }
    }
}
