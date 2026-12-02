using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckTextReader(string fixture)
    {
        CheckTextAppearance(fixture);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string symbolName = "包豪斯\uf022大师和学生们.pdf";
        var displayName = GlyphSafeText.ForLayout(symbolName);
        Check(displayName.Length == symbolName.Length && displayName.EndsWith("大师和学生们.pdf"), "Missing filename symbol does not consume following Chinese or alter UTF-16 positions");
        using (var layout = GlyphSafeText.CreateLayout(symbolName + " 𠮷𡃁𰻞 日本語かな 한국어", Avalonia.Media.Typeface.Default, 18, Avalonia.Media.Brushes.Black, 800))
        {
            var runs = layout.TextLines.SelectMany(line => line.TextRuns).Select(run => run.GetType().GetProperty("GlyphRun")?.GetValue(run)).OfType<Avalonia.Media.GlyphRun>().ToArray();
            Check(runs.Length > 0 && runs.All(run => run.GlyphInfos.All(glyph => glyph.GlyphIndex != 0)), "System font fallback renders Chinese after a private symbol and supplementary CJK text without missing glyphs");
        }
        var casePath = Path.Combine(fixture, "case.txt"); File.WriteAllText(casePath, "alpha ALPHA alpha 甲甲甲", new UTF8Encoding(false));
        var caseOpen = TextDocument.OpenAsync(casePath, "auto", default); Pump(caseOpen);
        using (var doc = caseOpen.Result)
        {
            var sensitive = doc.FindAsync("ALPHA", 0, false, default, true); Pump(sensitive);
            var insensitive = doc.FindAsync("ALPHA", 0, false, default); Pump(insensitive);
            var backwards = doc.FindAsync("alpha", doc.Length, true, default, true); Pump(backwards);
            Check(sensitive.Result == 6 && insensitive.Result == 0 && backwards.Result == 12, "Find supports case-sensitive, insensitive and backward source searches");
            var exactCount = doc.CountMatchesAsync("ALPHA", default, true); Pump(exactCount);
            var foldedCount = doc.CountMatchesAsync("ALPHA", default); Pump(foldedCount);
            Check(exactCount.Result == 1 && foldedCount.Result == 3, "TXT counting uses the same case matching as navigation");
            var overlapCount = doc.CountMatchesAsync("甲甲", default); Pump(overlapCount);
            var overlapFirst = doc.FindAsync("甲甲", 0, false, default); Pump(overlapFirst);
            var overlapNext = doc.FindAsync("甲甲", overlapFirst.Result!.Value + 1, false, default); Pump(overlapNext);
            Check(overlapCount.Result == 2 && overlapNext.Result == overlapFirst.Result + 3,
                "Overlapping matches are counted and remain individually reachable by source offsets");
        }
        const string sentence = "第一章 开始阅读\r\n中文与 English，标点和空白保持。\n这是第二段。\n\n结尾😀\n";
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true), new UTF8Encoding(false), Encoding.Unicode, Encoding.BigEndianUnicode,
            new UTF32Encoding(false, true), new UTF32Encoding(true, true), Encoding.GetEncoding("gb18030") })
        {
            var path = Path.Combine(fixture, encoding.WebName + encoding.GetPreamble().Length + ".txt");
            File.WriteAllText(path, sentence, encoding);
            var open = TextDocument.OpenAsync(path, "auto", default); Pump(open, 30000); using var doc = open.Result;
            var reading = doc.ReadWindowAsync(doc.PreambleBytes, default); Pump(reading);
            Check(reading.Result.Text == sentence && doc.Encoding.CodePage == encoding.CodePage, "TXT auto decoding preserves content: " + encoding.WebName + "/BOM=" + encoding.GetPreamble().Length);
            Pump(doc.Indexing);
        }
        var legacy = Path.Combine(fixture, "legacy.txt"); File.WriteAllText(legacy, "日本語の文字、中文測試", Encoding.GetEncoding("shift_jis"));
        var manual = TextDocument.OpenAsync(legacy, "shift_jis", default); Pump(manual); using (var doc = manual.Result)
        {
            var read = doc.ReadWindowAsync(0, default); Pump(read);
            Check(read.Result.Text.Contains("日本語の文字"), "Manual TXT encoding can correct an ambiguous legacy file");
        }
        var book = Path.Combine(fixture, "large.txt");
        using (var writer = new StreamWriter(book, false, new UTF8Encoding(false)))
        {
            writer.WriteLine("TXT 阅读测试：中文 English 123，保留段落和自动换行。\n");
            for (var i = 0; i < 190000; i++) writer.WriteLine($"第 {i:D6} 段：这是大型文本文档的一段内容。The reader keeps only a nearby text window. 😀");
            writer.WriteLine("独特的最终定位词 END_OF_BOOK");
        }
        var hash = SHA256.HashData(File.ReadAllBytes(book));
        var opening = Stopwatch.StartNew(); var load = TextDocument.OpenAsync(book, "auto", default); Pump(load, 30000);
        using (var doc = load.Result)
        {
            Check(doc.Length > 10 * 1024 * 1024, "TXT fixture exceeds 10 MiB without an artificial file-size refusal");
            var read = doc.ReadWindowAsync(0, default); Pump(read); Check(read.Result.Text.StartsWith("TXT 阅读测试") && read.Result.Text.Length <= 8192, "Large TXT first view is bounded and starts at the actual beginning");
            Console.WriteLine($"TXT first-window ms={opening.ElapsedMilliseconds}, bytes={doc.Length}");
            var middle = doc.ReadWindowAsync(doc.PositionAt(65.25), default); Pump(middle, 30000);
            Check(middle.Result.AnchorCharacter > 0 && middle.Result.Text.Length <= 8192 && !middle.Result.Text.Contains('\ufffd'), "Percentage seeking aligns UTF-8 characters and keeps a bounded window");
            Pump(doc.Indexing, 30000); Check(doc.CheckpointCount < doc.Length / 4000, "TXT sparse index grows by blocks rather than characters or rendered lines");
            var find = doc.FindAsync("独特的最终定位词", 0, false, default); Pump(find, 30000);
            Check(find.Result is { } offset && doc.PercentAt(offset) > 99, "Streaming TXT search locates a word near the end of a large file");
            var previous = doc.FindAsync("大型文本文档", doc.Length, true, default); Pump(previous, 30000);
            Check(previous.Result is not null, "Previous-match search scans in the background without a persistent index");
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            var canceled = doc.FindAsync("不存在的文字", 0, false, cancel.Token);
            try { Pump(canceled); throw new Exception("Search cancellation ignored"); }
            catch (OperationCanceledException) { Check(true, "TXT search cancellation is honored"); }
        }
        var unbroken = Path.Combine(fixture, "unbroken.txt");
        using (var file = File.Create(unbroken))
        {
            var block = Encoding.UTF8.GetBytes(new string('甲', 4096));
            for (var i = 0; i < 1024; i++) file.Write(block);
        }
        var denseOpen = TextDocument.OpenAsync(unbroken, "auto", default); Pump(denseOpen);
        using (var doc = denseOpen.Result)
        {
            var tail = doc.ReadWindowAsync(doc.PositionAt(99), default); Pump(tail, 30000);
            Check(tail.Result.Text.Length <= 8192 && tail.Result.Text.All(character => character == '甲'), "A greater-than-10-MiB paragraph is not materialized as one layout");
        }
        var compact = Path.Combine(fixture, "compact-index.txt");
        using (var file = File.Create(compact))
        {
            var block = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("甲😀abc", 1024)));
            for (var i = 0; i < 6000; i++) file.Write(block);
        }
        var compactOpen = TextDocument.OpenAsync(compact, "utf-8", default); Pump(compactOpen);
        using (var doc = compactOpen.Result)
        {
            Check(doc.IndexedBytes == 0, "Opening a large TXT does not start a full-file background index");
            Pump(doc.Indexing, 30000);
            Check(doc.CheckpointCount <= 4096, "TXT demand index storage stays bounded before navigation");
            foreach (var percent in new[] { 0d, 33.333, 70.123, 99.999, 100 })
            {
                var target = doc.PositionAt(percent); var read = doc.ReadWindowAsync(target, default); Pump(read, 30000);
                Check(!read.Result.Text.Contains('\ufffd') && Math.Abs(read.Result.ByteAt(read.Result.AnchorCharacter) - target) <= 4
                    && read.Result.Text.Length <= 8192, "Demand TXT positioning preserves bounded windows and encoding-aligned anchors at " + percent);
            }
            Check(doc.IndexedBytes < 65536, "Distant UTF-8 jumps align locally instead of scanning the intervening book");
        }
        var legacyDemand = Path.Combine(fixture, "legacy-demand-index.txt");
        using (var file = File.Create(legacyDemand))
        {
            var block = Encoding.GetEncoding("gb18030").GetBytes(string.Concat(Enumerable.Repeat("甲😀abc", 1024)));
            for (var i = 0; i < 6000; i++) file.Write(block);
        }
        var legacyOpen = TextDocument.OpenAsync(legacyDemand, "gb18030", default); Pump(legacyOpen);
        using (var doc = legacyOpen.Result)
        {
            Check(doc.IndexedBytes == 0, "Legacy multibyte documents remain unindexed until a position is requested");
            var tail = doc.ReadWindowAsync(doc.Length, default); Pump(tail, 30000);
            Check(doc.IndexedBytes == doc.BodyLength && doc.CheckpointCount <= 4096 && !tail.Result.Text.Contains('\ufffd'),
                "Ambiguous legacy byte boundaries use the cancellable bounded checkpoint index on demand");
        }
        var empty = Path.Combine(fixture, "empty.txt"); File.WriteAllBytes(empty, []);
        var emptyOpen = TextDocument.OpenAsync(empty, "auto", default); Pump(emptyOpen);
        using (var doc = emptyOpen.Result) { var read = doc.ReadWindowAsync(0, default); Pump(read); Check(read.Result.Text.Length == 0, "Empty TXT opens without an invalid offset or division by zero"); }
        foreach (var encoding in new Encoding[] { Encoding.Unicode, Encoding.BigEndianUnicode, new UTF32Encoding(false, true), Encoding.GetEncoding("gb18030") })
        {
            var path = Path.Combine(fixture, "boundary-" + encoding.WebName + ".txt");
            var original = string.Concat(Enumerable.Repeat("边界😀中文abc\r\n", 15000)); File.WriteAllText(path, original, encoding);
            var open = TextDocument.OpenAsync(path, "auto", default); Pump(open);
            using var doc = open.Result;
            var target = doc.ReadWindowAsync(doc.PositionAt(56.789), default); Pump(target, 30000);
            Check(!target.Result.Text.Contains('\ufffd') && target.Result.AnchorCharacter > 0, "TXT random-position alignment keeps multibyte characters intact: " + encoding.WebName);
        }
        var cross = Path.Combine(fixture, "cross.txt");
        File.WriteAllText(cross, new string('a', 8190) + "跨边界目标词" + new string('b', 8186) + "😀" + new string('b', 814), new UTF8Encoding(false));
        var crossOpen = TextDocument.OpenAsync(cross, "auto", default); Pump(crossOpen);
        using (var doc = crossOpen.Result)
        {
            var found = doc.FindAsync("跨边界目标词", 0, false, default); Pump(found);
            Check(found.Result == 8190, "TXT search finds a match spanning a streaming buffer boundary");
            var crossCount = doc.CountMatchesAsync("跨边界目标词", default); Pump(crossCount);
            var crossPrevious = doc.FindAsync("跨边界目标词", 8191, true, default); Pump(crossPrevious);
            Check(crossCount.Result == 1 && crossPrevious.Result == found.Result,
                "TXT count and previous match recognize a hit completed beyond the boundary");
            var emojiCount = doc.CountMatchesAsync("😀", default); Pump(emojiCount);
            Check(emojiCount.Result == 1, "A complete supplementary character carried across buffer boundaries counts only once");
            File.AppendAllText(cross, "changed");
            var stale = doc.ReadWindowAsync(0, default);
            try { Pump(stale); throw new Exception("Changed source accepted"); }
            catch (Exception) when (stale.IsFaulted && stale.Exception!.GetBaseException().GetType().Name == "ContentSourceChangedException")
            { Check(true, "Changed TXT requests a refresh instead of mixing source versions"); }
        }

        var settings = Directory.CreateDirectory(Path.Combine(fixture, "settings")).FullName;
        var window = new MainWindow(new RecentFilesStore(Path.Combine(settings, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(settings, "sort.json")), thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(settings, "thumb.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(settings, "theme.json")), playbackSettings: new PlaybackSettingsStore(Path.Combine(settings, "play.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(settings, "window.json")), locationProvider: () => [])
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Get(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] values) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, values);
        try
        {
            window.Show(); Pump((Task)Call("OpenFilePath", book)!, 30000); Layout(window, 1400, 1000); Pump(Task.Delay(100));
            var view = window.FindControl<TextReaderView>("TextView")!;
            const BindingFlags layoutFlags = BindingFlags.NonPublic | BindingFlags.Instance;
            object? CurrentLayout() => TextPageLayouts(view.Surface).FirstOrDefault();
            var initialLayout = CurrentLayout();
            var indexedBeforeStyleChange = view.Surface.Document!.IndexedBytes;
            for (var i = 1; i <= 100; i++) view.Surface.SetZoom(1 + i / 100d);
            Check(ReferenceEquals(initialLayout, CurrentLayout()),
                "A burst of TXT zoom changes queues one final reflow instead of synchronously rebuilding each intermediate size");
            Pump(Task.Delay(30));
            Check(view.Surface.Zoom == 2 && !ReferenceEquals(initialLayout, CurrentLayout()),
                "The queued TXT reflow renders the final zoom and discards intermediate layout work");
            Check(view.Surface.Document!.IndexedBytes == indexedBeforeStyleChange,
                "TXT display-size changes reflow text without advancing or rebuilding the byte index");
            var settledLayout = CurrentLayout();
            view.Surface.SetZoom(2); Pump(Task.Delay(10));
            Check(ReferenceEquals(settledLayout, CurrentLayout()), "An unchanged TXT zoom reuses its existing layout");
            typeof(TextReadingSurface).GetMethod("Reflow", layoutFlags)!.Invoke(view.Surface, null);
            Check(ReferenceEquals(settledLayout, CurrentLayout()), "TXT geometry with unchanged layout inputs reuses shaped text");
            view.Surface.SetZoom(1); Pump(Task.Delay(30));
            Check(!window.FindControl<MenuItem>("TextFindMenu")!.IsEnabled && !window.FindControl<MenuItem>("TextFindMenu")!.IsVisible, "Reader Find menu remains hidden and disabled for TXT");
            Check(view.IsVisible && view.Surface.RetainedCharacters <= 8192, "Local TXT opens in the reader with bounded text retention");
            var firstPosition=view.Surface.Position;
            window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(()=>!view.Surface.IsLoading&&!view.Interaction.Turning&&!view.Interaction.Formatting&&!view.IsTurning&&view.Surface.Position>firstPosition);
            Check(window.FindControl<MenuItem>("PreviousPageMenu")!.IsEnabled&&view.Surface.RightPageText=="",
                "Single-page Next menu uses paginated navigation and enables Previous");
            view.Surface.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Left});
            WaitUntil(()=>!view.Surface.IsLoading&&!view.Interaction.Turning&&!view.Interaction.Formatting&&!view.IsTurning&&view.Surface.Position==firstPosition);
            Check(!view.Surface.CanTurnPrevious,"Single-page Left key returns to the exact first page");
            var paper = view.Surface.Parent as Control;
            Check(paper is not null && Math.Abs(paper.Bounds.Width / paper.Bounds.Height - 210d / 297) < .02, "TXT narrow paper retains portrait A4 proportions");
            var previousSize = window.ClientSize;
            void MinimumLayout()
            {
                window.Width = window.MinWidth; window.Height = window.MinHeight; Pump(Task.Delay(150));
                Layout(window, window.ClientSize.Width, window.ClientSize.Height);
            }
            void MinimumSnapshot(string name)
            {
                using var image = new RenderTargetBitmap(PixelSize.FromSize(window.ClientSize, 1));
                window.Opacity = 1; image.Render(window); image.Save(Path.Combine(fixture, name)); window.Opacity = 0;
            }
            void FooterFits()
            {
                var footer = window.FindControl<Border>("ReadingFooter")!;
                var navigation = window.FindControl<StackPanel>("PageNavigationControls")!;
                var zoom = (Control)window.FindControl<TextBox>("ZoomPercentInput")!.Parent!;
                Check(navigation.TranslatePoint(default, footer)!.Value.X >= 0
                    && navigation.TranslatePoint(default, footer)!.Value.X + navigation.Bounds.Width <= zoom.TranslatePoint(default, footer)!.Value.X
                    && zoom.TranslatePoint(default, footer)!.Value.X + zoom.Bounds.Width <= footer.Bounds.Width,
                    "Minimum reader width keeps complete TXT navigation separate from zoom controls");
            }
            MinimumLayout(); FooterFits();
            Check(window.FindControl<Grid>("ReaderArea")!.Bounds.Width >= 1279.5 && window.FindControl<Grid>("ReaderArea")!.Bounds.Height >= 719.5
                && paper!.Bounds.Width >= 497.5 && paper.Bounds.Height >= 703.5,
                $"Minimum TXT single-page window reserves 1280-by-720 reading with a proportional paper (actual {paper!.Bounds.Size})");
            MinimumSnapshot("text-minimum-portrait.png");
            Call("PageLayoutClick", null, new Avalonia.Interactivity.RoutedEventArgs()); MinimumLayout(); FooterFits();
            Check(window.FindControl<Grid>("ReaderArea")!.Bounds.Width >= 1279.5 && window.FindControl<Grid>("ReaderArea")!.Bounds.Height >= 719.5
                && paper.Bounds.Width >= 1007 && paper.Bounds.Height >= 703.5,
                $"Minimum TXT double-page window keeps 1280-by-720 reading and equal proportional papers (actual {paper.Bounds.Size})");
            MinimumSnapshot("text-minimum-landscape.png");
            Call("PageLayoutClick", null, new Avalonia.Interactivity.RoutedEventArgs());
            window.Width = previousSize.Width; window.Height = previousSize.Height; Layout(window, 1400, 1000);
            using (var picture = new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1))) { window.Opacity = 1; picture.Render(window); picture.Save(Path.Combine(fixture, "text-narrow.png")); window.Opacity = 0; }
            Pump(view.JumpAsync(40.5), 30000); var at = view.Percent;
            Check(Math.Abs(at - 40.5) < .1, "TXT percentage jump reaches the requested source position");
            Call("PageLayoutClick", null, new Avalonia.Interactivity.RoutedEventArgs()); Layout(window, 1400, 1000);
            WaitUntil(() => !view.Surface.IsLoading&&!view.Interaction.Turning&&!view.Interaction.Formatting);
            Check(Math.Abs(view.Surface.LeftPaper.Width / view.Surface.LeftPaper.Height - 210d / 297) < .02 && Math.Abs(view.Percent - at) < .1, "TXT wide view shows two A4 pages at the source position");
            Call("SetCustomZoom", 150d); Layout(window, 1400, 1000);
            WaitUntil(()=>!view.Interaction.Formatting&&!view.Surface.IsLoading);
            Check(view.Zoom==1 && Math.Abs(view.Percent - at) < .1
                &&!window.FindControl<TextBox>("ZoomPercentInput")!.IsEnabled&&!window.FindControl<Button>("ZoomPresetButton")!.IsEnabled,
                "TXT rejects custom zoom and disables zoom controls without changing reading progress");
            Check(!window.FindControl<MenuItem>("RotateLeftMenu")!.IsEnabled && !window.FindControl<Button>("AutoPlayButton")!.IsEnabled, "Image rotation and autoplay are disabled for TXT");
            Check(window.FindControl<TextBlock>("PageNumberText")!.Text!.StartsWith("页码：") && !window.FindControl<TextBox>("PageJumpInput")!.Text!.Contains('%') && Equals(window.FindControl<Button>("FirstPageButton")!.Content, "首页"), "TXT footer uses page numbers with first/last navigation");
            var before = view.Percent; view.Scroll(500); Pump(Task.Delay(200));
            Check(view.Percent > before, "TXT page commands advance to the next pair of pages");
            for (var i = 0; i < 100; i++) { view.Scroll(300); if (i % 5 == 0) Pump(Task.Delay(8)); }
            WaitUntil(() => !view.Surface.IsLoading&&!view.Interaction.Turning&&!view.Interaction.Formatting, 30000);
            Check(view.Percent > before && view.Surface.RetainedCharacters <= 131072, "Rapid TXT page turns drain accumulated input while keeping the layouts bounded");
            var jumps = new[] { view.JumpAsync(90), view.JumpAsync(10), view.JumpAsync(60.25) }; Pump(Task.WhenAll(jumps), 30000);
            Check(Math.Abs(view.Percent - 60.25) < .1, "Rapid TXT percentage jumps publish only the final target");
            view.Surface.RaiseEvent(new KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Key.End });
            WaitUntil(() => !view.Surface.IsLoading&&!view.Interaction.Turning&&!view.Interaction.Formatting && view.Percent == 100, 30000); Check(view.Percent == 100, "TXT End key displays the real end of the source");
            view.Surface.RaiseEvent(new KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Key.Home });
            WaitUntil(() => !view.Surface.IsLoading&&!view.Interaction.Turning&&!view.Interaction.Formatting && view.Percent < .001, 30000); Check(view.Percent < .001, "TXT Home key returns to the source beginning");
            var input = window.FindControl<TextBox>("PageJumpInput")!; input.Text = "NaN"; Call("JumpPageClick", null, new Avalonia.Interactivity.RoutedEventArgs());
            Check(!input.IsEnabled||window.FindControl<TextBlock>("PageJumpError")!.IsVisible, "TXT numbered input waits for counting or rejects non-integer input");
            Check(!view.FindVisible, "TXT opens in ordinary reading with the find strip hidden");
            var paperHeight = paper.Bounds.Height;
            var readerArea = window.FindControl<Grid>("ReaderArea")!;
            Check((bool)Call("BeginReadingPointer", new Point(200, 200), MouseButton.Right, true)!,
                "TXT accepts the standard right-button hold on the document");
            WaitUntil(() => (Get("activeContextMenu") as ContextMenu)?.IsOpen == true);
            var menu = (ContextMenu)Get("activeContextMenu")!;
            var commands = menu.Items.OfType<MenuItem>().ToArray();
            var selectIndex = Array.FindIndex(commands, item => Equals(item.Header, "文字识别"));
            Check(selectIndex >= 0 && commands.Skip(selectIndex).Take(3).Select(item => item.Header)
                .SequenceEqual(new[] { "文字识别", "页面内查找", "复制" }) && !commands[selectIndex + 2].IsEnabled,
                "TXT context menu orders text selection, find and copy, with copy disabled for an empty selection");
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "页面内查找"))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            Layout(window, 1400, 1000);
            WaitUntil(() => ReferenceEquals(window.FocusManager?.GetFocusedElement(), view.FindInput));
            Check(view.FindInput.IsFocused, "Closing the reading context menu leaves focus in the search input");
            var findPanel = view.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "TextFindPanel");
            var findRow = (Grid)view.FindInput.Parent!;
            var previous = findRow.Children.OfType<Button>().Single(control => control.Name == "TextFindPrevious");
            var next = findRow.Children.OfType<Button>().Single(control => control.Name == "TextFindNext");
            var results = findRow.Children.OfType<TextBlock>().Single(control => control.Name == "TextFindResultCount");
            Check(view.FindVisible && !window.OwnedWindows.Any() && Math.Abs(paper.Bounds.Height - paperHeight) < .1
                && findPanel.TranslatePoint(default, view)!.Value.Y + findPanel.Bounds.Height >= view.Bounds.Height - 12,
                "Right hold opens the bottom search strip without resizing the paper or opening a window");
            Check(previous.TranslatePoint(default, findPanel)!.Value.X < view.FindInput.TranslatePoint(default, findPanel)!.Value.X
                && view.FindInput.TranslatePoint(default, findPanel)!.Value.X < next.TranslatePoint(default, findPanel)!.Value.X,
                "Previous and next flank the input");
            view.FindInput.Text = "大型文本文档";
            view.FindInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            WaitUntil(() => view.Surface.Highlight is not null);
            var firstMatch = view.Surface.Highlight;
            var firstSearchPage = view.Surface.Position;
            Check(view.Surface.IsFocused, "A search started from the input returns keyboard focus on the first hit");
            view.Surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            WaitUntil(() => view.Surface.Position > firstSearchPage && !view.Surface.IsLoading && view.Interaction.CanNavigate, 30000);
            Check(view.FindVisible, "Arrow keys turn the page during full-document search counting");
            next.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => view.Surface.Highlight is { } match && match.Position > firstMatch!.Value.Position);
            previous.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => view.Surface.Highlight == firstMatch);
            WaitUntil(() => results.Text == "1/190000", 30000);
            Layout(window, 1400, 1000);
            Check(results.IsVisible && results.Bounds.X >= view.FindInput.Bounds.Right && results.Bounds.Right <= next.Bounds.X,
                "TXT displays the current ordinal and full-document total to the right of the input");
            Pump(view.FindAsync(false));
            Check(results.Text == "2/190000" && view.Surface.Highlight!.Value.Position > firstMatch!.Value.Position,
                "Next advances both the highlight and the ordinal after counting completes");
            Pump(view.FindAsync(true));
            Check(results.Text == "1/190000" && view.Surface.Highlight == firstMatch,
                "Previous returns the ordinal and highlight together");
            Check(ReferenceEquals(findPanel.Child, findRow) && !findPanel.GetVisualDescendants().OfType<SelectableTextBlock>().Any(),
                "The bottom search strip contains the query and arrows without an excerpt box");
            view.FindInput.Text = "独特的最终定位词";
            Check(!results.IsVisible, "Editing the query immediately clears the previous count");
            Pump(view.FindAsync(false), 30000); WaitUntil(() => results.Text == "1/1", 30000); Layout(window, 1400, 1000);
            Check(view.Percent > 99 && view.Surface.Highlight is not null, "TXT search navigates to and highlights a distant match");
            var endPosition = view.Surface.Position;
            var endMatch = view.Surface.Highlight;
            Pump(view.FindAsync(false), 30000);
            Check(view.Surface.Position == endPosition && view.Surface.Highlight == endMatch && results.Text == "1/1",
                "No further match preserves the current location, highlight and ordinal");
            var surface = view.Surface;
            var rectangles = (IReadOnlyList<Rect>)typeof(TextReadingSurface).GetMethod("HighlightRectangles", flags)!.Invoke(surface, null)!;
            var firstLine = rectangles.Where(rect => Math.Abs(rect.Y - rectangles[0].Y) < .1).ToArray();
            var pointer = new Avalonia.Input.Pointer(1179, PointerType.Mouse, true);
            var start = surface.TranslatePoint(new Point(firstLine.Min(rect => rect.X) + .2, firstLine[0].Center.Y), window)!.Value;
            var finish = surface.TranslatePoint(new Point(firstLine.Max(rect => rect.Right) - .2, firstLine[0].Center.Y), window)!.Value;
            void Move(Point point, RawInputModifiers modifiers = RawInputModifiers.None) =>
                surface.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, surface, pointer, window, point, 1,
                    new PointerPointProperties(modifiers, PointerUpdateKind.Other), KeyModifiers.None));
            Move(start);
            var ibeam = typeof(TextReadingSurface).GetField("findTextCursor", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);
            Check(ReferenceEquals(surface.Cursor, ibeam), "Hovering eligible in-page text uses the I-beam cursor");
            surface.RaiseEvent(new PointerPressedEventArgs(surface, pointer, window, start, 2,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            Move(finish, RawInputModifiers.LeftMouseButton);
            surface.RaiseEvent(new PointerReleasedEventArgs(surface, pointer, window, finish, 3,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            var selection = typeof(TextReadingSurface).GetMethod("SelectedFindBytes", flags)!.Invoke(surface, null);
            Check(selection is ValueTuple<long, long> && surface.Position == endPosition,
                "Dragging on paper selects original text without turning the page");
            var readSelection = (Task<string>)typeof(TextReadingSurface).GetMethod("ReadSelectedFindTextAsync", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, [view.Document, selection, CancellationToken.None])!;
            Pump(readSelection);
            Check(readSelection.Result == "独特的最终定位词", "Copy reads the exact selected original text through source byte mapping");
            Call("ShowFileContextMenu", readerArea, Call("ReadingOperationTarget", (Point?)null));
            Check(readerArea.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "复制")).IsEnabled,
                "TXT context copy is enabled for the current text selection");
            readerArea.ContextMenu.Close();
            var paste = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.V,
                KeyModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control };
            surface.RaiseEvent(paste);
            Check(paste.Handled && surface.Position == endPosition, "Paste is consumed by the read-only paper selection");
            var findBar = (Border)((Grid)view.FindInput.Parent!).Parent!;
            var previousTheme = Application.Current!.RequestedThemeVariant;
            try
            {
                var beforeThemePosition = view.Surface.Position;
                Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
                Layout(window, 1400, 1000);
                Check(findBar.Background is Avalonia.Media.ISolidColorBrush { Opacity: .7, Color: { A: 255, R: < 64 } },
                    "TXT search uses a 70% opaque dark strip in light mode");
                using (var lightPicture = new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size, 1)))
                { window.Opacity = 1; lightPicture.Render(window); lightPicture.Save(Path.Combine(fixture, "text-find-light.png")); window.Opacity = 0; }
                Call("ToggleThemeClick", null, new Avalonia.Interactivity.RoutedEventArgs()); Pump(Task.Delay(50));
                Check(view.Surface.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark && view.Surface.Position == beforeThemePosition,
                    "The sidebar theme toggle switches the TXT reader to dark mode without moving the match");
                Check(findBar.Background is Avalonia.Media.ISolidColorBrush { Opacity: .7, Color: { A: 255, R: > 224 } },
                    "TXT search uses a 70% opaque light strip in dark mode");
                using var picture = new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1)); window.Opacity = 1; picture.Render(window);
                picture.Save(Path.Combine(fixture, "text-dark-window.png")); window.Opacity = 0;
            }
            finally { Application.Current.RequestedThemeVariant = previousTheme; }
            view.FindInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(!view.FindVisible && view.Surface.Highlight is null && view.Surface.Position == endPosition,
                "Escape closes search and clears highlighting at the current reading location");
            Move(start);
            Check(surface.Cursor is null, "Closing search restores the normal pointer on the same text");
            Call("ShowFileContextMenu", readerArea, Call("CurrentOperationTarget"));
            menu = (ContextMenu)Get("activeContextMenu")!;
            Check(!menu.Items.OfType<MenuItem>().Any(item => item.Header?.ToString()?.StartsWith("编码：") == true), "TXT encoding is managed in settings and absent from the reader context menu");
            Check(!menu.Items.OfType<MenuItem>().Any(item => item.Header?.ToString() is "单页" or "双页"
                || item.Header?.ToString()?.StartsWith("文本方向：") == true),
                "TXT reader menu leaves layout and writing direction to their existing controls");
            menu.Close();
            Pump(view.JumpAsync(55), 30000); Pump((Task)Call("ChangeTextEncoding", "utf-8")!, 30000);
            Check(view.Document!.EncodingChoice == "utf-8" && Math.Abs(view.Percent - 55) < .1, "Changing TXT encoding preserves progress and stays read-only");
            var state = Call("CaptureNavigationState")!; var moved = Path.Combine(fixture, "moved.txt"); File.Move(book, moved, true);
            Pump((Task)Call("RefreshAfterFileChangesAsync", new FileChange[] { new(book, moved, false) }, state, 0)!, 30000); Layout(window, 1400, 1000);
            Check(view.IsVisible && view.Document?.EncodingChoice == "utf-8" && Math.Abs(view.Percent - 55) < .1 && view.Zoom==1,
                "Moving TXT restores its encoding, font size and percentage at the actual new path");
            using (var picture = new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1))) { window.Opacity = 1; picture.Render(window); picture.Save(Path.Combine(fixture, "text-wide.png")); window.Opacity = 0; }
            Check(SHA256.HashData(File.ReadAllBytes(moved)).SequenceEqual(hash), "TXT reading, search and encoding selection leave source bytes unchanged");
            view.ShowFind();
            Check(view.FindVisible, "Search can reopen before leaving a TXT file");
            view.Surface.SetZoom(1.25);
            Call("ShowFolderView"); Pump(Task.Delay(30));
            Check(!view.IsVisible && view.Document is null && CurrentLayout() is null,
                "Leaving TXT cancels queued layout work and releases its document, indexing and layout");
            Check(window.MinHeight >= Math.Min(WindowLayoutMetrics.MinimumContentHeight, window.MaxHeight),
                "Leaving TXT retains the shared browser/reader content minimum height");
            Check(!window.FindControl<MenuItem>("TextFindMenu")!.IsEnabled && !view.FindVisible, "Folder navigation closes Find and disables its menu");
            var late = (Task)Call("OpenOffice", ContentLocation.Local(moved))!; Call("ShowFolderView"); Pump(late, 30000);
            Check(!view.IsVisible && view.Document is null, "A canceled TXT open cannot republish stale reader state");
            Pump((Task)Call("OpenFilePath", moved)!, 30000); Layout(window, 1400, 1000);
            Call("ShowPage"); Pump(Task.Delay(400));
            Check(view.IsVisible && Get("bitmap") is null && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible,
                "TXT never enters the image decode or page-turn pipeline");
            view.SetWide(false);Layout(window,1400,1000);WaitUntil(()=>!view.Surface.IsLoading&&!view.Interaction.Turning&&!view.Interaction.Formatting);
            CheckLiveTextSettings(window, view, moved, fixture);
            var numbered = Path.Combine(fixture, "search-window.txt");
            File.WriteAllText(numbered, string.Concat(Enumerable.Range(0, 1300)
                .Select(i => $"第 {i:0000} 行原文 {(i == 500 ? "预读范围唯一命中" : "这一行可用于命中附近的鼠标选择")}{(i is 100 or 500 or 1000 ? " 搜索序号样本" : "")}\n")));
            Pump((Task)Call("OpenFilePath", numbered)!, 30000);
            view.SetWide(false);
            Layout(window, 1470, 1030);
            WaitUntil(() => view.Surface.TotalPages >= 10 && !view.Surface.IsLoading && view.Interaction.CanNavigate);
            (Get("activeContextMenu") as ContextMenu)?.Close();
            view.ShowFind();
            var beforeMissing = surface.Position;
            view.FindInput.Text = "第";
            var supersededSearch = view.FindAsync(false);
            view.FindInput.Text = "不存在的关键词";
            Pump(Task.WhenAll(supersededSearch, view.FindAsync(false)));
            WaitUntil(() => results.Text == "0/0");
            Check(results.IsVisible && surface.Highlight is null && surface.Position == beforeMissing,
                "A replacement search with no matches publishes zero and preserves the reading position");
            view.FindInput.Text = "搜索序号样本";
            Pump(view.FindAsync(true));
            WaitUntil(() => results.Text == "0/3");
            Check(surface.Highlight is null, "A search with matches elsewhere shows the total and no current ordinal");
            Pump(view.JumpAsync(27));
            Pump(view.FindAsync(false));
            WaitUntil(() => results.Text == "2/3");
            Check(surface.Highlight is not null, "Searching from the middle shows the actual full-document ordinal");
            surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            WaitUntil(() => results.Text == "3/3");
            var lastOrdinalHit = surface.Highlight;
            Check(lastOrdinalHit is not null, "Enter from the reading surface still reaches the next search result");
            view.WrapSearch = true;
            Pump(view.FindAsync(false));
            Check(results.Text == "1/3" && surface.Highlight!.Value.Position < lastOrdinalHit!.Value.Position,
                "Wrapping forward shows the first result and ordinal");
            Pump(view.FindAsync(true));
            Check(results.Text == "3/3" && surface.Highlight == lastOrdinalHit, "Wrapping backward restores the last result and ordinal");
            view.WrapSearch = false;
            Pump(view.JumpAsync(0));
            view.FindInput.Text = "预读范围唯一命中";
            view.FindInput.Focus();
            view.FindInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            WaitUntil(() => surface.Highlight is not null && results.Text == "1/1");
            var region = typeof(TextReadingSurface).GetField("findSelectableBytes", flags)!;
            (long Start, long End) Region() => ((long, long))region.GetValue(surface)!;
            var hitPage = surface.CurrentPage!.Value;
            var hitByte = surface.Highlight!.Value.Position;
            var initialRegion = Region();
            Check(surface.PageNumberAt(initialRegion.End - 1) - surface.PageNumberAt(initialRegion.Start) + 1 == ReadingPrefetchWindow.MaximumPages,
                "The indexed search selection window covers six pages including the matched page");
            var margin = (double)surface.Appearance.PageMargin;
            var textPoint = new Point(margin + 3, margin + 5);
            void HoverPaper() => Move(surface.TranslatePoint(textPoint, window)!.Value);
            view.TurnAnimationEnabled = false;
            Check(surface.IsFocused && view.FindVisible, "Confirming a search result returns focus to the paper with search open");
            surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
            WaitUntil(() => surface.CurrentPage == hitPage + 1 && !surface.IsLoading && view.Interaction.CanNavigate);
            HoverPaper();
            Check(ReferenceEquals(surface.Cursor, ibeam), "A keyboard page turn within the search window exposes selectable text");
            surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
            WaitUntil(() => surface.CurrentPage == hitPage && !surface.IsLoading && view.Interaction.CanNavigate);
            var click = surface.TranslatePoint(textPoint, window)!.Value;
            surface.RaiseEvent(new PointerPressedEventArgs(surface, pointer, window, click, 4,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            Move(click + new Vector(1, 0), RawInputModifiers.LeftMouseButton);
            surface.RaiseEvent(new PointerReleasedEventArgs(surface, pointer, window, click, 5,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            WaitUntil(() => surface.CurrentPage == hitPage + 1 && !surface.IsLoading && view.Interaction.CanNavigate);
            Check(view.FindVisible && results.Text == "1/1", "A left click on selectable text turns the page with minor pointer jitter");
            window.FindControl<MenuItem>("PreviousPageMenu")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => surface.CurrentPage == hitPage && !surface.IsLoading && view.Interaction.CanNavigate);
            Check(view.FindVisible, "View menu page navigation works with the search strip open");
            Pump(view.JumpToPageAsync(hitPage + ReadingPrefetchWindow.MaximumPages));
            HoverPaper();
            Check(surface.Cursor is null, "Pages beyond the search window use the ordinary reading pointer");
            Layout(window, 1570, 1130);
            WaitUntil(() => !surface.IsLoading && surface.TotalPages >= 10 && region.GetValue(surface) is not null && Region() != initialRegion);
            var resized = Region();
            Check(surface.PageNumberAt(resized.End - 1) - surface.PageNumberAt(resized.Start) + 1 == ReadingPrefetchWindow.MaximumPages,
                "Resizing recomputes the selectable source range and keeps the six-page maximum");
            Pump(view.JumpToPageAsync(surface.PageNumberAt(hitByte)!.Value));
            var rowPage = surface.Position;
            var rowEnd = surface.TranslatePoint(new Point(surface.FirstPaper.Right - margin - 5, margin + 5), window)!.Value;
            var rowText = surface.TranslatePoint(new Point(surface.FirstPaper.Left + margin + 3, margin + 5), window)!.Value;
            Move(rowEnd);
            Check(ReferenceEquals(surface.Cursor, ibeam), "After resize the end of a short selectable row uses the same text cursor as its glyphs");
            surface.RaiseEvent(new PointerPressedEventArgs(surface, pointer, window, rowEnd, 4,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            Move(rowText, RawInputModifiers.LeftMouseButton);
            surface.RaiseEvent(new PointerReleasedEventArgs(surface, pointer, window, rowText, 5,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            Check(typeof(TextReadingSurface).GetMethod("SelectedFindBytes", flags)!.Invoke(surface, null) is ValueTuple<long, long>
                && surface.Position == rowPage,
                "After resize a drag can start at the end of a row and select back through its text");
            Move(surface.TranslatePoint(new Point(surface.FirstPaper.Left + margin / 2, margin + 5), window)!.Value);
            Check(surface.Cursor is null, "The outer margin stays outside the selectable text rows after resize");
        }
        finally { window.Close(); }
    }
}
