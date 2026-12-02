using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckOffice(string fixture)
    {
        var dates = new SpreadsheetNumberFormats(false, System.Globalization.CultureInfo.GetCultureInfo("zh-CN"));
        var serial = new DateTime(2026, 10, 25).ToOADate();
        string Serial(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Check(dates.Format(Serial(serial), 31, null) == "2026年10月25日", "Chinese built-in date format is displayed instead of XXXX");
        Check(dates.Format(Serial(serial), 164, "yyyy-mm-dd") == "2026-10-25", "Custom saved date uses Excel date tokens");
        Check(dates.Format(Serial(serial), 165, "[$-804]yyyy\"年\"m\"月\"d\"日\"") == "2026年10月25日", "Locale-tagged Chinese date format is accepted");
        Check(dates.Format("0.5", 20, null) == "12:00", "Time-only built-in does not acquire a spurious date prefix");
        Check(dates.Format("1.5", 46, null) == "36:00:00", "Elapsed hours remain a duration rather than a calendar date");
        Check(new SpreadsheetNumberFormats(true, System.Globalization.CultureInfo.InvariantCulture).Format(Serial(serial - 1462), 164, "yyyy-mm-dd") == "2026-10-25",
            "1904 workbook date system preserves the same calendar day");
        Check(dates.Format(Serial(serial), 164, "[") == "XXXX" && dates.Format("9999999", 31, null) == "XXXX", "Invalid formats and out-of-range dates retain XXXX");
        Check(SpreadsheetSurface.DisplayText(new("合并单元格标题", FontSize: 44d / 3), 300, 20) == "合并单元格标题",
            "Merged heading that fits a standard 15-point row is not replaced by XXXX because of font leading");
        Check(SpreadsheetSurface.DisplayText(new("合并标题\n第二行", FontSize: 44d / 3), 100, 40) == "合并标题\n第二行",
            "Vertical merged cell uses the actual glyph height across both rows");
        var wrappedHeading = new SpreadsheetCell("合并单元格需要自动换行的中文标题", FontSize: 44d / 3, Wrap: true, FontName: "Calibri");
        Check(SpreadsheetSurface.DisplayText(wrappedHeading, 180, 48) == wrappedHeading.Text,
            "Wrapped merged heading fits across the combined rows using its document font");
        Check(SpreadsheetSurface.DisplayText(wrappedHeading, 40, 20) == "XXXX",
            "Genuinely insufficient merged-cell space still uses XXXX");
        Check(SpreadsheetSurface.DisplayText(new("保存值", Unavailable: true), 500, 100) == "XXXX",
            "Merged space cannot turn an unavailable formula result into valid text");
        Check(SpreadsheetSurface.DisplayText(new("标题", FontSize: 44d / 3, FontName: "LazyCat-Missing-Font-20261025"), 200, 30) == "标题",
            "Missing document font falls back to an available system font");
        Check(SpreadsheetSurface.DisplayText(new("标题", FontName: "https://invalid.test/font.ttf"), 200, 30) == "标题",
            "A document font name cannot become an external font resource request");
        byte[] DrawMerged(string text)
        {
            var sheet = new SpreadsheetSheet("合并单元格") { ColumnWidths = [60, 60, 60], RowHeights = [20] };
            sheet.Cells[(0, 0)] = new(text, FontSize: 44d / 3); sheet.Merges.Add(new(0, 0, 0, 2));
            var surface = new SpreadsheetSurface(); surface.SetSheet(sheet); Layout(surface, 234, 48);
            using var image = new RenderTargetBitmap(new PixelSize(234, 48)); image.Render(surface);
            using var bytes = new MemoryStream(); image.Save(bytes);
            if (text != "XXXX") image.Save(Path.Combine(fixture, "merged-heading-preview.png"));
            return bytes.ToArray();
        }
        Check(!DrawMerged("合并单元格标题").SequenceEqual(DrawMerged("XXXX")),
            "Actual merged-cell rendering displays the fitting heading rather than the fallback marker");
        byte[] DrawFontEffects(SpreadsheetCell cell)
        {
            var sheet = new SpreadsheetSheet("字体效果") { ColumnWidths = [240], RowHeights = [36] };
            sheet.Cells[(0, 0)] = cell;
            var surface = new SpreadsheetSurface(); surface.SetSheet(sheet); Layout(surface, 294, 64);
            using var image = new RenderTargetBitmap(new PixelSize(294, 64)); image.Render(surface);
            using var output = new MemoryStream(); image.Save(output); surface.SetSheet(null); return output.ToArray();
        }
        var basicText = new SpreadsheetCell("FONT 123 中文", FontSize: 16);
        var basicPixels = DrawFontEffects(basicText);
        Check(!basicPixels.SequenceEqual(DrawFontEffects(basicText with { Italic = true })), "Italic uses a system font face or its supported simulation");
        Check(!basicPixels.SequenceEqual(DrawFontEffects(basicText with { Underline = "single" })), "Bottom-aligned underline is visible in actual rendered pixels");
        Check(!DrawFontEffects(basicText with { Underline = "single" }).SequenceEqual(DrawFontEffects(basicText with { Underline = "double" })), "Double underline has distinct visible strokes");
        Check(!basicPixels.SequenceEqual(DrawFontEffects(basicText with { Strike = true })), "Strikethrough is visible in actual rendered pixels");
        Check(basicPixels.SequenceEqual(DrawFontEffects(basicText with { FontName = "LazyCat-Missing-Font-20261026" })), "Missing font renders identically to the default font without installing or saving a substitute");
        var docx = Path.Combine(fixture, "中文文档.docx");
        var pptx = Path.Combine(fixture, "中文幻灯片.pptx");
        var xlsx = Path.Combine(fixture, "中文表格.xlsx");
        var csv = Path.Combine(fixture, "quoted.csv");
        void Package(string path, Dictionary<string, string> parts)
        {
            using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
            foreach (var (name, contents) in parts) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(contents); }
        }
        Package(docx, new()
        {
            ["[Content_Types].xml"] = """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>""",
            ["word/document.xml"] = """<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>LazyCat 中文文档第一页</w:t></w:r></w:p><w:p><w:r><w:br w:type="page"/></w:r></w:p><w:p><w:r><w:t>第二页独立内容</w:t></w:r></w:p><w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1440" w:bottom="1440" w:left="1440" w:right="1440"/></w:sectPr></w:body></w:document>"""
        });
        Package(pptx, new()
        {
            ["[Content_Types].xml"] = """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="xml" ContentType="application/xml"/><Override PartName="/ppt/presentation.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"/></Types>""",
            ["ppt/presentation.xml"] = """<p:presentation xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><p:sldIdLst><p:sldId id="256" r:id="rId1"/><p:sldId id="257" r:id="rId2"/></p:sldIdLst><p:sldSz cx="12192000" cy="6858000"/></p:presentation>""",
            ["ppt/_rels/presentation.xml.rels"] = """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Target="slides/slide1.xml" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide"/><Relationship Id="rId2" Target="slides/slide2.xml" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide"/></Relationships>""",
            ["ppt/slides/slide1.xml"] = Slide("中文幻灯片 第一页", "2255AA"),
            ["ppt/slides/slide2.xml"] = Slide("中文幻灯片 第二页", "AA5522")
        });
        static string Slide(string text, string background) => $$"""<p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><p:cSld><p:bg><p:bgPr><a:solidFill><a:srgbClr val="{{background}}"/></a:solidFill></p:bgPr></p:bg><p:spTree><p:sp><p:nvSpPr><p:cNvPr id="2" name="Title"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x="600000" y="600000"/><a:ext cx="10000000" cy="1600000"/></a:xfrm></p:spPr><p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr sz="3200"><a:solidFill><a:srgbClr val="FFFFFF"/></a:solidFill></a:rPr><a:t>{{text}}</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>""";
        Dictionary<string, string> Workbook(bool stale) => new()
        {
            ["xl/workbook.xml"] = $$"""<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="销售明细" sheetId="1" r:id="r1"/><sheet name="第二张" sheetId="2" r:id="r2"/></sheets><calcPr fullCalcOnLoad="{{(stale ? 1 : 0)}}"/></workbook>""",
            ["xl/_rels/workbook.xml.rels"] = """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="r1" Target="worksheets/sheet1.xml"/><Relationship Id="r2" Target="worksheets/sheet2.xml"/></Relationships>""",
            ["xl/styles.xml"] = """<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="1"><font><b/><sz val="12"/><color rgb="FF2255AA"/></font></fonts><fills count="1"><fill><patternFill patternType="solid"><fgColor rgb="FFFFEECC"/></patternFill></fill></fills><cellXfs count="2"><xf fontId="0" fillId="0" numFmtId="0"/><xf fontId="0" fillId="0" numFmtId="10"/></cellXfs></styleSheet>""",
            ["xl/worksheets/sheet1.xml"] = """<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><cols><col min="1" max="1" width="12"/><col min="2" max="3" width="18"/></cols><sheetData><row r="1" ht="28"><c r="A1" t="inlineStr"><is><t>商品名称</t></is></c><c r="B1" t="inlineStr"><is><t>很长的中文内容无法在窄列完整显示</t></is></c></row><row r="2"><c r="A2"><v>12</v></c><c r="B2"><f>A2*2</f><v>24</v></c><c r="C2"><f>A2*3</f></c></row><row r="3"><c r="A3" t="e"><v>#VALUE!</v></c><c r="B3" s="1"><v>0.125</v></c></row><row r="4"><c r="A4" t="inlineStr"><is><t>合并单元格内容</t></is></c></row></sheetData><mergeCells><mergeCell ref="A4:C4"/></mergeCells></worksheet>""",
            ["xl/worksheets/sheet2.xml"] = """<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>第二工作表</t></is></c></row></sheetData></worksheet>"""
        };
        Package(xlsx, Workbook(false));
        var mergeParts = Workbook(false);
        mergeParts["xl/styles.xml"] = mergeParts["xl/styles.xml"].Replace("<font>", "<font><name val=\"Calibri\"/>");
        mergeParts["xl/worksheets/sheet1.xml"] = """<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetFormatPr defaultRowHeight="15"/><cols><col min="1" max="3" width="8"/></cols><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>合并单元格标题</t></is></c></row></sheetData><mergeCells><mergeCell ref="A1:C1"/></mergeCells></worksheet>""";
        var mergedFile = Path.Combine(fixture, "merged-heading.xlsx"); Package(mergedFile, mergeParts);
        var mergedHash = SHA256.HashData(File.ReadAllBytes(mergedFile));
        var parsedMerge = SpreadsheetDocument.Read(mergedFile, default).Sheets[0];
        Check(parsedMerge.Cells[(0, 0)].FontName == "Calibri" && parsedMerge.RowHeights[0] == 20,
            "Merged worksheet preserves document font family and standard row height");
        Check(SpreadsheetSurface.DisplayText(parsedMerge.Cells[(0, 0)], parsedMerge.ColumnWidths.Sum(), parsedMerge.RowHeights[0]) == "合并单元格标题",
            "Parsed XLSX merged heading uses the full combined width and fits its original row height");
        Check(mergedHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(mergedFile))), "Merged-heading source remains byte-identical");
        var effectParts = Workbook(false);
        effectParts["xl/styles.xml"] = effectParts["xl/styles.xml"].Replace("<font>", "<font><name val=\"Calibri\"/><i/><u/><strike/>")
            .Replace("numFmtId=\"0\"/>", "numFmtId=\"0\"><alignment horizontal=\"center\" vertical=\"top\"/></xf>");
        var effectFile = Path.Combine(fixture, "font-effects.xlsx"); Package(effectFile, effectParts);
        var effectCell = SpreadsheetDocument.Read(effectFile, default).Sheets[0].Cells[(0, 0)];
        Check(effectCell.Italic && effectCell.Underline == "single" && effectCell.Strike && effectCell.FontName == "Calibri"
            && effectCell.Alignment == "center" && effectCell.VerticalAlignment == "top", "Basic font effects and alignment are read from saved styles");
        File.WriteAllText(csv, "名称,内容\r\n测试,\"逗号,换行\n内容\"\r\n", new System.Text.UTF8Encoding(true));
        var hashes = new[] { docx, pptx, xlsx, csv }.ToDictionary(p => p, p => SHA256.HashData(File.ReadAllBytes(p)));
        var book = SpreadsheetDocument.Read(xlsx, default); var sheet = book.Sheets[0];
        using (var input = File.OpenRead(xlsx))
        using (var output = new MemoryStream())
        {
            try { MiniSoftware.MiniPdf.ConvertToPdf(input, output); throw new Exception("Removed XLSX conversion was accepted"); }
            catch (NotSupportedException) { Check(output.Length == 0, "XLSX remains readable as a grid but cannot enter the removed PDF conversion path"); }
        }
        Check(book.Sheets.Count == 2 && sheet.Name == "销售明细", "Workbook preserves named sheets and order");
        Check(sheet.Cells[(1, 1)].Text == "24" && sheet.Cells[(1, 1)].Formula == "A2*2", "Formula uses saved result and keeps formula without calculating");
        Check(sheet.Cells[(1, 2)].Text == "XXXX" && sheet.Cells[(2, 0)].Text == "XXXX", "Missing formula result and Excel errors use XXXX");
        Check(sheet.Cells[(2, 1)].Text.Contains("12.50"), "Saved numeric format is displayed");
        Check(sheet.Cells[(0, 0)].Bold && sheet.Cells[(0, 0)].Background == "#FFEECC", "Cell font and fill survive read-only parsing");
        Check(sheet.Merges.Single() == new SpreadsheetMerge(3, 3, 0, 2), "Merged cell range survives parsing");
        Check(sheet.RowHeights[0] > 30 && sheet.ColumnWidths[0] < sheet.ColumnWidths[1], "Original row heights and column widths survive parsing");
        Check(SpreadsheetSurface.DisplayText(sheet.Cells[(0, 1)], 80, 26) == "XXXX", "Clipped cell content uses XXXX");
        Check(SpreadsheetSurface.DisplayText(sheet.Cells[(0, 1)], 800, 40) == sheet.Cells[(0, 1)].Text, "Widening a column restores full content");
        Check(SpreadsheetSurface.DisplayText(new("短内容"), 100, 8) == "XXXX", "Insufficient row height uses XXXX");
        Check(SpreadsheetSurface.DisplayText(sheet.Cells[(1, 1)], sheet.ColumnWidths[1], sheet.RowHeights[1]) == "24", "Normal saved numeric values fit default row height");
        var stale = Path.Combine(fixture, "stale.xlsx"); Package(stale, Workbook(true));
        Check(SpreadsheetDocument.Read(stale, default).Sheets[0].Cells[(1, 1)].Text == "XXXX", "Formula flagged for recalculation does not show stale result as current");
        var drawingParts = Workbook(false);
        drawingParts["xl/worksheets/sheet1.xml"] = """<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheetData/><drawing r:id="draw1"/></worksheet>""";
        drawingParts["xl/worksheets/_rels/sheet1.xml.rels"] = """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="draw1" Target="../drawings/drawing1.xml"/></Relationships>""";
        drawingParts["xl/drawings/drawing1.xml"] = """<xdr:wsDr xmlns:xdr="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing"><xdr:twoCellAnchor><xdr:from><xdr:col>1</xdr:col><xdr:row>2</xdr:row></xdr:from><xdr:to><xdr:col>4</xdr:col><xdr:row>8</xdr:row></xdr:to></xdr:twoCellAnchor></xdr:wsDr>""";
        var drawings = Path.Combine(fixture, "drawings.xlsx"); Package(drawings, drawingParts);
        var drawingSheet = SpreadsheetDocument.Read(drawings, default).Sheets[0];
        Check(drawingSheet.UnsupportedObjects.Single() == new SpreadsheetMerge(2, 8, 1, 4) && drawingSheet.RowHeights.Length == 9,
            "Unsupported spreadsheet drawings reserve their area for an explicit XXXX placeholder");
        var bigParts = Workbook(false);
        bigParts["xl/worksheets/sheet1.xml"] = """<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>起点</t></is></c></row><row r="50000"><c r="ZZ50000" t="inlineStr"><is><t>远端内容</t></is></c></row></sheetData></worksheet>""";
        var big = Path.Combine(fixture, "large-sparse.xlsx"); Package(big, bigParts);
        var bigSheet = SpreadsheetDocument.Read(big, default).Sheets[0];
        Check(bigSheet.Cells.Count == 2 && bigSheet.RowHeights.Length == 50000 && bigSheet.ColumnWidths.Length == 702,
            "Sparse worksheet keeps distant row and column addresses without creating empty cells");
        var csvBook = SpreadsheetDocument.Read(csv, default);
        Check(csvBook.Sheets[0].Cells[(1, 1)].Text == "逗号,换行\n内容", "CSV supports quoted separators and multiline Unicode content");
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            try { SpreadsheetDocument.Read(xlsx, canceled.Token); throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { Check(true, "Spreadsheet parsing accepts cancellation"); }
        }
        foreach (var path in new[] { docx, pptx })
        {
            var task = OfficeDocumentPages.OpenAsync(path, default); Pump(task, 60000);
            using var pages = task.Result;
            Check(pages.Sizes.Count == 2, "Document exposes actual pages: " + Path.GetExtension(path));
            using var first = pages.Render(0, new(800, 800), default);
            using var second = pages.Render(1, new(800, 800), default);
            first.Save(Path.Combine(fixture, Path.GetExtension(path)[1..] + "-preview.png"));
            Check(first.PixelSize.Width <= 800 && first.PixelSize.Height <= 800, "Page raster respects requested size");
            Check(path == docx ? pages.Sizes[0].Height > pages.Sizes[0].Width : pages.Sizes[0].Width > pages.Sizes[0].Height, "Document page orientation is preserved");
            using var a = new MemoryStream(); using var b = new MemoryStream(); first.Save(a); second.Save(b);
            Check(!a.ToArray().SequenceEqual(b.ToArray()), "Independent pages have distinct pixels");
            var readText = pages.ReadPageTextAsync(0, false, default);
            Pump(readText, 30000);
            var pageText = readText.Result;
            Check(pageText.Text.Contains(path == docx ? "中文文档" : "中文幻灯片") && pageText.BoxesFor(0, pageText.Text.Length).Any(),
                "Converted Office pages provide selectable Chinese text coordinates: " + Path.GetExtension(path));
        }
        var settings = Directory.CreateDirectory(Path.Combine(fixture, "settings")).FullName;
        var window = new MainWindow(new RecentFilesStore(Path.Combine(settings, "recent.json")), sortSettings: new SortSettingsStore(Path.Combine(settings, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(settings, "thumb.json")), themeSettings: new ThemeSettingsStore(Path.Combine(settings, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(settings, "play.json")), windowSettings: new WindowSettingsStore(Path.Combine(settings, "window.json")), locationProvider: () => [])
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Get(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        void CheckPageSelection(string expected)
        {
            var reader = window.FindControl<Grid>("ReaderArea")!;
            var target = Call("ReadingOperationTarget", (Point?)null);
            Call("ShowFileContextMenu", reader, target);
            var menu = reader.ContextMenu!;
            Check(!menu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "页面内查找")), "Office reader keeps its menu selection-only");
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "文字识别"))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            var textPages = (Dictionary<int, ResourceLease<PdfPageText>>)Get("pageTextPages")!;
            WaitUntil(() => textPages.ContainsKey(0), 15000);
            var layer = textPages[0].Value;
            var offset = layer.Text.IndexOf(expected, StringComparison.Ordinal);
            Check(offset >= 0 && layer.BoxAt(offset).Width > 0, "The Office reader activates the shared selectable text layer");
            Call("ClosePageTextSelection");
        }
        void SaveWindowPreview(string name)
        {
            var opacity = window.Opacity; window.Opacity = 1;
            try
            {
                using var image = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height));
                image.Render(window); image.Save(Path.Combine(fixture, name));
            }
            finally { window.Opacity = opacity; }
        }
        try
        {
            window.Show();
            Pump((Task)Call("OpenFilePath", xlsx)!, 60000); Layout(window, 1100, 800);
            var view = window.FindControl<SpreadsheetViewer>("SpreadsheetView")!;
            view.SetTextSelection(true, new Point(62, 32));
            var selectedDetails = view.Children.OfType<TextBox>().Single();
            WaitUntil(() => selectedDetails.SelectedText == "商品名称");
            Check(view.TextSelectionActive && selectedDetails.IsReadOnly, "XLSX selection opens the addressed cell text in the read-only detail field");
            view.SetTextSelection(false, null);
            var footer = window.FindControl<Border>("ReadingFooter")!;
            var pageNavigation = window.FindControl<StackPanel>("PageNavigationControls")!;
            var zoomInput = window.FindControl<TextBox>("ZoomPercentInput")!;
            Check(view.IsVisible && footer.IsVisible && !pageNavigation.IsVisible, "Workbook reuses the reader footer while hiding document page controls");
            Check(!view.GetLogicalDescendants().OfType<Slider>().Any() && !view.GetLogicalDescendants().OfType<ComboBox>().Any(), "Spreadsheet body has neither a zoom slider nor a Sheet dropdown");
            Check(((FileEntry)Call("CurrentOperationTarget")!).Location.Matches(ContentLocation.Local(xlsx)), "Workbook context operations target the original file");
            Check(!window.FindControl<MenuItem>("SortMenu")!.IsEnabled, "Directory sorting cannot reorder worksheet cells");
            var sheetButtons = view.SheetTabs.GetLogicalDescendants().OfType<ToggleButton>().ToArray();
            Check(sheetButtons.Length == 2 && sheetButtons[0].IsChecked == true, "Bottom sheet strip exposes named tabs with the first selected");
            sheetButtons[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(sheetButtons[1].IsChecked == true && sheetButtons[0].IsChecked == false, "Clicking a bottom tab switches the selected worksheet");
            sheetButtons[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Layout(window, 1100, 800);
            var tabPosition = sheetButtons[0].TranslatePoint(default, window)!.Value;
            var zoomPosition = zoomInput.TranslatePoint(default, window)!.Value;
            Check(tabPosition.X < zoomPosition.X && Math.Abs(tabPosition.Y - zoomPosition.Y) < 2 && footer.Bounds.Height <= 30,
                "Sheet tabs sit at bottom left and the shared zoom control at bottom right on the normal page-footer height");
            Check(zoomInput.IsEnabled && zoomInput.Text == "100%", "Spreadsheet footer starts with an enabled shared percentage input");
            zoomInput.Text = 118.44.ToString(System.Globalization.CultureInfo.CurrentCulture) + "%";
            zoomInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Check(Math.Abs(view.ZoomFactor - 1.1844) < .0001, "Shared percentage input accepts a precise spreadsheet zoom");
            Call("ZoomPresetsClick", null, new Avalonia.Interactivity.RoutedEventArgs());
            var zoomMenu = window.FindControl<Button>("ZoomPresetButton")!.ContextMenu!;
            var zoomItems = zoomMenu.Items.OfType<MenuItem>().ToArray();
            Check(zoomItems[0].Header as string == zoomInput.Text && zoomItems.All(item => item.ToggleType == MenuItemToggleType.None)
                && zoomItems.Skip(1).Select(item => item.Header?.ToString()).SequenceEqual(new[] { "50%", "100%", "200%", "400%", "800%", "1600%" }),
                "Spreadsheet dropdown shows the current percentage and shared presets as plain menu items");
            zoomItems.Single(item => item.Header?.ToString() == "800%").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); zoomMenu.Close();
            Check(view.ZoomFactor == 8 && zoomInput.Text == "800%", "Bottom zoom menu supports 800 percent rather than the old slider limit");
            Call("SetCustomZoom", 100d); Layout(window, 1100, 800);
            void Drag(Point point, Vector delta)
            {
                var surface = view.Surface;
                var pointer = new Avalonia.Input.Pointer(71, PointerType.Mouse, true);
                var origin = surface.TranslatePoint(point, window)!.Value;
                surface.RaiseEvent(new PointerPressedEventArgs(surface, pointer, window, origin, 0,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
                surface.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, surface, pointer, window, origin + delta, 1,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
                surface.RaiseEvent(new PointerReleasedEventArgs(surface, pointer, window, origin + delta, 2,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            }
            var oldWidth = view.Surface.Width;
            Drag(new Point(54 + 12 * 7 + 5, 12), new Vector(80, 0));
            Check(Math.Abs(view.Surface.Width - oldWidth - 80) < 1, "Dragging column header resizes display width without image navigation");
            var oldHeight = view.Surface.Height;
            Drag(new Point(10, 28 + 28 * 4d / 3), new Vector(0, 24));
            Check(Math.Abs(view.Surface.Height - oldHeight - 24) < 1, "Dragging row header resizes display height");
            var rightPointer = new Avalonia.Input.Pointer(72, PointerType.Mouse, true);
            var rightPoint = view.Surface.TranslatePoint(new Point(100, 80), window)!.Value;
            view.Surface.RaiseEvent(new PointerReleasedEventArgs(view.Surface, rightPointer, window, rightPoint, 0,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.RightButtonReleased), KeyModifiers.None, MouseButton.Right));
            var menu = (ContextMenu)Get("activeContextMenu")!;
            Check(menu.Items.OfType<MenuItem>().Count(item => item.Header?.ToString() == "使用默认应用打开") == 1,
                "Spreadsheet right-click reuses exactly one existing default-app menu entry");
            menu.Close();
            view.Surface.SetZoom(1.5); Check(view.Surface.Zoom == 1.5, "Sheet view supports independent zoom");
            view.Surface.SetZoom(1);
            Layout(window, 1100, 800);
            SaveWindowPreview("spreadsheet-preview.png");
            Pump((Task)Call("OpenFilePath", pptx)!, 60000);
            WaitUntil(() => Get("displayedPageNumbers") is not null && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible, 30000);
            var session = (ReadingSession)Get("reading")!;
            Check(!view.IsVisible && session.Pages.Count == 2 && session.SpreadStart == session.SpreadEnd, "Presentation uses existing reader with independent slides");
            Layout(window, 1100, 800);
            Check(pageNavigation.IsVisible && !window.FindControl<ContentControl>("SpreadsheetTabsHost")!.IsVisible
                && footer.Bounds.Height <= 30, "Returning to document reading restores compact page controls inside the status bar");
            Check(((FileEntry)Call("CurrentOperationTarget")!).Location.Matches(ContentLocation.Local(pptx)), "Slide context operations keep original document identity");
            CheckPageSelection("中文幻灯片");
            Call("NextClick", null, new Avalonia.Interactivity.RoutedEventArgs());
            WaitUntil(() => Get("displayedPageNumbers") is ValueTuple<int, int, int, int> shown && shown.Item1 == 1, 30000);
            Check(session.Current!.Location.DocumentPageIndex == 1, "Existing page navigation reaches the second document page");
            Call("ShowFolderView");
            Check(!view.IsVisible && Get("officePages") is null && session.MixedPages, "Returning to preview releases document state and restores image layout");
            Check(window.FindControl<MenuItem>("SortMenu")!.IsEnabled, "Returning to preview restores directory sorting");
            Pump((Task)Call("OpenFilePath", docx)!, 60000);
            WaitUntil(() => Get("displayedPageNumbers") is not null && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible, 30000);
            Check(session.Pages.Count == 2 && session.Current!.Location.DocumentPageIndex == 0, "Word integrates into the existing paged reader");
            CheckPageSelection("中文文档");
            var movedSource = Path.Combine(fixture, "move-test.docx"); var movedTarget = Path.Combine(fixture, "moved.docx");
            File.Copy(docx, movedSource, true);
            Pump((Task)Call("OpenFilePath", movedSource)!, 60000);
            WaitUntil(() => Get("displayedPageNumbers") is not null && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible, 30000);
            var state = Call("CaptureNavigationState")!;
            File.Move(movedSource, movedTarget, true);
            Pump((Task)Call("RefreshAfterFileChangesAsync", new FileChange[] { new(movedSource, movedTarget, false) }, state, 0)!, 60000);
            WaitUntil(() => Get("displayedPageNumbers") is not null && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible, 30000);
            Check(((FileEntry)Call("CurrentOperationTarget")!).Location.FilePath == movedTarget && session.Pages.Count == 2,
                "Moving an open document restores its pages and updates the original operation path");
            Pump((Task)Call("OpenFilePath", big)!, 60000); Layout(window, 1100, 800);
            var sheetScroll = view.GetVisualDescendants().OfType<ScrollViewer>().Single(v => ReferenceEquals(v.Content, view.Surface));
            sheetScroll.Offset = new Vector(1000000, 10000000); Layout(window, 1100, 800);
            Check(sheetScroll.Offset.X > 0 && sheetScroll.Offset.Y > 0 && view.Surface.GetVisualDescendants().Count() == 0,
                "Large sheet scrolls horizontally and vertically without creating per-cell controls");
            var clicked = 0; view.Surface.CellSelected += (_, _, _) => clicked++;
            void Gesture(Vector delta)
            {
                var surface = view.Surface; var pointer = new Avalonia.Input.Pointer(83, PointerType.Mouse, true);
                var rootPoint = surface.TranslatePoint(new Point(sheetScroll.Offset.X + 150, sheetScroll.Offset.Y + 100), window)!.Value;
                surface.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, surface, pointer, window, rootPoint, 0,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None));
                Check(surface.Cursor is not null, "Overflowing sheet shows an open-hand cursor over its cells");
                surface.RaiseEvent(new PointerPressedEventArgs(surface, pointer, window, rootPoint, 1,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
                surface.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, surface, pointer, window, rootPoint + delta, 2,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
                surface.RaiseEvent(new PointerReleasedEventArgs(surface, pointer, window, rootPoint + delta, 3,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            }
            var panBefore = sheetScroll.Offset;
            Gesture(new Vector(80, 60)); Layout(window, 1100, 800);
            Check(sheetScroll.Offset.X < panBefore.X && sheetScroll.Offset.Y < panBefore.Y && clicked == 0,
                "Dragging pans both sheet axes without selecting a cell or turning a page");
            Gesture(default); Check(clicked == 1, "A click without dragging still selects the spreadsheet cell");
            Call("ShowFolderView");
            var pending = (Task)Call("OpenOffice", ContentLocation.Local(docx))!;
            Call("ShowFolderView"); Pump(pending, 60000);
            Check(!view.IsVisible && Get("officePages") is null && window.FindControl<FileGrid>("FileList")!.IsVisible,
                "Cancelled document opening cannot replace a newer preview view");
            var monthParts = Workbook(false);
            monthParts["xl/workbook.xml"] = "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>"
                + string.Concat(Enumerable.Range(1, 48).Select(index => $"<sheet name=\"{index}月\" sheetId=\"{index}\" r:id=\"r{index}\"/>")) + "</sheets></workbook>";
            monthParts["xl/_rels/workbook.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
                + string.Concat(Enumerable.Range(1, 48).Select(index => $"<Relationship Id=\"r{index}\" Target=\"worksheets/sheet{index}.xml\"/>")) + "</Relationships>";
            for (var index = 2; index <= 48; index++) monthParts[$"xl/worksheets/sheet{index}.xml"] = monthParts["xl/worksheets/sheet1.xml"];
            var monthsPath = Path.Combine(fixture, "monthly-tabs.xlsx"); Package(monthsPath, monthParts);
            Pump((Task)Call("OpenFilePath", monthsPath)!, 60000); Layout(window, 1100, 800);
            view.SelectSheet(47); Layout(window, 1100, 800);
            var monthTabs = view.SheetTabs.GetLogicalDescendants().OfType<ToggleButton>().ToArray();
            var lastTab = monthTabs[^1]; var lastPosition = lastTab.TranslatePoint(default, view.SheetTabs)!.Value;
            Console.WriteLine($"SHEET tabs={monthTabs.Length} selected={lastTab.IsChecked} offset={view.SheetTabs.Offset} extent={view.SheetTabs.Extent} viewport={view.SheetTabs.Viewport} last={lastPosition} bounds={lastTab.Bounds}");
            Check(monthTabs.Length == 48 && lastTab.IsChecked == true && view.SheetTabs.Offset.X > 0
                && lastPosition.X >= -1 && lastPosition.X + lastTab.Bounds.Width <= view.SheetTabs.Viewport.Width + 1,
                "Many month tabs scroll horizontally to reveal the selected Sheet");
            var stripOrigin = view.SheetTabs.TranslatePoint(default, window)!.Value;
            var inputOrigin = zoomInput.TranslatePoint(default, window)!.Value;
            Check(stripOrigin.X + view.SheetTabs.Bounds.Width <= inputOrigin.X && view.SheetTabs.Bounds.Height <= 26,
                "Overflowing Sheet tabs do not cover the right-hand zoom control or increase footer height");
            SaveWindowPreview("monthly-bottom-bar-preview.png");
            var broken = Path.Combine(fixture, "broken.docx"); File.WriteAllText(broken, "broken");
            Pump((Task)Call("OpenFilePath", broken)!, 60000);
            WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is Bitmap page && FilePlaceholderPages.IsPlaceholder(page));
            Call("ShowFileContextMenu", window.FindControl<Grid>("ReaderArea"), Call("CurrentOperationTarget"));
            var fallbackMenu = (ContextMenu)Get("activeContextMenu")!;
            Check(fallbackMenu.Items.OfType<MenuItem>().Any(item => item.Header as string == "使用默认应用打开" && item.IsEnabled),
                "The Office fallback page offers the default-app command for the original document");
            fallbackMenu.Close();
        }
        finally { window.Close(); }
        foreach (var (path, hash) in hashes) Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "Source is byte-identical after reading: " + Path.GetExtension(path));
        Console.WriteLine("Office checks complete.");
    }
}
