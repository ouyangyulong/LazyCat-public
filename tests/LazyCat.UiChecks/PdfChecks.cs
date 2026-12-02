using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckPdf(string fixture)
    {
        var path = Path.Combine(fixture, "中文 mixed.pdf");
        // Minimal real PDF: portrait, landscape, rotated page; nested outline and external action.
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R /Outlines 9 0 R >>",
            "<< /Type /Pages /Count 4 /Kids [3 0 R 4 0 R 5 0 R 6 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Resources <<>> /Contents 7 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Resources <<>> /Contents 8 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 300] /Resources <<>> /Contents 7 0 R >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Rotate 90 /Resources <<>> /Contents 8 0 R >>",
            Stream("1 0 0 rg 20 30 120 180 re f\n"),
            Stream("0 0 1 rg 80 80 180 160 re f\n"),
            "<< /Type /Outlines /First 10 0 R /Last 12 0 R /Count 4 >>",
            "<< /Title <FEFF7B2C4E007AE0> /Parent 9 0 R /Dest [3 0 R /Fit] /Next 11 0 R >>",
            "<< /Title (Chapter 2) /Parent 9 0 R /A << /S /GoTo /D [5 0 R /XYZ 0 100 2] >> /Prev 10 0 R /Next 12 0 R /First 13 0 R /Last 13 0 R /Count 1 >>",
            "<< /Title (External) /Parent 9 0 R /Prev 11 0 R /A << /S /URI /URI (https://example.com) >> >>",
            "<< /Title (Rotated) /Parent 11 0 R /Dest [6 0 R /Fit] >>"
        };
        static string Stream(string content) => $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}endstream";
        var pdf = new StringBuilder("%PDF-1.7\n"); var offsets = new List<int> { 0 };
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString()));
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = Encoding.ASCII.GetByteCount(pdf.ToString());
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(path, pdf.ToString(), Encoding.ASCII);
        var hash = SHA256.HashData(File.ReadAllBytes(path));
        var open = OfficeDocumentPages.OpenPdfAsync(path, null, default); Pump(open, 30000);
        using (var pages = open.Result)
        {
            Check(pages.IsPdf && pages.Sizes.Count == 4, "PDF exposes real page count");
            if (OperatingSystem.IsMacOS())
                Check((string?)typeof(OfficeDocumentPages).GetProperty("PdfBackend", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pages) == "CoreGraphics",
                    "Mac PDF reading actually uses the system Core Graphics backend in its worker");
            Check(pages.Sizes[0].Height > pages.Sizes[0].Width && pages.Sizes[2].Width > pages.Sizes[2].Height
                && pages.Sizes[3].Width > pages.Sizes[3].Height, "PDF preserves mixed page dimensions and intrinsic rotation");
            var chapters = pages.ReadChapters(default);
            Check(chapters.Count == 3 && chapters[0].Title == "第一章" && chapters[1].PageIndex == 2,
                "PDF outline preserves Unicode titles and resolves local action targets");
            Check(chapters[1].Children.Single().PageIndex == 3 && chapters[2].PageIndex is null,
                "Nested chapter destinations are preserved and external actions are not navigable");
            using var small = pages.Render(0, new(200, 300), default);
            using var large = pages.Render(0, new(1600, 2400), default);
            Check(large.PixelSize.Width > pages.Sizes[0].Width && large.PixelSize.Width > small.PixelSize.Width * 4,
                "PDF zoom renders new pixels above the nominal page size");
            large.Save(Path.Combine(fixture, "pdf-render.png"));
            if (OperatingSystem.IsMacOS())
            {
                using var encoded = new MemoryStream(); small.Save(encoded); encoded.Position = 0;
                using var pixels = SkiaSharp.SKBitmap.Decode(encoded);
                var red = pixels.GetPixel(pixels.Width / 5, pixels.Height * 4 / 5);
                var white = pixels.GetPixel(pixels.Width / 5, pixels.Height / 10);
                Check(red.Red > 240 && red.Green < 20 && red.Blue < 20 && white.Red > 240 && white.Green > 240 && white.Blue > 240,
                    "Native PDF pixels preserve RGB channels, opaque paper and upright page coordinates");
            }
            using var canceled = new CancellationTokenSource(); canceled.Cancel();
            try { pages.ReadChapters(canceled.Token); throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { Check(true, "Outline traversal supports cancellation"); }
        }
        var preview = new ThumbnailService(new ContentSources(new LocalContentSource()));
        var thumb = preview.ReadAsync(new(ContentLocation.Local(path), Path.GetFileName(path), false, null), default);
        Pump(thumb, 30000); using (var image = thumb.Result) Check(image is not null && image.PixelSize.Height <= 192, "PDF preview renders its first page without external applications");
        var invalid = Path.Combine(fixture, "broken.pdf"); File.WriteAllText(invalid, "not a PDF");
        var bad = OfficeDocumentPages.OpenPdfAsync(invalid, null, default);
        try { Pump(bad, 30000); bad.GetAwaiter().GetResult(); throw new Exception("Invalid PDF accepted"); }
        catch (Exception) when (bad.IsFaulted && bad.Exception!.GetBaseException() is IOException
            && bad.Exception.GetBaseException().Message.Contains("无法读取 PDF"))
        { Check(true, "Invalid PDFs report a reading error"); }
        var encrypted = Path.Combine(fixture, "encrypted.pdf"); File.WriteAllBytes(encrypted, PdfPasswordFixture());
        foreach (var password in new string?[] { null, "wrong" })
        {
            var locked = OfficeDocumentPages.OpenPdfAsync(encrypted, password, default);
            try { Pump(locked, 30000); locked.GetAwaiter().GetResult(); throw new Exception("Password ignored"); }
            catch (Exception) when (locked.IsFaulted && locked.Exception!.GetBaseException() is PdfPasswordException)
            { Check(true, "Encrypted PDF rejects missing/incorrect password"); }
        }
        var unlocked = OfficeDocumentPages.OpenPdfAsync(encrypted, PdfFixturePassword, default); Pump(unlocked, 30000);
        using (var pages = unlocked.Result)
        using (var image = pages.Render(0, new(200, 300), default))
            Check(pages.Sizes.Count == 1 && image.PixelSize.Height > 0, "AES-256 PDF renders after correct password");

        var settings = Directory.CreateDirectory(Path.Combine(fixture, "settings")).FullName;
        var window = new MainWindow(new RecentFilesStore(Path.Combine(settings, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(settings, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(settings, "thumb.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(settings, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(settings, "play.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(settings, "window.json")), locationProvider: () => [])
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Get(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        void Loaded() => WaitUntil(() => Get("displayedPageNumbers") is ValueTuple<int, int, int, int> shown
            && Get("reading") is ReadingSession state && shown == (state.Index, state.SpreadStart, state.SpreadEnd, state.Pages.Count)
            && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible && !window.FindControl<Control>("PageTurnEffect")!.IsVisible, 30000);
        try
        {
            var properties = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
            var metadata = new ControlledProperties();
            typeof(FilePropertiesPanel).GetField("reader", flags)!.SetValue(properties, metadata);
            window.Show();
            Pump((Task)Call("OpenFilePath", path)!, 30000); Loaded(); Layout(window, 1100, 800);
            var reading = (ReadingSession)Get("reading")!;
            Check(reading.Pages.Count == 4 && reading.Current!.Location.DocumentPageIndex == 0, "Local PDF opens in the existing image reader");
            Check(((ReadingLoadState)Get("pageLoading")!).Status.Phase==ReadingLoadPhase.Ready
                &&((ReadingLoadState)Get("documentLoading")!).Status.Phase==ReadingLoadPhase.Ready,
                "Document opening and page rendering retain independent shared load states");
            Check(!window.FindControl<MenuItem>("SortMenu")!.IsEnabled, "Directory sorting cannot reorder PDF pages");
            reading.DoublePage = true; Call("ShowPage"); Loaded();
            Check(reading.SpreadStart == 0 && reading.SpreadEnd == 1, "PDF portrait pages use the existing double-page pairing");
            window.Opacity = 1;
            try
            {
                using var screenshot = new RenderTargetBitmap(new PixelSize(1100, 800));
                screenshot.Render(window); screenshot.Save(Path.Combine(fixture, "pdf-reader-double.png"));
            }
            finally { window.Opacity = 0; }
            window.FindControl<TabControl>("SidebarTabs")!.SelectedIndex=1;
            Pump((Task)Call("EnsureDocumentContentsAsync")!,30000);
            var nodes=((IEnumerable<MainWindow.DocumentContentsItem>)window.FindControl<TreeView>("DocumentContentsTree")!.ItemsSource!).ToArray();
            Check(nodes[1].Target is ReadingDestination.Page{Index:2} && nodes[2].Target is null,
                "PDF contents adapt to common page targets while external actions remain non-navigable");
            Check(((ReadingLoadState)Get("contentsOperations")!).Status.Phase==ReadingLoadPhase.Ready,
                "PDF contents loading completes through the shared reading state");
            Call("ClearDocumentContents");
            using(var pressure=ResourceBudget.Shared.Reserve("contents-test-pressure",ResourceBudget.Shared.Limit-ResourceBudget.Shared.Used))
            {
                Pump((Task)Call("EnsureDocumentContentsAsync")!,30000);
                Check(((ReadingLoadState)Get("contentsOperations")!).Status is{Phase:ReadingLoadPhase.Failed,CanRetry:true}
                    &&reading.Current?.Location.DocumentPageIndex is not null,
                    "Contents budget denial preserves the readable document and exposes a retryable state");
            }
            Pump((Task)Call("EnsureDocumentContentsAsync")!,30000);
            Check(((ReadingLoadState)Get("contentsOperations")!).Status.Phase==ReadingLoadPhase.Ready
                &&ResourceBudget.Shared.Snapshot().GetValueOrDefault("reading-contents")>0,
                "Contents retry acquires bounded model ownership and replaces the failure state");
            Call("NavigateToContentsItem",nodes[1]);Loaded();
            Check(reading.Index==2,"Common contents target dispatch reaches the actual PDF page");
            var chapters = ((OfficeDocumentPages)Get("officePages")!).ReadChapters(default);
            Check((bool)Call("JumpPdfChapter", chapters[1])!, "Chapter target uses the existing page jump path");
            Loaded(); Check(reading.Index == 2, "Chapter navigation reaches its real page");
            Check(reading.SpreadStart == reading.SpreadEnd, "PDF landscape chapter remains one logical page");
            Check(!(bool)Call("JumpPdfChapter", chapters[2])!, "External chapter action is refused");
            reading.DoublePage = false; Call("ShowPage"); Loaded();
            Call("SetCustomZoom", 250d); Loaded();
            Check(((Bitmap)Get("bitmap")!).PixelSize.Width > 800, "Reader custom zoom requests higher-resolution PDF pixels");
            var name = Path.GetFileName(path);
            var pendingMetadata = metadata.Requests[name];
            Call("GoToReadingPage", 1); Loaded();
            Check(ReferenceEquals(metadata.Requests[name], pendingMetadata) && !metadata.Tokens[name].IsCancellationRequested,
                "PDF page turns keep the pending document metadata request alive");
            metadata.Complete(name);
            var rows = properties.FindControl<ItemsControl>("PropertyRows")!;
            WaitUntil(() => rows.Items.Count > 0);
            var stableRows = rows.ItemsSource;
            Call("GoToReadingPage", 2); Loaded();
            Check(ReferenceEquals(rows.ItemsSource, stableRows) && ReferenceEquals(metadata.Requests[name], pendingMetadata),
                "PDF page turns retain populated file properties without clearing or rereading them");
            properties.IsVisible = false; properties.IsVisible = true;
            Check(!ReferenceEquals(metadata.Requests[name], pendingMetadata), "Showing PDF properties explicitly starts a fresh metadata read");
            metadata.Complete(name); WaitUntil(() => rows.Items.Count > 0);
            typeof(FilePropertiesPanel).GetField("reader", flags)!.SetValue(properties, new FilePropertyReader());
            Call("GoToReadingPage", 1); Loaded();
            var moved = Path.Combine(fixture, "moved.pdf"); var state = Call("CaptureNavigationState")!;
            File.Move(path, moved, true);
            Pump((Task)Call("RefreshAfterFileChangesAsync", new FileChange[] { new(path, moved, false) }, state, 0)!, 30000); Loaded();
            Check(reading.Index == 1 && reading.Current!.Location.FilePath == moved, "Moving an open PDF preserves page and actual source path");
            Check(((FileEntry)Call("CurrentOperationTarget")!).Location.DocumentPageIndex is null, "PDF file operations target the original document");
            Pump((Task)Call("ReturnFromReading")!, 30000);
            Check(Get("officePages") is null && window.FindControl<MenuItem>("SortMenu")!.IsEnabled, "Returning to preview releases PDF handles and restores sorting");
            var pending = (Task)Call("OpenOffice", ContentLocation.Local(moved))!;
            Call("ShowFolderView"); Pump(pending, 30000);
            Check(Get("officePages") is null, "Canceled document open cannot publish stale PDF state");
            Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(moved))), "PDF read, zoom and move leave document bytes unchanged");
            var passwordOpen = (Task)Call("OpenFilePath", encrypted)!;
            WaitUntil(() => window.OwnedWindows.Any(w => w.Title == "PDF 密码"), 30000);
            var passwordDialog = window.OwnedWindows.Single(w => w.Title == "PDF 密码");
            var passwordInput = passwordDialog.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "PdfPasswordInput");
            var passwordError = passwordDialog.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "PdfPasswordError");
            passwordInput.Text = "wrong";
            var accept = ((StackPanel)passwordDialog.Content!).Children.OfType<StackPanel>().Single().Children.OfType<Button>().Last();
            accept.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => passwordError.Text == "密码不正确，请重试。", 30000);
            Check(!passwordOpen.IsCompleted, "Wrong PDF password keeps the original dialog open");
            passwordInput.Text = PdfFixturePassword;
            accept.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(passwordOpen, 30000); Loaded();
            Check(reading.Pages.Count == 1 && Get("officePages") is OfficeDocumentPages { IsPdf: true }, "PDF password dialog opens the unlocked document");
            Call("ShowFolderView");
            var cancelOpen = (Task)Call("OpenFilePath", encrypted)!;
            WaitUntil(() => window.OwnedWindows.Any(w => w.Title == "PDF 密码"), 30000);
            window.OwnedWindows.Single(w => w.Title == "PDF 密码").Close(); Pump(cancelOpen, 30000);
            Check(Get("officePages") is null && !window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                "Canceling PDF password leaves the folder usable without publishing document state");
        }
        finally { window.Close(); }
        CheckPdfWorkerRecovery(Path.Combine(fixture, "moved.pdf"));
        CheckPdfPageTreeRepair(fixture);
        CheckMacPdfNative(fixture);
    }
}
