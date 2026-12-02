using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckMixedPages(string fixture)
    {
        Check(MixedReadingLayout.Classify(new(75, 100)) == ReadingPageKind.Portrait
            && MixedReadingLayout.Classify(new(74, 100)) == ReadingPageKind.Portrait
            && MixedReadingLayout.Classify(new(76, 100)) == ReadingPageKind.Wide
            && MixedReadingLayout.Classify(new(100, 100)) == ReadingPageKind.Wide,
            "The 0.75 threshold includes equality as portrait and treats wider images/squares as independent spreads");
        Check(MixedReadingLayout.Classify(new(100, 200), true) == ReadingPageKind.Placeholder,
            "Placeholder classification overrides a portrait-shaped bitmap");
        var orientedFile = Path.Combine(fixture, "orientation.jpg");
        using (var encoded = new ImageMagick.MagickImage(ImageMagick.MagickColors.Red, 80, 200))
        {
            var exif = new ImageMagick.ExifProfile();
            exif.SetValue(ImageMagick.ExifTag.Orientation, (ushort)6);
            encoded.SetProfile(exif); encoded.Orientation = ImageMagick.Orientation.RightTop; encoded.Write(orientedFile);
        }
        var orientationRead = new ImagePageDecoder(new ContentSources(new LocalContentSource()))
            .DecodeAsync(ContentLocation.Local(orientedFile), default, new(100, 100));
        Pump(orientationRead);
        using (var oriented = orientationRead.Result)
        {
            Check(DecodedPageInfo.Size(oriented) == new ReadingImageSize(200, 80)
                && oriented.PixelSize.Width > oriented.PixelSize.Height
                && MixedReadingLayout.Classify(DecodedPageInfo.Size(oriented)) == ReadingPageKind.Wide,
                "Grouping and decoded pixels both respect EXIF orientation before applying the 0.75 threshold");
        }
        var kinds = new[] { ReadingPageKind.Portrait, ReadingPageKind.Portrait, ReadingPageKind.Wide,
            ReadingPageKind.Portrait, ReadingPageKind.Wide, ReadingPageKind.Portrait, ReadingPageKind.Portrait,
            ReadingPageKind.Placeholder, ReadingPageKind.Portrait, ReadingPageKind.Placeholder,
            ReadingPageKind.Portrait, ReadingPageKind.Portrait };
        var items = Enumerable.Range(0, kinds.Length).Select(i => new ContentItem(
            new ContentLocation(Path.Combine(fixture, "core.zip"), $"{(i == 11 ? "chapter2" : "chapter1")}/{i:00}.png"), $"{i:00}.png", false, null)).ToArray();
        var layout = new MixedReadingLayout(items);
        var calls = new List<int>();
        Task<ReadingPageKind> Kind(int i, CancellationToken token) { calls.Add(i); return Task.FromResult(kinds[i]); }
        ReadingGroup Resolve(MixedReadingLayout plan, int i, int direction = 1)
        { var task = plan.ResolveAsync(i, direction, Kind, default); Pump(task); return task.Result; }
        var expected = new[] { new ReadingGroup(0, 2), new(2, 1), new(3, 1), new(4, 1), new(5, 2),
            new(7, 1), new(8, 1), new(9, 1), new(10, 1), new(11, 1) };
        foreach (var group in expected) Check(Resolve(layout, group.Start) == group, $"Mixed metadata group {group.Start}/{group.Count}");
        var readCount = calls.Count;
        foreach (var group in expected.Reverse()) Check(Resolve(layout, group.End, -1) == group, "Backward traversal retains established group boundaries");
        Check(calls.Count == readCount, "Reverse traversal uses metadata without rereading image content");
        var jump = new MixedReadingLayout(items); jump.Anchor(5, true);
        calls.Clear();
        Check(Resolve(jump, 5) == new ReadingGroup(5, 1) && calls.SequenceEqual(new[] { 5 }), "Jump first page stands alone without scanning earlier pages");
        Check(Resolve(jump, 6) == new ReadingGroup(6, 1) && !calls.Contains(4), "Post-jump pairing stops at a placeholder");
        Check(Resolve(jump, 4, -1) == new ReadingGroup(4, 1) && Resolve(jump, 3, -1) == new ReadingGroup(3, 1),
            "Previously unvisited pages before a jump resolve backward without crossing the anchor");
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            try { Pump(new MixedReadingLayout(items).ResolveAsync(0, 1, Kind, cancel.Token)); throw new Exception("Cancelled grouping completed"); }
            catch (OperationCanceledException) { Check(true, "Cancelled group resolution cannot publish a group"); }
        }
        using (var cancel = new CancellationTokenSource())
        {
            var stale = new MixedReadingLayout(items);
            var release = new TaskCompletionSource<ReadingPageKind>();
            var pending = stale.ResolveAsync(0, 1, (_, _) => release.Task, cancel.Token);
            cancel.Cancel(); release.SetResult(ReadingPageKind.Portrait);
            try { Pump(pending); throw new Exception("Late classification completed"); }
            catch (OperationCanceledException) { Check(!stale.IsResolved(0), "A decoder that finishes after cancellation cannot publish stale grouping"); }
        }
        var isolated = new ReadingSession { MixedPages = true, DoublePage = true };
        isolated.Open(new ContentLocation(items[0].Location.FilePath, ""), items);
        var originalPlan = isolated.MixedLayout;
        isolated.RestartPairingAt(1); isolated.MoveTo(1);
        Check(originalPlan != isolated.MixedLayout && isolated.Group == new ReadingGroup(1, 1), "Explicit jump creates a fresh pairing anchor while retaining source identity");

        var images = Directory.CreateDirectory(Path.Combine(fixture, "images")).FullName;
        for (var i = 0; i < kinds.Length; i++)
        {
            var path = Path.Combine(images, $"{i:00}.png");
            if (kinds[i] == ReadingPageKind.Placeholder) { File.WriteAllText(path, "damaged image"); continue; }
            using var pixels = new SkiaSharp.SKBitmap(kinds[i] == ReadingPageKind.Wide ? 240 : i == 0 ? 136 : i == 1 ? 146 : 120, 200);
            pixels.Erase(new SkiaSharp.SKColor((byte)(i * 17), 100, 180));
            using var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var output = File.Create(path); data.SaveTo(output);
        }
        var archive = Path.Combine(fixture, "mixed.zip");
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
        {
            for (var i = 0; i < kinds.Length; i++)
            {
                var member = $"{(i == 11 ? "chapter2" : "chapter1")}/{i:00}{(i == 9 ? ".txt" : ".png")}";
                zip.CreateEntryFromFile(Path.Combine(images, $"{i:00}.png"), member);
            }
        }
        foreach (var zipped in new[] { false, true })
        {
            var settings = Directory.CreateDirectory(Path.Combine(fixture, zipped ? "zip-settings" : "local-settings")).FullName;
            var window = new MainWindow(new RecentFilesStore(Path.Combine(settings, "recent.json")),
                sortSettings: new SortSettingsStore(Path.Combine(settings, "sort.json")),
                thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(settings, "thumbs.json")),
                themeSettings: new ThemeSettingsStore(Path.Combine(settings, "theme.json")),
                playbackSettings: new PlaybackSettingsStore(Path.Combine(settings, "playback.json")),
                windowSettings: new WindowSettingsStore(Path.Combine(settings, "window.json")))
                { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
            window.Show();
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            object? Get(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
            object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
            var session = (ReadingSession)Get("reading")!;
            var first = window.FindControl<Image>("PageImage")!;
            var second = window.FindControl<Image>("SecondPageImage")!;
            void WaitPage(int index, int end)
            {
                try { WaitUntil(() => Get("displayedPageNumbers") is ValueTuple<int, int, int, int> shown
                    && shown.Item1 == index && shown.Item3 == end
                    && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
                    && !window.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible); }
                catch
                {
                    Console.WriteLine($"Mixed timeout zipped={zipped} expected={index}–{end} index={session.Index} group={session.Group} displayed={Get("displayedPageNumbers")} loading={window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible} effect={window.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible} request={Get("pageRequest")}");
                    throw;
                }
                Layout(window, 1100, 800);
            }
            try
            {
                Pump((Task)Call("OpenFilePath", zipped ? archive : Path.Combine(images, "00.png"))!); WaitPage(0, 0);
                Call("PageLayoutClick", null, new Avalonia.Interactivity.RoutedEventArgs()); WaitPage(0, 1);
                Check(second.IsVisible && session.DoublePage, "Double-page mode pairs two portrait files for local and archive sources");
                var plan = session.MixedLayout;
                var reader = window.FindControl<Grid>("ReaderArea")!;
                var viewer = window.FindControl<ScrollViewer>("ImageViewer")!;
                double ReaderCenter() => viewer.TranslatePoint(default, reader)!.Value.X + viewer.Viewport.Width / 2;
                double Spine()
                {
                    var left = Grid.GetColumn(first) == 0 ? first : second;
                    var right = Grid.GetColumn(first) == 0 ? second : first;
                    return (left.TranslatePoint(default, reader)!.Value.X + left.Bounds.Width
                        + right.TranslatePoint(default, reader)!.Value.X) / 2;
                }
                void Panels(bool tree, bool properties)
                {
                    if (window.FindControl<Control>("Sidebar")!.IsVisible != tree)
                        Call("ToggleSidebarClick", null, new Avalonia.Interactivity.RoutedEventArgs());
                    if (window.FindControl<Control>("PropertiesSidebar")!.IsVisible != properties)
                        Call("TogglePropertiesClick", null, new Avalonia.Interactivity.RoutedEventArgs());
                    Layout(window, 1100, 800); Pump(Task.Delay(250)); WaitPage(0, 1);
                }
                foreach (var rtl in new[] { false, true })
                {
                    if (session.RightToLeft != rtl)
                    { Call("ReadingDirectionClick", null, new Avalonia.Interactivity.RoutedEventArgs()); WaitPage(0, 1); }
                    foreach (var panels in new[] { (true, true), (false, true), (true, false), (false, false) })
                    {
                        Panels(panels.Item1, panels.Item2);
                        Check(Math.Abs(Spine() - ReaderCenter()) < 1
                            && Math.Abs(first.Height - second.Height) < 1
                            && Math.Abs(first.Width / first.Height - 0.68) < 0.001
                            && Math.Abs(second.Width / second.Height - 0.73) < 0.001
                            && session.MixedLayout == plan && session.Index == 0,
                            $"Unequal 0.68/0.73 pages keep their aspect ratios and centered spine with tree={panels.Item1}, properties={panels.Item2}, RTL={rtl} (spine={Spine()}, center={ReaderCenter()}, first={first.Bounds}, second={second.Bounds}, viewport={viewer.Viewport}, reader={reader.Bounds})");
                    }
                }
                Panels(true, true);
                // Explicitly constrain the viewport: the normal 1280px minimum fits this spread.
                reader.Width=800;Layout(window,1100,800);
                Call("SelectZoomMode", ReadingZoomMode.FitHeight); WaitPage(0, 1);
                WaitUntil(() => Math.Abs(Spine() - ReaderCenter()) < 1);
                Console.WriteLine($"MIXED heightfit offset={viewer.Offset} extent={viewer.Extent} viewport={viewer.Viewport} spine={Spine()} center={ReaderCenter()}");
                Check(viewer.Extent.Width>viewer.Viewport.Width && viewer.Offset.X > 0 && Math.Abs(Spine() - ReaderCenter()) < 1,
                    "An oversized height-fit spread starts at its centered spine instead of a reading-direction edge");
                Panels(true, false);
                Check(Math.Abs(Spine() - ReaderCenter()) < 1 && session.MixedLayout == plan,
                    "Hiding properties recenters an oversized spread without changing the current pair");
                reader.Width=double.NaN;
                Call("SelectZoomMode", ReadingZoomMode.FitWindow); WaitPage(0, 1);
                Panels(false, false);
                var spineEffect = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
                Call("Move", 1);
                WaitUntil(() => spineEffect.IsVisible && spineEffect.ContentReady && spineEffect.Progress > 0.1 && spineEffect.Progress < 0.9);
                Check(Math.Abs(spineEffect.Spine - ReaderCenter()) < 1
                    && Math.Abs((spineEffect.IncomingLeftBounds.Right + spineEffect.IncomingRightBounds.Left) / 2 - ReaderCenter()) < 1,
                    "Unequal-pair outgoing and wide incoming animation use the same centered spine");
                Call("ToggleSidebarClick", null, new Avalonia.Interactivity.RoutedEventArgs());
                Call("TogglePropertiesClick", null, new Avalonia.Interactivity.RoutedEventArgs());
                Layout(window, 1100, 800); Pump(Task.Delay(250)); WaitPage(2, 2);
                Check(!spineEffect.IsVisible && session.MixedLayout == plan
                    && Math.Abs(first.TranslatePoint(default, reader)!.Value.X + first.Bounds.Width / 2 - ReaderCenter()) < 1,
                    "Showing both panels during a turn settles the requested wide page at the new reader center without regrouping");
                Call("Move", -1); WaitPage(0, 1);
                Call("ReadingDirectionClick", null, new Avalonia.Interactivity.RoutedEventArgs()); WaitPage(0, 1);
                Check(Math.Abs(Spine() - ReaderCenter()) < 1, "Returning to the unequal pair retains the centered spine after the reader area changes");
                using (var preview = new RenderTargetBitmap(new PixelSize(1100, 800)))
                { preview.Render((Control)window.Content!); preview.Save(Path.Combine(fixture, zipped ? "zip-fixed-spine.png" : "local-fixed-spine.png")); }
                Call("Move", 1); WaitPage(2, 2);
                Check(!second.IsVisible && !window.FindControl<Border>("VacantPage")!.IsVisible && session.DoublePage,
                    "Wide image occupies one full spread without changing the double-page preference");
                Call("Move", 1); WaitPage(3, 3);
                var vacant = window.FindControl<Border>("VacantPage")!;
                Check(vacant.IsVisible && Grid.GetColumn(first) == 0 && Math.Abs(first.Width - vacant.Width) < 1,
                    "Lone portrait reserves an equal blank page and occupies the LTR side");
                Check(vacant.Background is Avalonia.Media.ISolidColorBrush brush && brush.Color == Avalonia.Media.Colors.White
                    && Math.Abs(first.Height - vacant.Height) < 1,
                    "The vacant side is an equal-height white page, not an empty transparent slot");
                Call("ReadingDirectionClick", null, new Avalonia.Interactivity.RoutedEventArgs()); WaitPage(3, 3);
                Check(Grid.GetColumn(first) == 1 && Grid.GetColumn(vacant) == 0 && session.MixedLayout == plan,
                    "Reading direction mirrors the lone page without rebuilding its group");
                Call("SelectZoomMode", ReadingZoomMode.FitWidth); WaitPage(3, 3);
                Check(session.MixedLayout == plan && session.Group == new ReadingGroup(3, 1), "Zoom retains mixed grouping");
                Call("SelectZoomMode", ReadingZoomMode.FitWindow); WaitPage(3, 3);
                using (var preview = new RenderTargetBitmap(new PixelSize(1100, 800)))
                { preview.Render((Control)window.Content!); preview.Save(Path.Combine(fixture, zipped ? "zip-lone-rtl.png" : "local-lone-rtl.png")); }
                Call("ReadingDirectionClick", null, new Avalonia.Interactivity.RoutedEventArgs()); WaitPage(3, 3);
                Call("Move", 1);
                var effect = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
                WaitUntil(() => effect.IsVisible && effect.ContentReady && effect.Progress > 0.1 && effect.Progress < 0.9);
                Check(effect.CurrentRight is { Image: null } blank && blank.Bounds.Width > 0
                    && effect.IncomingTwoLeaves && ReferenceEquals(effect.IncomingLeft, effect.IncomingRight)
                    && effect.IncomingLeftRegion?.Right == effect.IncomingRightRegion?.Left && effect.FixedGeometry,
                    "Lone-page white partner participates in a double-page turn and the incoming wide halves share one bitmap");
                using (var preview = new RenderTargetBitmap(new PixelSize(1100, 800)))
                { preview.Render((Control)window.Content!); preview.Save(Path.Combine(fixture, zipped ? "zip-mixed-turn.png" : "local-mixed-turn.png")); }
                WaitPage(4, 4);
                Call("Move", 1); WaitPage(5, 6);
                Call("Move", -1); WaitPage(4, 4);
                Call("Move", -1); WaitPage(3, 3);
                Check(session.Group == new ReadingGroup(3, 1), "Reverse UI navigation retains the same mixed group");
                Call("GoToReadingPage", 5); WaitPage(5, 5);
                Check(vacant.IsVisible && session.MixedLayout != plan, "Jump first page becomes an isolated portrait with a new pairing anchor");
                Call("Move", 1); WaitPage(6, 6);
                Call("Move", 1); WaitPage(7, 7);
                Check(FilePlaceholderPages.IsPlaceholder((Bitmap?)Get("bitmap")) && !vacant.IsVisible,
                    "Damaged image occupies an independent centered placeholder group");
                Call("Move", 1); WaitPage(8, 8);
                Call("Move", 1); WaitPage(9, 9);
                Check(!vacant.IsVisible && !second.IsVisible, "Non-image or damaged file cannot pair with adjacent portraits");
                Call("Move", 1); WaitPage(10, zipped ? 10 : 11);
                Check(session.Group.Count == (zipped ? 1 : 2), "Archive folder boundary prevents pairing while same local folder can pair");
                Call("GoToReadingPage", 0); WaitPage(0, 0);
                Call("Move", 1); Call("Move", 1); Call("Move", 1);
                // Jump anchor: [0] [1] [2] [3] because 2 and 4 are wide.
                WaitPage(3, 3);
                Check(session.Index == 3, "Three rapid accepted inputs advance exactly three groups from the jump anchor");
                Call("PageLayoutClick", null, new Avalonia.Interactivity.RoutedEventArgs()); WaitPage(3, 3);
                var retained = session.MixedLayout;
                Call("RotatePage", 90); WaitPage(3, 3);
                Check(session.MixedLayout == retained && session.MixedLayout!.GroupAt(3) == new ReadingGroup(3, 1),
                    "Temporary rotation in single-page mode preserves the resolved mixed-page groups");
                Call("PageLayoutClick", null, new Avalonia.Interactivity.RoutedEventArgs()); WaitPage(3, 3);
                Check(vacant.IsVisible && session.MixedLayout == retained, "Returning to double-page mode restores the existing grouping and white partner");
                var cache = (ReadingPageCache?)Get("pageCache");
                Check(cache is null || cache.Count <= 6 && cache.CachedBytes <= 128L * 1024 * 1024,
                    "Mixed layout retains the existing bounded pixel cache");
                Call("PageLayoutClick", null, new Avalonia.Interactivity.RoutedEventArgs()); WaitPage(3, 3);
                foreach (var rtl in new[] { false, true })
                {
                    if (session.RightToLeft != rtl)
                    { Call("ReadingDirectionClick", null, new Avalonia.Interactivity.RoutedEventArgs()); WaitPage(3, 3); }
                    Call("Move", 1);
                    WaitUntil(() => effect.IsVisible && effect.ContentReady && effect.Progress > 0.1 && effect.Progress < 0.9);
                    Check(effect.IncomingTwoLeaves && ReferenceEquals(effect.IncomingLeft, effect.IncomingRight)
                        && effect.IncomingLeftRegion?.Right == effect.IncomingRightRegion?.Left,
                        "Single-page incoming wide image splits into two source regions sharing the same bitmap in both directions");
                    WaitPage(4, 4);
                    Check(!session.DoublePage && session.Group == new ReadingGroup(4, 1) && !second.IsVisible && !vacant.IsVisible,
                        "Single-page wide-image animation preserves one logical page and the complete resting image");
                    var wideBounds = new Rect(first.TranslatePoint(default, window.FindControl<Grid>("ReaderArea")!)!.Value, first.Bounds.Size);
                    Call("Move", -1);
                    WaitUntil(() => effect.IsVisible && effect.ContentReady && effect.Progress > 0.1 && effect.Progress < 0.9);
                    Check(effect.CurrentRight is { } half && ReferenceEquals(effect.CurrentLeft.Image, half.Image)
                        && Math.Abs(effect.Spine - wideBounds.Center.X) < 1
                        && effect.CurrentLeft.SourceRegion.Right == half.SourceRegion.Left,
                        "Single-page outgoing wide image binds at its center and shares its pixels across both turning halves");
                    using (var preview = new RenderTargetBitmap(new PixelSize(1100, 800)))
                    { preview.Render((Control)window.Content!); preview.Save(Path.Combine(fixture, $"{(zipped ? "zip" : "local")}-single-wide-{rtl}.png")); }
                    WaitPage(3, 3);
                }
            }
            finally { window.Close(); }
        }
        CheckMixedPageCancellation(fixture, images);
    }

    private static void CheckMixedPageCancellation(string fixture, string images)
    {
        var settings = Directory.CreateDirectory(Path.Combine(fixture, "delayed-settings")).FullName;
        var decoder = new HeldTurnDecoder();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(settings, "recent.json")), pageDecoder: decoder,
            sortSettings: new SortSettingsStore(Path.Combine(settings, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(settings, "thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(settings, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(settings, "playback.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(settings, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        var session = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
        void WaitPage(int index, int end) => WaitUntil(() =>
            typeof(MainWindow).GetField("displayedPageNumbers", flags)!.GetValue(window) is ValueTuple<int, int, int, int> shown
            && shown.Item1 == index && shown.Item3 == end && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
            && !window.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible);
        try
        {
            session.DoublePage = true;
            Pump((Task)Call("OpenFilePath", Path.Combine(images, "00.png"))!); WaitPage(0, 1);
            decoder.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Call("Move", 1); Call("Move", 1);
            Pump(Task.Delay(320));
            Check(session.Index == 2 && window.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible,
                "Unknown group dimensions wait on a bounded read while the turn reaches its waiting sheet");
            Call("GoToReadingPage", 5);
            Check(session.Index!=5,"Mixed-page turns reject an interactive absolute jump while classification is pending");
            // Exercise producer cancellation through forced lifecycle cleanup;
            // ordinary navigation now obeys the interaction lock.
            Call("CancelMixedNavigation");Call("CancelPageLoad");Call("GoToReadingPage",5);
            decoder.Release.SetResult(); WaitPage(5, 5);
            Pump(Task.Delay(350));
            Check(session.Index == 5 && session.Group == new ReadingGroup(5, 1),
                "Forced mixed cleanup rejects the abandoned group's late completion before fresh navigation");
            Call("GoToReadingPage", 0); WaitPage(0, 0);
            decoder.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Call("Move", 1); Call("Move", 1); Call("Move", 1);
            Pump(Task.Delay(320));
            decoder.Release.SetResult(); WaitPage(3, 3);
            Pump(Task.Delay(350));
            Check(session.Index == 3, "Delayed metadata preserves all three input moves without extra advancement after release");
            decoder.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Call("Move", 1); Call("Move", 1);
            Call("ShowFolderView");
            Check(window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,"Mixed-page turns reject an interactive return while work is pending");
            Call("CancelMixedNavigation");Call("CancelPageLoad");Call("ShowFolderView");decoder.Release.SetResult(); Pump(Task.Delay(400));
            Check(!window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible && window.FindControl<FileGrid>("FileList")!.IsVisible,
                "Forced lifecycle cleanup cancels delayed classification and queued reading commands");
        }
        finally { window.Close(); }
    }
}
