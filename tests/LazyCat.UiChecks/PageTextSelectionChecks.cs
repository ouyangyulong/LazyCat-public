using System.Reflection;
using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;
using SkiaSharp;
using WindowsOcr = LazyCat.Services.PageTextRecognition.WindowsSystem;

internal static partial class Program
{
    private static void CheckPageTextSelection(string fixture)
    {
        if (OperatingSystem.IsWindows())
        {
            CheckWindowsOcrLineEdges();
            var fallbackCalls = 0;
            PdfPageText Fallback() { fallbackCalls++; return new("fallback", [], Recognized: true); }
            var native = new PdfPageText("native", [], Recognized: true);
            Check(ReferenceEquals(PageTextRecognition.ReadWindowsWithFallback(() => native, Fallback, default), native)
                && fallbackCalls == 0, "Available system OCR is preferred without invoking Tesseract");
            var blank = new PdfPageText("", [], Recognized: true);
            Check(ReferenceEquals(PageTextRecognition.ReadWindowsWithFallback(() => blank, Fallback, default), blank)
                && fallbackCalls == 0, "A successfully recognized blank page does not invoke the fallback");
            Check(PageTextRecognition.ReadWindowsWithFallback(() => null, Fallback, default).Text == "fallback"
                && fallbackCalls == 1, "Unavailable system OCR invokes the existing fallback once");
            using var cancel = new CancellationTokenSource();
            try
            {
                PageTextRecognition.ReadWindowsWithFallback(() => { cancel.Cancel(); return null; }, Fallback, cancel.Token);
                Check(false, "Cancelled OCR must not return a fallback result");
            }
            catch (OperationCanceledException)
            { Check(fallbackCalls == 1, "Cancellation between system OCR and fallback prevents third-party work"); }
        }
        var path = Path.Combine(fixture, "mixed-search.pdf");
        WriteMixedPdfFixture(path);
        var original = File.ReadAllBytes(path);
        var opening = OfficeDocumentPages.OpenPdfAsync(path, null, default);
        Pump(opening, 30000);
        var recognize = OperatingSystem.IsMacOS() || PageTextRecognition.IsAvailable;
        var recognizesChinese = false;
        using (var document = opening.Result)
        {
            var typed = ReadText(0, true);
            Check(typed.Text.Contains("Hello Book") && !typed.Recognized, "Search uses native PDF text before OCR");
            Check(ReadText(1, false).Text.Length == 0, "Image-only PDF page has no native text");
            var scan = ReadText(1, true);
            recognizesChinese = scan.Text.Contains("中文扫描", StringComparison.Ordinal);
            Console.WriteLine($"Scan OCR backend: {scan.RecognitionBackend ?? "unavailable"}; text: {scan.Text}");
            Check(recognize ? scan.Recognized && scan.Text.Contains("Book Reader", StringComparison.OrdinalIgnoreCase) : scan.RecognitionUnavailable,
                "Scan recognition uses the local engine, or reports an unavailable engine explicitly");
            if (OperatingSystem.IsMacOS()) Check(scan.Text.Contains("中文扫描", StringComparison.Ordinal)
                || scan.Text.Contains("中文掃描", StringComparison.Ordinal), "Mac recognition reads Chinese and English on the same image page");
            CompareGeometry(0, typed, "native");
            if (recognize) CompareGeometry(1, scan, "recognized");
            CompareGeometry(2, ReadText(2, false), "rotated and cropped");

            if (OperatingSystem.IsWindows())
            {
                var offPage = ReadText(3, false);
                Check(offPage.Text.Contains("Outside page") && !offPage.BoxesFor(0, offPage.Text.Length).Any(),
                    "A scanned page can contain a native text layer whose boxes are outside the visible page");
                var numbered = ReadText(4, false);
                Check(numbered.Text.Trim() == "4" && numbered.BoxesFor(0, numbered.Text.Length).Any(),
                    "A scanned page can have a valid native footer without native body text");
                var sideLabel = ReadText(8, false);
                var centerLabel = ReadText(9, false);
                Check(sideLabel.Text == "FILE ID" && sideLabel.NeedsRecognition
                    && centerLabel.Text == "REVIEW COPY" && centerLabel.NeedsRecognition,
                    "A scan identifier or a short centered native label keeps the scanned body eligible for OCR");
                foreach (var page in new[] { 3, 4, 8, 9 })
                {
                    var recovered = ReadText(page, true);
                    if (recognize)
                    {
                        Check(recovered.Recognized && recovered.Text.Contains("Book Reader", StringComparison.OrdinalIgnoreCase),
                            "Scanned body becomes selectable despite a native text layer on page " + page);
                        CompareGeometry(page, recovered, "recovered scan");
                    }
                    else Check(recovered.RecognitionUnavailable, "The OCR fallback keeps the native layer when no engine is available");
                }
                Check(!ReadText(5, true).Recognized, "A sparse native-only page continues to use its original text layer");
                var digital = ReadText(10, true);
                Check(!digital.NeedsRecognition && !digital.Recognized && digital.Text.Contains("Digital body paragraph"),
                    "A substantial native body remains selectable without OCR even on a full-page image background");
                var annotationOnly = ReadText(11, true);
                Check(!annotationOnly.Recognized && annotationOnly.Text == "REVIEW COPY" && annotationOnly.HasSelectableText,
                    "OCR that finds no text beyond the native label preserves the original selectable text");
            }

            if (scan.RecognitionBackend == "Windows.Media.Ocr")
            {
                var rendering = document.RenderAsync(1, new(560, 560), default);
                Pump(rendering, 30000);
                using var raster = (WriteableBitmap)rendering.Result;
                var reserved = ResourceBudget.Shared.Snapshot().GetValueOrDefault("windows-system-ocr");
                using var cancelOcr = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
                try
                {
                    PageTextRecognition.Read(raster, cancelOcr.Token);
                    Check(false, "Cancelled system OCR must not publish text");
                }
                catch (OperationCanceledException)
                { Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("windows-system-ocr") == reserved,
                    "Cancelling the actual Windows OCR bridge releases its child and pixel reservation"); }
            }

            PdfPageText ReadText(int page, bool ocr)
            {
                var task = document.ReadPageTextAsync(page, ocr, default);
                Pump(task, 60000);
                return task.Result;
            }
            void CompareGeometry(int page, PdfPageText text, string source)
            {
                var word = text.Recognized ? "Book" : "Hello";
                var match = text.Text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
                var boxes = text.BoxesFor(match, word.Length).ToArray();
                var raster = document.RenderAsync(page, new(560, 560), default);
                Pump(raster, 30000);
                using var bitmap = raster.Result;
                using var pixels = Decode(bitmap);
                var dark = boxes.Sum(box =>
                {
                    var left = Math.Clamp((int)(box.Left * pixels.Width), 0, pixels.Width);
                    var top = Math.Clamp((int)(box.Top * pixels.Height), 0, pixels.Height);
                    var right = Math.Clamp((int)(box.Right * pixels.Width), 0, pixels.Width);
                    var bottom = Math.Clamp((int)(box.Bottom * pixels.Height), 0, pixels.Height);
                    return Enumerable.Range(top, bottom - top).Sum(y =>
                        Enumerable.Range(left, right - left).Count(x => pixels.GetPixel(x, y).Red < 100));
                });
                Check(dark > 50, $"The {source} text boxes overlap actual PDF glyph pixels");
            }
        }

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")), locationProvider: () => [],
            windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        object? Call(string name, params object?[] parameters) =>
            typeof(MainWindow).GetMethods(flags).Single(method => method.Name == name && method.GetParameters().Length == parameters.Length)
                .Invoke(window, parameters);
        var reading = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
        var reader = window.FindControl<Grid>("ReaderArea")!;
        var popup = (Popup)typeof(MainWindow).GetField("webFindPopup", flags)!.GetValue(window)!;
        var loading = window.FindControl<Border>("ReadingLoadingIndicator")!;
        var image = window.FindControl<Image>("PageImage")!;
        var textPages = (Dictionary<int, ResourceLease<PdfPageText>>)typeof(MainWindow).GetField("pageTextPages", flags)!.GetValue(window)!;
        try
        {
            window.Show();
            Layout(window, 1280, 900);
            reading.DoublePage = false;
            Pump((Task)Call("OpenFilePath", path)!, 30000);
            WaitUntil(() => image.Source is not null && !loading.IsVisible, 30000);
            Layout(window, 1280, 900);
            Check(PageAt(0) is null && textPages.Count == 0, "Normal PDF reading does not prepare or expose selectable text");
            StartSelection(searchAvailable: false);
            WaitUntil(() => textPages.ContainsKey(0) && Displayed(0), 15000);
            Check(!popup.IsOpen && PageAt(0)?.Page == 0, "The PDF text layer is selectable on the current page without a query");
            Check(!textPages.ContainsKey(7), "Distant PDF pages have not been recognized or loaded for selection");
            Call("GoToReadingPage", 1);
            WaitUntil(() => reading.Index == 1 && Displayed(1) && textPages.ContainsKey(1), 30000);
            Layout(window, 1280, 900);
            if (recognize)
            {
                Check(textPages[1].Value.Recognized && PageAt(1)?.Page == 1, "An image-only PDF page becomes selectable after OCR");
                CheckCopy(1);
                Layout(window, 1400, 780);
                Check(PageAt(1)?.Page == 1, "PDF selection follows the page after resizing");
            }
            else Check(textPages[1].Value.RecognitionUnavailable, "The text selection mode reports unavailable OCR without blocking PDF reading");
            if (OperatingSystem.IsWindows() && recognize)
            {
                Call("GoToReadingPage", 4);
                WaitUntil(() => Displayed(4) && textPages.ContainsKey(4), 45000);
                Check(textPages[4].Value.Recognized && PageAt(4)?.Page == 4,
                    "The actual selection command exposes recognized scanned body text on a numbered page");
            }
            Call("GoToReadingPage", 7);
            WaitUntil(() => Displayed(7) && textPages.ContainsKey(7), 30000);
            Check(textPages.Count <= ReadingPrefetchWindow.MaximumPages && !textPages.ContainsKey(0), "Turning pages slides the six-page selection window and releases old text");
            if (OperatingSystem.IsWindows() && recognize)
            {
                Call("GoToReadingPage", 8);
                WaitUntil(() => Displayed(8) && textPages.ContainsKey(8), 45000);
                Layout(window, 1280, 900);
                Check(textPages[8].Value.Recognized && PageAt(8)?.Page == 8,
                    "The reader selects OCR body text even with a selectable side identifier");
                CheckCopy(8);
            }
            var escape = new KeyEventArgs { Key = Key.Escape, RoutedEvent = InputElement.KeyDownEvent, Source = reader };
            Call("OnGlobalKeyDown", reader, escape);
            Check(escape.Handled && textPages.Count == 0, "Escape exits PDF text selection and releases prepared text");
            Pump((Task)Call("ApplyReadingPreferencesAsync", new ReadingPreferences(Style: PageTurnStyle.ContinuousScroll))!, 30000);
            Call("GoToReadingPage", 0);
            WaitUntil(() => Displayed(0), 30000);
            StartSelection(searchAvailable: false);
            WaitUntil(() => textPages.ContainsKey(0) && Displayed(0), 15000);
            Check(PageAt(0)?.Page == 0, "Continuous PDF uses its actual realized pages for text selection");
            Call("ClosePageTextSelection");
            var previousTheme = window.RequestedThemeVariant;
            const string permissionMessage = "此 PDF 未授权复制文字。";
            try
            {
                window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
                Call("ReportPageTextError", permissionMessage);
                var notice = window.GetVisualDescendants().OfType<LazyCat.Controls.FloatingNotice>().Single();
                var noticeBorder = notice.Children.OfType<Border>().Single();
                var noticeText = (TextBlock)noticeBorder.Child!;
                foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
                {
                    window.RequestedThemeVariant = theme;
                    Layout(window, 1280, 900);
                    var resources = Application.Current!.Resources;
                    resources.TryGetResource("LazyCatFloatingNoticeBrush", theme, out var background);
                    resources.TryGetResource("LazyCatFloatingNoticeTextBrush", theme, out var foreground);
                    Check(noticeText.Text == permissionMessage
                        && ((ISolidColorBrush)noticeBorder.Background!).Color == ((ISolidColorBrush)background!).Color
                        && ((ISolidColorBrush)noticeText.Foreground!).Color == ((ISolidColorBrush)foreground!).Color,
                        $"The open PDF permission notice uses the shared floating colours in {theme}");
                }
            }
            finally
            {
                LazyCat.Controls.FloatingNotice.Dismiss(reader);
                window.RequestedThemeVariant = previousTheme;
            }

            var txt = Path.Combine(fixture, "selection.txt");
            File.WriteAllText(txt, string.Concat(Enumerable.Repeat("测试独立文字选取。\n", 150)));
            Pump((Task)Call("OpenFilePath", txt)!, 30000);
            var textView = window.FindControl<LazyCat.Controls.TextReaderView>("TextView")!;
            WaitUntil(() => textView.Surface.HasReadablePage && !textView.Surface.IsLoading, 30000);
            StartSelection(searchAvailable: true);
            Check(textView.Surface.TextSelectionActive && !textView.FindVisible, "TXT opens independent selection while keeping its search entry");
            var eligible = textView.Surface.GetType().GetField("findSelectableBytes", flags)!;
            WaitUntil(() => eligible.GetValue(textView.Surface) is not null, 15000);
            Check(true, "TXT prepares a selectable source range without a search match");

            var csv = Path.Combine(fixture, "selection.csv");
            File.WriteAllText(csv, "选中单元格,其它内容\n");
            Pump((Task)Call("OpenFilePath", csv)!, 30000);
            Layout(window, 1400, 780);
            var sheet = window.FindControl<LazyCat.Controls.SpreadsheetViewer>("SpreadsheetView")!;
            var point = sheet.Surface.TranslatePoint(new Point(62, 32), reader);
            Check(point is not null, "The sheet cell supplies a menu anchor");
            StartSelection(searchAvailable: false, point);
            var details = sheet.Children.OfType<TextBox>().Single();
            WaitUntil(() => details.SelectionStart != details.SelectionEnd, 10000);
            Check(details.IsReadOnly && details.SelectedText == "选中单元格", "CSV offers the clicked cell text in the read-only detail field");
            Check(OpenCopyMenu().IsEnabled, "Spreadsheet context copy uses the selected read-only cell text");
            reader.ContextMenu!.Close();
            if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) CheckImageRecognition();
        }
        finally { window.Close(); }
        Check(original.SequenceEqual(File.ReadAllBytes(path)), "PDF text extraction, OCR and reader interactions preserve the source PDF");

        void StartSelection(bool searchAvailable, Point? point = null)
        {
            var target = Call("ReadingOperationTarget", point);
            Call("ShowFileContextMenuAt", reader, target, point);
            var menu = reader.ContextMenu!;
            Check(menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "页面内查找")) == searchAvailable,
                "The reader menu exposes search only for supported formats");
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "文字识别"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
        }

        MenuItem OpenCopyMenu()
        {
            Call("ShowFileContextMenu", reader, Call("ReadingOperationTarget", (Point?)null));
            return reader.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "复制"));
        }

        (int Page, int Offset)? PageAt(int index)
        {
            if (!textPages.TryGetValue(index, out var lease)) return null;
            foreach (var (page, bounds, transform) in (IEnumerable<(int Page, Rect Bounds, Matrix Transform)>)Call("VisibleTextPages")!)
            {
                if (page != index) continue;
                var text = lease.Value;
                var offset = Enumerable.Range(0, text.Text.Length).First(i => text.BoxAt(i).Width > 0);
                var center = text.BoxAt(offset).Center.Transform(transform);
                return ((int Page, int Offset)?)Call("PageTextAt", new Point(bounds.X + center.X * bounds.Width,
                    bounds.Y + center.Y * bounds.Height), false);
            }
            return null;
        }

        bool Displayed(int page) => !loading.IsVisible && !window.FindControl<Control>("PageTurnEffect")!.IsVisible
            && ((IEnumerable<(int Page, Rect Bounds, Matrix Transform)>)Call("VisibleTextPages")!)
                .Any(item => item.Page == page && item.Bounds.Intersects(new Rect(reader.Bounds.Size)));

        void CheckImageRecognition()
        {
            var folder = Directory.CreateDirectory(Path.Combine(fixture, "image-ocr")).FullName;
            var left = Path.Combine(folder, "01.png");
            var right = Path.Combine(folder, "02.png");
            var rotated = Path.Combine(folder, "03.png");
            WriteImage(left, "Book Reader");
            WriteImage(right, "Right Page");
            WriteImage(rotated, "Upright Photo", rotate: true);
            var originalImage = File.ReadAllBytes(left);
            var archive = Path.Combine(fixture, "image-ocr.cbz");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(left, "01.png");
                zip.CreateEntryFromFile(right, "02.png");
            }
            var originalArchive = File.ReadAllBytes(archive);
            Pump((Task)Call("ApplyReadingPreferencesAsync", new ReadingPreferences(Style: PageTurnStyle.Direct))!, 30000);
            reading.DoublePage = false;
            Pump((Task)Call("OpenFilePath", left)!, 30000);
            WaitUntil(() => image.Source is not null && !loading.IsVisible, 30000);
            Layout(window, 1280, 900);
            Check(textPages.Count == 0, "Opening a normal image does not request OCR");
            StartSelection(searchAvailable: false);
            var work = (LatestWorkQueue)typeof(MainWindow).GetField("pageTextPrepare", flags)!.GetValue(window)!;
            Pump(work.WhenIdle, 55000);
            if (!recognize)
            {
                Check(window.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "此设备缺少图片文字识别支持。"),
                    "Image recognition reports when no local engine is available");
                Call("ClosePageTextSelection");
                return;
            }
            Check(PageAt(0)?.Page == 0 && textPages[0].Value.Text.Contains("Book Reader", StringComparison.OrdinalIgnoreCase),
                "The unified command recognizes static image text in the actual reading surface");
            CheckCopy(0);
            Layout(window, 1400, 780);
            Check(PageAt(0)?.Page == 0, "Image OCR boxes keep following the page after resize");
            var overlay = reader.Children.OfType<LazyCat.Controls.PageTextSelectionOverlay>().Single();
            var escape = new KeyEventArgs { Key = Key.Escape, RoutedEvent = InputElement.KeyDownEvent, Source = reader };
            Call("OnGlobalKeyDown", reader, escape);
            Check(escape.Handled && textPages.Count == 0 && !overlay.IsVisible,
                "Escape closes image recognition and releases its text");

            var textLane = ContentWorkScheduler.Shared;
            using (textLane.EnterAsync(ContentWorkLane.Text).AsTask().GetAwaiter().GetResult())
            using (textLane.EnterAsync(ContentWorkLane.Text).AsTask().GetAwaiter().GetResult())
            {
                StartSelection(searchAvailable: false);
                WaitUntil(() => textLane.Snapshot().Single(lane => lane.Lane == "text").Waiting > 0);
                Jump(1);
                WaitUntil(() => !overlay.IsVisible);
                Pump(work.WhenIdle, 10000);
                Check(textPages.Count == 0 && ResourceBudget.Shared.Snapshot().GetValueOrDefault("image-ocr-input") == 0,
                    "Turning away cancels queued image OCR before decoding a temporary raster");
            }

            Jump(2);
            Call("RotatePage", 90);
            WaitUntil(() => !loading.IsVisible && image.Source is LazyCat.Services.RotatedPageImage, 30000);
            Layout(window, 1280, 900);
            StartSelection(searchAvailable: false);
            Pump(work.WhenIdle, 55000);
            Check(textPages.Count == 1 && PageAt(2)?.Page == 2
                && textPages[2].Value.Text.Contains("Upright Photo", StringComparison.OrdinalIgnoreCase),
                "Turning a sideways photograph upright makes its words selectable at the displayed coordinates");
            Pump((Task)Call("ReturnFromReading")!, 30000);
            Pump((Task)Call("OpenFilePath", left)!, 30000);
            WaitUntil(() => image.Source is not null && reading.Index == 0 && !loading.IsVisible
                && typeof(MainWindow).GetProperty("ReaderInteraction", flags)!.GetValue(window)
                    is ReaderInteractionState { CanChangeLayout: true }, 30000);

            // The command also restores focus after activation. The off-screen
            // test window can verify the layout without waiting for that activation.
            Call("PageLayoutClick", null, new RoutedEventArgs());
            var second = window.FindControl<Image>("SecondPageImage")!;
            WaitUntil(() => second.IsVisible && second.Source is not null && !loading.IsVisible, 30000);
            Layout(window, 1280, 900);
            StartSelection(searchAvailable: false, ((Rect?)Call("PageTextImageBounds", second))!.Value.Center);
            Pump(work.WhenIdle, 55000);
            Check(textPages.Count == 1 && PageAt(1)?.Page == 1
                && textPages[1].Value.Text.Contains("Right Page", StringComparison.OrdinalIgnoreCase),
                "The right-clicked page alone is recognized in a double-page image spread");

            Pump((Task)Call("ApplyReadingPreferencesAsync", new ReadingPreferences(Style: PageTurnStyle.ContinuousScroll))!, 30000);
            reading.DoublePage = false;
            Pump((Task)Call("OpenFilePath", archive)!, 30000);
            var strip = window.FindControl<LazyCat.Controls.ReadingPageStrip>("PageStrip")!;
            WaitUntil(() => strip.IsVisible && strip.PageImages.Any(item => item.Page == 0), 30000);
            Layout(window, 1280, 900);
            var firstLeaf = strip.PageImages.Single(item => item.Page == 0).Image;
            var leafBounds = ((Rect?)Call("PageTextImageBounds", firstLeaf))!.Value;
            StartSelection(searchAvailable: false, leafBounds.Intersect(new Rect(reader.Bounds.Size)).Center);
            Pump(work.WhenIdle, 55000);
            Check(textPages.Count == 1 && PageAt(0)?.Page == 0
                && textPages[0].Value.Text.Contains("Book Reader", StringComparison.OrdinalIgnoreCase),
                "A scrolling comic archive uses the same on-demand OCR and selection overlay");
            Pump((Task)Call("ReturnFromReading")!, 30000);
            Check(textPages.Count == 0 && ResourceBudget.Shared.Snapshot().GetValueOrDefault("image-ocr-input") == 0,
                "Leaving image reading releases recognized text and the temporary input raster");
            Check(originalImage.SequenceEqual(File.ReadAllBytes(left)) && originalArchive.SequenceEqual(File.ReadAllBytes(archive)),
                "Image OCR preserves the original image and archive bytes");

            var wrapFolder = Directory.CreateDirectory(Path.Combine(fixture, "image-ocr-wrap")).FullName;
            var english = Path.Combine(Directory.CreateDirectory(Path.Combine(wrapFolder, "english")).FullName, "sample.png");
            WriteImage(english, "Book Reader\nRight Page");
            Pump((Task)Call("ApplyReadingPreferencesAsync", new ReadingPreferences(Style: PageTurnStyle.Direct))!, 30000);
            OpenAndRecognize(english, 0);
            CheckCopy(0, "Book Reader\nRight Page");
            Pump((Task)Call("ReturnFromReading")!, 30000);

            if (OperatingSystem.IsWindows() && recognizesChinese)
            {
                foreach (var size in new[] { 19, 22 })
                {
                    var file = Path.Combine(Directory.CreateDirectory(Path.Combine(wrapFolder, $"cjk-{size}")).FullName, "sample.png");
                    WriteChineseWrap(file, size);
                    OpenAndRecognize(file, 0);
                    var result = textPages[0].Value;
                    Check(result.Text.Contains("所\n以，一旦", StringComparison.Ordinal)
                        && !result.Text.Split('\n').Contains("以，"),
                        $"Chinese image at {size}px retains the line head in its original row, once");
                    CheckCopy(0, "所\n以，一旦");
                    Pump((Task)Call("ReturnFromReading")!, 30000);
                }
            }

            void OpenAndRecognize(string file, int page)
            {
                Pump((Task)Call("OpenFilePath", file)!, 30000);
                WaitUntil(() => image.Source is not null && reading.Index == page && !loading.IsVisible, 30000);
                Layout(window, 1280, 900);
                StartSelection(searchAvailable: false);
                Pump(work.WhenIdle, 55000);
            }

            void Jump(int page)
            {
                Call("GoToReadingPage", page);
                WaitUntil(() => reading.Index == page && !loading.IsVisible
                    && typeof(MainWindow).GetField("displayedPageNumbers", flags)!.GetValue(window) is ValueTuple<int, int, int, int> visible
                    && visible.Item1 == page, 30000);
            }

            static void WriteImage(string file, string text, bool rotate = false)
            {
                using var pixels = new SKBitmap(rotate ? 960 : 720, rotate ? 720 : 960);
                using var canvas = new SKCanvas(pixels);
                canvas.Clear(SKColors.White);
                if (rotate) { canvas.Translate(0, 720); canvas.RotateDegrees(-90); }
                using var face = SKTypeface.FromFamilyName("Arial");
                using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true, TextSize = 66, Typeface = face };
                var lines = text.Split('\n');
                for (var index = 0; index < lines.Length; index++) canvas.DrawText(lines[index], 90, 300 + index * 95, paint);
                using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(file, png.ToArray());
            }

            static void WriteChineseWrap(string file, int fontSize)
            {
                string[] lines = ["识别图片上的文字，需要保留每行的开头。", "读者拖过一行的末尾，接着会选到下一行。",
                    "多行图片使用同一入口，可以识别和复制。", "这里把一句话拆成两行以检查衔接，所",
                    "以，一旦选中文字就应保留原来的顺序。", "片段拼在一起后还要保留原文。"];
                using var pixels = new SKBitmap(556, 306);
                using var canvas = new SKCanvas(pixels);
                using var face = SKTypeface.FromFamilyName("Microsoft YaHei");
                using var paint = new SKPaint { Color = new SKColor(70, 70, 70), IsAntialias = true, TextSize = fontSize, Typeface = face };
                canvas.Clear(SKColors.White);
                for (var row = 0; row < lines.Length; row++)
                {
                    var line = lines[row];
                    var advance = row == lines.Length - 1 ? 26 : 488f / line.Length;
                    for (var col = 0; col < line.Length; col++) canvas.DrawText(line[col].ToString(), 30 + col * advance, 63 + row * 44, paint);
                }
                using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(file, png.ToArray());
            }
        }

        void CheckCopy(int page, string expected = "Book Reader")
        {
            var text = textPages[page].Value;
            var start = text.Text.IndexOf(expected, StringComparison.OrdinalIgnoreCase);
            Check(start >= 0, "OCR text includes the passage to drag-select");
            Point GlyphInWindow(int offset)
            {
                var glyph = text.BoxAt(offset).Center;
                var paper = (Rect?)Call("PageTextImageBounds", image) ?? throw new Exception("Text image bounds unavailable");
                var point = new Point(paper.X + glyph.X * paper.Width, paper.Y + glyph.Y * paper.Height);
                return reader.TranslatePoint(point, window)!.Value;
            }
            var pointer = new Avalonia.Input.Pointer(1005, PointerType.Mouse, true);
            var from = GlyphInWindow(start);
            var to = GlyphInWindow(start + expected.Length - 1);
            reader.RaiseEvent(new PointerPressedEventArgs(reader, pointer, window, from, 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
            reader.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, reader, pointer, window, to, 1,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            Check(reader.Cursor is not null, "Dragging a page text hit uses the text cursor");
            reader.RaiseEvent(new PointerReleasedEventArgs(reader, pointer, window, to, 2,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            var (offset, length) = ((int, int))Call("PageSelectionRange", page, text.Text.Length)!;
            Check(text.Text.Substring(offset, length) == expected && reading.Index == page,
                "Dragging OCR text selects the recognized string for copying without issuing a page turn");
            Check(OpenCopyMenu().IsEnabled, "Context copy is enabled for selected OCR text");
            reader.ContextMenu!.Close();
            var paste = new KeyEventArgs { Key = Key.V, KeyModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control,
                RoutedEvent = InputElement.KeyDownEvent, Source = reader };
            Call("OnGlobalKeyDown", reader, paste);
            Check(paste.Handled, "Page text selection keeps the reading area read-only");
        }

        static SKBitmap Decode(Bitmap bitmap)
        {
            using var memory = new MemoryStream();
            bitmap.Save(memory);
            memory.Position = 0;
            return SKBitmap.Decode(memory);
        }
    }

    private static void CheckWindowsOcrLineEdges()
    {
        var lineAbove = Line(30, 10, "上一行仍然完整");
        var lineBelow = Line(30, 86, "下一行照常保留");
        var shortened = Line(50, 48, "保留原文");
        var originalWords = shortened.Words.ToArray();
        var alternate = Line(30, 48, "要保留错文。");
        List<WindowsOcr.OcrLine> lines = [lineAbove, shortened, lineBelow];
        WindowsOcr.CompleteLines(lines, () => [lineAbove, alternate, lineBelow], default);
        Check(Contents(shortened) == "要保留原文。" && shortened.Words.Skip(1).Take(originalWords.Length).SequenceEqual(originalWords)
            && shortened.Words[0] == alternate.Words[0] && shortened.Words[^1] == alternate.Words[^1],
            "Windows OCR recovers both line edges with their boxes without replacing words already recognized");

        var continuation = Line(50, 48, "再读一行。");
        var detachedHead = Line(30, 49, "请");
        lines = [lineAbove, continuation, detachedHead, lineBelow];
        WindowsOcr.CompleteLines(lines, () => null, default);
        Check(lines.Count == 3 && Contents(lines[1]) == "请再读一行。" && lines[1].Words[0] == detachedHead.Words[0],
            "Windows OCR joins an isolated line head to its original row and keeps its coordinates");

        var body = Line(30, 48, "正文到这");
        var separateColumn = Line(150, 48, "注释");
        lines = [lineAbove, body, separateColumn, lineBelow];
        WindowsOcr.CompleteLines(lines, () => [Line(30, 48, "正文到这"), separateColumn], default);
        Check(lines.Count == 4 && Contents(lines[1]) == "正文到这" && Contents(lines[2]) == "注释",
            "A nearby separate column retains its own words and reading line");

        var indent = Line(50, 48, "另起一段");
        lines = [lineAbove, indent, lineBelow];
        WindowsOcr.CompleteLines(lines, () => [Line(30, 48, "假另一段")], default);
        Check(Contents(indent) == "另起一段", "A differing OCR line cannot fill an ordinary indent without a matching boundary");

        static WindowsOcr.OcrLine Line(int x, int y, string value) => new(value.Select((character, index) =>
            new WindowsOcr.OcrWord(character.ToString(), new Rect(x + index * 20, y, 16, 20))).ToList());
        static string Contents(WindowsOcr.OcrLine line) => string.Concat(line.Words.Select(word => word.Text));
    }

    private static void WriteMixedPdfFixture(string path)
    {
        using var scan = new SKBitmap(720, 960);
        using var canvas = new SKCanvas(scan);
        canvas.Clear(SKColors.White);
        using var face = SKTypeface.FromFamilyName("Arial");
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true, TextSize = 66, Typeface = face };
        canvas.DrawText("Book Reader", 90, 240, paint);
        using var chinese = SKTypeface.FromFamilyName(OperatingSystem.IsMacOS() ? "PingFang SC" : "Microsoft YaHei");
        paint.Typeface = chinese;
        canvas.DrawText("中文扫描文字", 90, 380, paint);
        using var jpeg = scan.Encode(SKEncodedImageFormat.Jpeg, 95);
        canvas.Clear(SKColors.White);
        using var background = scan.Encode(SKEncodedImageFormat.Jpeg, 95);
        const int pageCount = 12;
        const int firstExtraStream = 7 + pageCount;
        const int backgroundImage = firstExtraStream + 7;
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count {pageCount} /Kids [{string.Join(' ', Enumerable.Range(7, pageCount).Select(page => $"{page} 0 R"))}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            Stream("BT /F1 25 Tf 40 295 Td (Hello Book) Tj ET\n"),
            Stream("q 360 0 0 480 0 0 cm /Im Do Q\n"),
            Image(jpeg)
        };
        for (var page = 0; page < pageCount; page++)
        {
            var picture = page is 1 or 3 or 4 or 8 or 9 ? 6 : page >= 10 ? backgroundImage : 0;
            var resources = "/Font << /F1 3 0 R >>" + (picture > 0 ? $" /XObject << /Im {picture} 0 R >>" : "");
            var crop = page == 2 ? "/CropBox [20 40 320 400] /Rotate 90" : "";
            var content = page switch
            {
                1 => 5, <= 2 => 4,
                3 => firstExtraStream + 1, 4 => firstExtraStream + 2,
                >= 8 => firstExtraStream + page - 5,
                _ => firstExtraStream
            };
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 360 480] {crop} /Resources << {resources} >> /Contents {content} 0 R >>");
        }
        objects.Add(Stream("BT /F1 30 Tf 40 295 Td (Other page) Tj ET\n"));
        const string fullPageImage = "q 360 0 0 480 0 0 cm /Im Do Q\n";
        objects.Add(Stream(fullPageImage + "BT /F1 14 Tf -200 -200 Td (Outside page) Tj ET\n"));
        objects.Add(Stream(fullPageImage + "BT /F1 14 Tf 178 12 Td (4) Tj ET\n"));
        objects.Add(Stream(fullPageImage + "BT /F1 8 Tf 12 236 Td (FILE ID) Tj ET\n"));
        const string centerLabel = "BT /F1 20 Tf 105 192 Td (REVIEW COPY) Tj ET\n";
        objects.Add(Stream(fullPageImage + centerLabel));
        objects.Add(Stream(fullPageImage + "BT /F1 15 Tf 52 330 Td 24 TL (Digital body paragraph, first line.) Tj"
            + " T* (Native text on the second line.) Tj T* (A third line in the original PDF.) Tj ET\n"));
        objects.Add(Stream(fullPageImage + centerLabel));
        objects.Add(Image(background));
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(path, pdf.ToString(), Encoding.ASCII);

        static string Stream(string value, string dictionary = "") => $"<< {dictionary} /Length {value.Length} >>\nstream\n{value}endstream";
        static string Image(SKData pixels) => Stream(Convert.ToHexString(pixels.ToArray()) + ">\n",
            "/Type /XObject /Subtype /Image /Width 720 /Height 960 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter [/ASCIIHexDecode /DCTDecode]");
    }
}
