using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckFixedPageStrips(string fixture)
    {
        var images = Directory.CreateDirectory(Path.Combine(fixture,"images")).FullName;
        for (var i=0;i<12;i++)
        {
            using var bitmap = new SkiaSharp.SKBitmap(i == 4 ? 180 : 100,140);
            bitmap.Erase(new SkiaSharp.SKColor((byte)(32+i*17),70,120));
            using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png,100);
            File.WriteAllBytes(Path.Combine(images,$"{i:00}.png"),png.ToArray());
        }
        var archive = Path.Combine(fixture,"pages.cbz");
        using (var zip = ZipFile.Open(archive,ZipArchiveMode.Create))
            foreach (var path in Directory.GetFiles(images))
                zip.CreateEntryFromFile(path,Path.GetFileName(path));
        var pdf = SchedulingPdf(fixture,pageCount: 12,outlinePage: 9);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var preferences = new PageTurnStyleStore(null);
        preferences.Save(new(ReadingMode.Paginated, PageTurnStyle.ContinuousScroll),default);
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture,"recent.json")), locationProvider: () => [],
            pageTurnStyles: preferences, windowSettings: new WindowSettingsStore(Path.Combine(fixture,"window.json")));
        window.Show();
        try
        {
            var strip = window.FindControl<ReadingPageStrip>("PageStrip")!;
            var canvas = (Canvas)strip.Content!;
            var model = (ReadingSession)typeof(MainWindow).GetField("reading",flags)!.GetValue(window)!;
            var overlay = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
            var number = window.FindControl<TextBlock>("PageNumberText")!;
            var cache = (ReadingPageCache)typeof(MainWindow).GetField("pageCache",flags)!.GetValue(window)!;
            var count = typeof(ReadingPageStrip).GetProperty("RealizedPages", flags)!;
            int Realized() => (int)count.GetValue(strip)!;
            var leaves = (System.Collections.IDictionary)typeof(ReadingPageStrip).GetField("leaves", flags)!.GetValue(strip)!;
            bool Prepared(params int[] indices) => Realized() == indices.Length
                && leaves.Keys.Cast<int>().Order().SequenceEqual(indices);
            var open = typeof(MainWindow).GetMethod("OpenFilePath",flags)!;
            var jump = typeof(MainWindow).GetMethod("GoToReadingPage",flags)!;
            var returnToFiles = typeof(MainWindow).GetMethod("ShowFolderView",flags)!;
            void Open(string path)
            {
                Pump((Task)open.Invoke(window,[path])!,20000);
                Layout(window,1050,790);
                WaitUntil(() => strip.IsVisible && Realized() >= 2,12000);
            }
            void Wheel(double delta)
            {
                var presenter = strip.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>().First();
                presenter.RaiseEvent(new PointerWheelEventArgs(presenter,new Avalonia.Input.Pointer(8,PointerType.Mouse,true),
                    window,new Point(220,250),0,new PointerPointProperties(Avalonia.Input.RawInputModifiers.None,PointerUpdateKind.Other),
                    KeyModifiers.None,new Vector(0,delta)));
            }

            Open(Path.Combine(images,"00.png"));
            Check(model.Index == 0 && model.Pages.Count == 12 && strip.Extent.Height > strip.Viewport.Height && !overlay.IsVisible,
                "Local images open in one scrollable viewport");
            var prepared = canvas.Children.OfType<Image>().Where(image => image.Source is not null).OrderBy(Canvas.GetTop).ToArray();
            Check(Math.Abs(Canvas.GetTop(prepared[1]) - prepared[0].Height - 8) < .1,
                "Adjacent single-page images have the shared eight-pixel seam");
            var previous = strip.Offset.Y;
            Wheel(-5);
            WaitUntil(() => strip.Offset.Y > previous);
            Check(!overlay.IsVisible,"A real Avalonia wheel input advances the fixed-page viewport without animation");
            previous = strip.Offset.Y;
            window.FindControl<Grid>("ReaderArea")!.RaiseEvent(new KeyEventArgs { Key = Key.PageDown, RoutedEvent = InputElement.KeyDownEvent });
            WaitUntil(() => strip.Offset.Y > previous);
            Check(!overlay.IsVisible,"PageDown scrolls the viewport through the reading input path");
            jump.Invoke(window,[8]);
            WaitUntil(() => model.Index == 8 && number.Text!.Contains("9 / 12"));
            Check(strip.Offset.Y > previous && Realized() <= 6 && cache.Count <= 6,
                "A page jump moves the viewport, synchronizes numbering and bounds realized and cached pages");

            jump.Invoke(window,[0]);
            WaitUntil(() => model.Index == 0);
            window.FindControl<MenuItem>("PageLayoutMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => model.DoublePage && model.SpreadEnd == 1 && canvas.Children.OfType<Image>()
                .Where(image => image.Source is not null).GroupBy(Canvas.GetTop).Any(row => row.Count() == 2),12000);
            Check(model.DoublePage && !overlay.IsVisible && number.Text!.Contains("1–2"),
                "Continuous double-page reading lays out and numbers the first pair together");
            var properties = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
            string? PropertyName(string rows) => properties.FindControl<ItemsControl>(rows)!.Items
                .OfType<PropertyRow>().FirstOrDefault(row => row.Field == PropertyField.Name)?.Value;
            WaitUntil(() => PropertyName("PropertyRows") == "00.png" && PropertyName("SecondPropertyRows") == "01.png");
            Check(true, "The scrolling double-page viewport displays both files in its current group");
            WaitUntil(() => model.Index == 0 && Prepared(0,1,2,3),12000);
            Check(strip.Offset.Y == 0, "The opening image pair warms only its immediate successor");
            jump.Invoke(window,[2]);
            WaitUntil(() => model.Index == 2 && Prepared(0,1,2,3,4),12000);
            Check(model.SpreadStart == 2 && model.SpreadEnd == 3,
                "A single wide image counts once as the following spread, with no distant backfill");
            WaitUntil(() => PropertyName("PropertyRows") == "02.png" && PropertyName("SecondPropertyRows") == "03.png");
            jump.Invoke(window,[4]);
            WaitUntil(() => model.Index == 4 && model.SpreadStart == 4 && model.SpreadEnd == 4,12000);
            Check(Realized() <= 6,"A wide image occupies its own row in mixed double-page reading");
            returnToFiles.Invoke(window,null);
            Check(!strip.IsVisible && Realized() == 0,"Returning to the file list releases the realized rows");

            Open(archive);
            Check(model.Pages.Count == 12 && model.Current?.Location.MemberPath is not null,"An image archive uses the same scrolling adapter");
            returnToFiles.Invoke(window,null);
            Open(pdf);
            Check(model.Pages.Count == 12 && model.Current?.Location.DocumentPageIndex == 0,"PDF pages use the same scrolling adapter");
            if (!model.DoublePage) window.FindControl<MenuItem>("PageLayoutMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => model.DoublePage && Prepared(0,1,2,3),12000);
            WaitUntil(() => PropertyName("PropertyRows") == Path.GetFileName(pdf) && PropertyName("SecondPropertyRows") is null);
            Check(true, "Two PDF pages display a single set of properties for their shared file");
            Check(strip.Offset.Y == 0, "The opening PDF spread prepares only the next two physical pages");
            jump.Invoke(window,[4]);
            WaitUntil(() => model.SpreadStart == 4 && Prepared(2,3,4,5,6,7),12000);
            Check(model.SpreadEnd == 5, "The PDF window keeps exactly the current physical pair and the two neighboring pairs");
            var document = (OfficeDocumentPages)typeof(MainWindow).GetField("officePages",flags)!.GetValue(window)!;
            var outline = document.ReadChapters(default).Single();
            var jumpChapter = typeof(MainWindow).GetMethod("JumpPdfChapter",flags)!;
            Check((bool)jumpChapter.Invoke(window,[outline])!, "The PDF outline delegates to the scroll viewport");
            WaitUntil(() => model.Index == 9 && strip.Offset.Y > 0,12000);
            Check(model.Current?.Location.DocumentPageIndex == 9 && Realized() <= 6,"PDF navigation locates the requested source page in the strip");

            var switchMode = typeof(MainWindow).GetMethod("ApplyReadingPreferencesAsync",flags)!;
            Pump((Task)switchMode.Invoke(window,[new ReadingPreferences(ReadingMode.Unpaginated,PageTurnStyle.ContinuousScroll)])!);
            Check(strip.IsVisible && model.Index == 9 && model.Pages.Count == 12,
                "The unpaginated preference leaves PDF source pages and continuous page scrolling intact");
            void SetHorizontal(bool left) => Pump((Task)switchMode.Invoke(window,
                [new ReadingPreferences(Style: PageTurnStyle.HorizontalScroll, HorizontalLeft: left)])!);
            var pdfSpread = model.Group;
            SetHorizontal(false);
            WaitUntil(() => model.Index == 9 && strip.Offset.X > 0 && Enumerable.Range(pdfSpread.Start,pdfSpread.Count)
                .All(index => leaves.Contains(index)) && Realized() >= pdfSpread.Count,12000);
            Check(model.Group == pdfSpread && strip.Offset.Y == 0 && strip.Extent.Width > strip.Viewport.Width && !overlay.IsVisible,
                "Switching PDF to horizontal scroll preserves the current spread on the X axis");
            jump.Invoke(window,[0]);
            WaitUntil(() => model.Index == 0 && strip.Offset.X == 0 && Prepared(0,1,2,3),12000);
            var papers = canvas.Children.OfType<Image>().OrderBy(Canvas.GetLeft).ToArray();
            Check(Math.Abs(Canvas.GetLeft(papers[2]) - Canvas.GetLeft(papers[1]) - papers[1].Width - 8) < .1,
                "Horizontal PDF spreads have the same eight-pixel gap");
            Wheel(-2);
            WaitUntil(() => strip.Offset.X > 0);
            Check(model.Index == 0, "The wheel scrolls horizontally within the current PDF spread");
            SetHorizontal(true);
            WaitUntil(() => model.Index == 0 && strip.Offset.X >= strip.Extent.Width - strip.Viewport.Width - 1,12000);
            previous = strip.Offset.X;
            window.FindControl<Grid>("ReaderArea")!.RaiseEvent(new KeyEventArgs { Key = Key.Left, RoutedEvent = InputElement.KeyDownEvent });
            WaitUntil(() => model.Index == 2 && strip.Offset.X < previous,12000);
            Check(model.SpreadEnd == 3 && Realized() <= 6, "Left Arrow advances the mirrored PDF by a whole spread");
            jump.Invoke(window,[11]);
            WaitUntil(() => model.Index == 11 && strip.Offset.X <= 1,12000);
            window.FindControl<Grid>("ReaderArea")!.RaiseEvent(new KeyEventArgs { Key = Key.Left, RoutedEvent = InputElement.KeyDownEvent });
            Check(model.Index == 11 && !model.CanMoveNext, "Mirrored PDF reaches its last group at the left edge");
            jump.Invoke(window,[9]);
            WaitUntil(() => model.Index == 9 && Realized() >= pdfSpread.Count,12000);

            Pump((Task)switchMode.Invoke(window,[new ReadingPreferences(ReadingMode.Unpaginated,PageTurnStyle.Paper)])!);
            WaitUntil(() => !strip.IsVisible && window.FindControl<Image>("PageImage")!.Source is not null,12000);
            Check(model.Index == 9 && Realized() == 0,"Switching back to paper reading keeps the current PDF page and releases scroll leases");
            returnToFiles.Invoke(window,null);
            Pump((Task)switchMode.Invoke(window,[new ReadingPreferences(Style: PageTurnStyle.ContinuousScroll)])!);
            var office = Directory.CreateDirectory(Path.Combine(fixture,"office")).FullName;
            var docx = Path.Combine(office,"pages.docx");
            ResourcePackage(docx,new()
            {
                ["[Content_Types].xml"] = "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Override PartName='/word/document.xml' ContentType='application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml'/></Types>",
                ["word/document.xml"] = "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body><w:p><w:r><w:t>First sheet</w:t><w:br w:type='page'/><w:t>Second sheet</w:t></w:r></w:p></w:body></w:document>"
            });
            Open(docx);
            Check(model.Pages.Count == 2 && strip.IsVisible, "DOCX converted pages use the fixed-page scroll view");
            returnToFiles.Invoke(window,null);

            var pptx = Path.Combine(office,"slides.pptx");
            ResourcePackage(pptx,new()
            {
                ["[Content_Types].xml"] = "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Override PartName='/ppt/presentation.xml' ContentType='application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml'/></Types>",
                ["ppt/presentation.xml"] = "<p:presentation xmlns:p='http://schemas.openxmlformats.org/presentationml/2006/main' xmlns:r='http://schemas.openxmlformats.org/officeDocument/2006/relationships'><p:sldIdLst><p:sldId id='256' r:id='r1'/><p:sldId id='257' r:id='r2'/></p:sldIdLst><p:sldSz cx='12192000' cy='6858000'/></p:presentation>",
                ["ppt/_rels/presentation.xml.rels"] = "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='r1' Target='slides/a.xml'/><Relationship Id='r2' Target='slides/b.xml'/></Relationships>",
                ["ppt/slides/a.xml"] = "<p:sld xmlns:p='http://schemas.openxmlformats.org/presentationml/2006/main'><p:cSld><p:spTree/></p:cSld></p:sld>",
                ["ppt/slides/b.xml"] = "<p:sld xmlns:p='http://schemas.openxmlformats.org/presentationml/2006/main'><p:cSld><p:spTree/></p:cSld></p:sld>"
            });
            Open(pptx);
            Check(model.Pages.Count == 2 && model.SpreadEnd == 0 && strip.IsVisible,
                "PPTX slides share the scroll view and retain one slide per row");
            returnToFiles.Invoke(window,null);

            var animation = Directory.CreateDirectory(Path.Combine(fixture,"animated")).FullName;
            var gif = Path.Combine(animation,"00.gif");
            File.WriteAllBytes(gif,Convert.FromBase64String(AnimationFixtures["01.gif"]));
            File.Copy(Path.Combine(images,"01.png"),Path.Combine(animation,"01.png"));
            Open(gif);
            var animated = canvas.Children.OfType<Image>().Where(image => image.Source is not null).OrderBy(Canvas.GetTop).First();
            var frame = animated.Source;
            WaitUntil(() => !ReferenceEquals(frame,animated.Source),12000);
            Check(!overlay.IsVisible,"An animated image still plays inside the current scroll group");

        }
        finally { window.Close(); }
    }
}
