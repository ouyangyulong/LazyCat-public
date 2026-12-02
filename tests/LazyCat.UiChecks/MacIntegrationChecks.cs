using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

internal static partial class Program
{
    private static void CheckMacIntegration(string fixture)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        Directory.CreateDirectory(fixture); WritePropertyFixtures(fixture);
        var observed = Directory.CreateDirectory(Path.Combine(fixture, "watched")).FullName;
        var notices = 0;
        using (var watcher = new DirectoryChangesMonitor(observed, () => Interlocked.Increment(ref notices)))
        {
            for (var index = 0; index < 12; index++) File.WriteAllText(Path.Combine(observed, $"{index}.txt"), "sample");
            WaitUntil(() => Volatile.Read(ref notices) > 0, 6000);
            Pump(Task.Delay(500));
            Check(notices < 12, "Directory event bursts coalesce instead of refreshing once per file");
            var before = notices;
            File.Move(Path.Combine(observed, "0.txt"), Path.Combine(observed, "renamed.txt"));
            WaitUntil(() => Volatile.Read(ref notices) > before, 6000);
            Check(true, "A real macOS rename invalidates the observed directory");
        }
        var stopped = notices;
        File.WriteAllText(Path.Combine(observed, "after-close.txt"), "sample"); Pump(Task.Delay(500));
        Check(notices == stopped, "Closing a directory watcher suppresses later changes");
        CheckVolumeWakeup();
        CheckDirectoryRefresh(fixture);
        CheckNativeImageInput(fixture);
        CheckRemovedPdfCommands(fixture);
        CheckSearch(fixture);
    }

    private static void CheckVolumeWakeup()
    {
        var reads = 0; var applied = 0;
        using (var monitor = new BrowserLocationsMonitor([], () => { Interlocked.Increment(ref reads); return []; }, _ => applied++))
        {
            monitor.Start(); NativeVolumePost.Post();
            WaitUntil(() => Volatile.Read(ref reads) > 0, 5000);
            var count = reads; Pump(Task.Delay(2300));
            Check(reads == count, "Native volume notification wakes the monitor without normal two-second polling");
        }
        var stopped = reads; NativeVolumePost.Post(); Pump(Task.Delay(200));
        Check(reads == stopped && applied == 0, "Removing volume observers suppresses callbacks and unchanged positions do not update UI");
    }

    private static void CheckDirectoryRefresh(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "live-view")).FullName;
        File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(area, "first.bmp"));
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent-live.json")),
            new SortSettingsStore(Path.Combine(fixture, "sort-live.json")), locationProvider: () => [])
            { Opacity = 0, ShowInTaskbar = false, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null, [typeof(string), typeof(string)], null)!;
        List<FileEntry> Entries() => (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!;
        try
        {
            Pump((Task)open.Invoke(window, [area, null])!);
            var original = Entries().Single(); var grid = window.FindControl<LazyCat.Controls.FileGrid>("FileList")!;
            grid.Select(original);
            File.Copy(Path.Combine(area, "first.bmp"), Path.Combine(area, "new.bmp"));
            WaitUntil(() => Entries().Any(entry => entry.Name == "new.bmp"), 10000);
            Check(ReferenceEquals(Entries().Single(entry => entry.Name == "first.bmp"), original)
                && grid.SelectedEntry == original, "External creation updates the grid while retaining unchanged entry and selection");
            File.Delete(Path.Combine(area, "new.bmp"));
            WaitUntil(() => Entries().Count == 1, 10000);
            Check(grid.SelectedEntry == original, "External deletion preserves the remaining selection");
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [Path.Combine(area, "first.bmp")])!);
            File.Copy(Path.Combine(area, "first.bmp"), Path.Combine(area, "deferred.bmp"));
            Pump(Task.Delay(700));
            Check(Entries().Count == 1, "Reading retains its established directory snapshot during external changes");
            Pump((Task)typeof(MainWindow).GetMethod("ReturnFromReading", flags)!.Invoke(window, null)!);
            WaitUntil(() => Entries().Count == 2, 10000);
            Check(true, "Deferred directory changes apply automatically after returning to the grid");
        }
        finally { window.Close(); }
    }

    private static void CheckNativeImageInput(string fixture)
    {
        using var source = new SkiaSharp.SKBitmap(512, 256);
        var random = new Random(42);
        for (var y = 0; y < source.Height; y++)
        for (var x = 0; x < source.Width; x++) source.SetPixel(x, y, new SkiaSharp.SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
        using var encoded = source.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        using var input = new MemoryStream(encoded.ToArray());
        var decoder = typeof(ImagePageDecoder).Assembly.GetType("LazyCat.Services.MacImageSourceDecoder")!;
        var arguments = new object?[] { input, false, new PageDecodeSize(128, 96), 0, CancellationToken.None, null, null };
        Check((bool)decoder.GetMethod("TryDecode", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, arguments)!,
            "ImageIO decodes a real stream without an extension or temporary file");
        using var bitmap = (Avalonia.Media.Imaging.Bitmap)arguments[5]!;
        Check(encoded.Size > 65536 && bitmap.PixelSize == new PixelSize(128, 64)
            && (ReadingImageSize)arguments[6]! == new ReadingImageSize(512, 256) && input.Position == 0,
            "System stream reads beyond 64 KiB retain full content, bounded raster size and original dimensions");
    }

    private static void CheckRemovedPdfCommands(string fixture)
    {
        var path = Path.Combine(fixture, "commands.pdf"); File.WriteAllBytes(path, MakeNativeTextPdf());
        var hash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent-commands.json")), locationProvider: () => [])
            { Opacity = 0, ShowInTaskbar = false, Position = new PixelPoint(-20000, -20000) };
        window.Show(); const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [path])!, 30000);
            WaitUntil(() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible, 10000);
            Check(window.FindControl<MenuItem>("SpaceAnalysisMenu") is null && typeof(MainWindow).Assembly.GetType("LazyCat.SpaceAnalysisWindow") is null,
                "Removed space analysis has neither a menu nor an owned utility window type");
            var menu = window.FindControl<MenuItem>("TextFindMenu")!;
            Check(!menu.IsEnabled && menu.InputGesture is null, "PDF find stays off the main menu and Command/Ctrl+F");
            void PressFind()
            {
                foreach (var modifier in new[] { Avalonia.Input.KeyModifiers.Meta, Avalonia.Input.KeyModifiers.Control })
                {
                    var key = new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                        Key = Avalonia.Input.Key.F, KeyModifiers = modifier, Source = window };
                    typeof(MainWindow).GetMethod("OnGlobalKeyDown", flags)!.Invoke(window, [window, key]);
                }
                Pump(Task.Delay(100));
            }
            PressFind();
            Check(!window.OwnedWindows.Any() && ((ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!).Index == 0,
                "Command/Ctrl+F on a PDF does not open a window or change the reading page");
            var text = Path.Combine(fixture, "commands.txt"); File.WriteAllText(text, "Text reading and menu find remain available.");
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [text])!, 30000);
            PressFind();
            var view = window.FindControl<LazyCat.Controls.TextReaderView>("TextView")!;
            Check(!menu.IsVisible && menu.InputGesture is null && !view.FindVisible,
                "TXT keeps find off the main menu and Command/Ctrl+F");
            var target = typeof(MainWindow).GetMethod("CurrentOperationTarget", flags)!.Invoke(window, null);
            var area = window.FindControl<Grid>("ReaderArea")!;
            typeof(MainWindow).GetMethod("ShowFileContextMenu", flags)!.Invoke(window, [area, target]);
            area.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "页面内查找"))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            area.ContextMenu.Close();
            Check(view.FindVisible, "TXT offers in-page search from the reading context menu");
            view.HideFind();
        }
        finally { foreach (var child in window.OwnedWindows.ToArray()) child.Close(); window.Close(); }
        Check(hash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))), "Removing PDF text commands does not modify the PDF source");
    }

    private static byte[] MakeNativeTextPdf()
    {
        string Stream(string text) => $"<< /Length {text.Length} >>\nstream\n{text}endstream";
        var objects = new[] { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << /Font << /F1 7 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << /Font << /F1 7 0 R >> >> /Contents 6 0 R >>",
            Stream("BT /F1 18 Tf 30 300 Td (Hello Book) Tj ET\n"), Stream("BT /F1 18 Tf 30 300 Td (Second page) Tj ET\n"),
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>" };
        var pdf = new StringBuilder("%PDF-1.4\n"); var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++) { offsets.Add(pdf.Length); pdf.Append($"{index + 1} 0 obj\n{objects[index]}\nendobj\n"); }
        var xref = pdf.Length; pdf.Append($"xref\n0 8\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:0000000000} 00000 n \n");
        pdf.Append($"trailer\n<< /Size 8 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    private static class NativeVolumePost
    {
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        public static void Post()
        {
            var workspace = Send(Class("NSWorkspace"), Sel("sharedWorkspace"));
            var name = Text(Class("NSString"), Sel("stringWithUTF8String:"), "NSWorkspaceDidMountNotification");
            PostName(Send(workspace, Sel("notificationCenter")), Sel("postNotificationName:object:"), name, IntPtr.Zero);
        }
        [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern IntPtr Class(string name);
        [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern IntPtr Sel(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr value, IntPtr selector);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Text(IntPtr value, IntPtr selector, string text);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void PostName(IntPtr value, IntPtr selector, IntPtr name, IntPtr source);
    }

    private static void CheckQuickLookPanel(Window window, string fixture)
    {
        static bool Toggle(MacQuickLookPreview preview,IReadOnlyList<ContentLocation> locations)
        {var task=preview.ToggleAsync(locations);Pump(task);return task.GetAwaiter().GetResult();}
        Directory.CreateDirectory(Path.Combine(fixture, "quicklook.app"));
        File.WriteAllBytes(Path.Combine(fixture, "quicklook.pdf"), MakeNativeTextPdf());
        using (var pixels = new SkiaSharp.SKBitmap(120, 80))
        {
            pixels.Erase(SkiaSharp.SKColors.Blue);
            using var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            File.WriteAllBytes(Path.Combine(fixture, "quicklook.mov"), MakeThumbnailMovie(encoded.ToArray()));
        }
        using (var native = new MacQuickLookPreview(window))
        {
            Check(Toggle(native,[ContentLocation.Local(Path.Combine(fixture, "dimensions.bmp")),
                ContentLocation.Local(Path.Combine(fixture, "quicklook.pdf")), ContentLocation.Local(Path.Combine(fixture, "quicklook.mov")),
                ContentLocation.Local(Path.Combine(fixture, "quicklook.app")),
                ContentLocation.Local(Path.Combine(fixture, "notes.txt"))]), "Quick Look accepts control from LazyCat's actual responder chain");
            using (var loop = new CancellationTokenSource(1000)) Dispatcher.UIThread.MainLoop(loop.Token);
            Check(native.IsVisible && native.ItemCount == 4, "The system panel accepts images, PDF, video and atomic packages while excluding missing paths");
            Check(Toggle(native,[]) && !native.IsVisible, "Toggling the visible panel closes Quick Look without opening the file");
            Check(!Toggle(native,[ContentLocation.Local(Path.Combine(fixture, "absent.png"))]),
                "An unavailable preview target does not enter the system panel");
        }
        using (var again = new MacQuickLookPreview(window))
        {
            Check(Toggle(again,[ContentLocation.Local(Path.Combine(fixture, "dimensions.bmp"))]),
                "Disposal releases preview ownership and allows a later controller");
            again.Close();
        }
    }

    private sealed class QuickLookProbeApp : App
    {
        public static string Fixture = "";
        protected override MainWindow CreateMainWindow() => new(new RecentFilesStore(Path.Combine(Fixture, "quicklook-recent.json")), locationProvider: () => []);
        public override void OnFrameworkInitializationCompleted()
        {
            base.OnFrameworkInitializationCompleted();
            var desktop = (Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
            var window = (MainWindow)desktop.MainWindow!;
            window.Opened += async (_, _) =>
            {
                try
                {
                    await Task.Delay(300); window.Activate(); await Task.Delay(1000); CheckQuickLookPanel(window, Fixture);
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null, [typeof(string), typeof(string)], null)!;
                    await (Task)open.Invoke(window, [Fixture, null])!;
                    var entries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!;
                    var grid = window.FindControl<LazyCat.Controls.FileGrid>("FileList")!;
                    grid.Select(entries.Single(entry => entry.Name == "dimensions.bmp")); grid.Focus();
                    var key = new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                        Key = Avalonia.Input.Key.Space, Source = grid };
                    window.RaiseEvent(key); await Task.Delay(500);
                    var preview = (MacQuickLookPreview?)typeof(MainWindow).GetField("quickLook", flags)!.GetValue(window);
                    Check(key.Handled && preview?.IsVisible == true, "Space in the real LazyCat file grid opens the system preview");
                    preview!.Close();
                    var input = window.FindControl<TextBox>("SearchInput")!; input.Focus();
                    var textKey = new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                        Key = Avalonia.Input.Key.Space, Source = input };
                    input.RaiseEvent(textKey);
                    Check(!preview.IsVisible, "A space in the search field does not invoke Quick Look");
                    desktop.Shutdown(0);
                }
                catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); }
            };
        }
    }
}
