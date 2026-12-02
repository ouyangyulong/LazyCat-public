using System.Collections;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LazyCat.Controls;
using LazyCat.Services;
using MiniSoftware;

internal static partial class Program
{
    private static void CheckOfficeTypography(string fixture)
    {
        const string w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        const string p = "http://schemas.openxmlformats.org/presentationml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var theme = $"<a:theme xmlns:a='{a}'><a:themeElements><a:clrScheme name='Sample'><a:dk1><a:srgbClr val='000000'/></a:dk1><a:lt1><a:srgbClr val='FFFFFF'/></a:lt1><a:accent1><a:srgbClr val='2255AA'/></a:accent1></a:clrScheme><a:fontScheme name='Sample'><a:majorFont><a:latin typeface='Courier New'/><a:ea typeface=''/><a:cs typeface=''/><a:font script='Hans' typeface='冬青黑体简体中文'/></a:majorFont><a:minorFont><a:latin typeface='Arial'/><a:ea typeface=''/><a:cs typeface=''/><a:font script='Hans' typeface='冬青黑体简体中文'/></a:minorFont></a:fontScheme></a:themeElements></a:theme>";
        var contentTypes = "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='xml' ContentType='application/xml'/></Types>";
        var docx = Path.Combine(fixture, "office-font-styles.docx");
        var pptx = Path.Combine(fixture, "office-theme-styles.pptx");
        var xlsx = Path.Combine(fixture, "office-rich-styles.xlsx");
        ResourcePackage(docx, new()
        {
            ["[Content_Types].xml"] = contentTypes,
            ["word/theme/theme1.xml"] = theme,
            ["word/styles.xml"] = $"<w:styles xmlns:w='{w}'><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii='Arial'/><w:sz w:val='28'/></w:rPr></w:rPrDefault></w:docDefaults><w:style w:type='character' w:styleId='Accent'><w:rPr><w:rFonts w:ascii='Courier New'/><w:color w:val='AA2222'/></w:rPr></w:style><w:style w:type='paragraph' w:styleId='ToggleBase'><w:rPr><w:b/><w:i/><w:u w:val='single'/><w:strike/></w:rPr></w:style><w:style w:type='paragraph' w:styleId='ToggleDerived'><w:basedOn w:val='ToggleBase'/><w:rPr><w:b/><w:i/><w:strike/></w:rPr></w:style></w:styles>",
            ["word/document.xml"] = $"<w:document xmlns:w='{w}'><w:body><w:p><w:r><w:rPr><w:rFonts w:ascii='Arial'/><w:sz w:val='36'/></w:rPr><w:t>Arial original face 18 pt</w:t></w:r></w:p><w:p><w:r><w:rPr><w:rStyle w:val='Accent'/><w:sz w:val='40'/><w:b/><w:i/><w:u w:val='single'/><w:strike/><w:color w:val='FF0000' w:themeColor='accent1'/></w:rPr><w:t>Inherited Courier bold italic underline strike</w:t></w:r></w:p><w:p><w:r><w:rPr><w:rFonts w:asciiTheme='majorHAnsi'/><w:sz w:val='32'/></w:rPr><w:t>Major theme font Courier New</w:t></w:r></w:p><w:p><w:r><w:rPr><w:rFonts w:ascii='Arial' w:eastAsia='冬青黑体简体中文'/><w:sz w:val='32'/><w:b/></w:rPr><w:t>中文字体与 English 混排示例6月</w:t></w:r></w:p><w:p><w:pPr><w:pStyle w:val='ToggleBase'/></w:pPr><w:r><w:t>Inherited text effects</w:t></w:r><w:r><w:rPr><w:b w:val='0'/><w:i w:val='0'/><w:u w:val='none'/><w:strike w:val='0'/></w:rPr><w:t> Explicit plain text</w:t></w:r></w:p><w:p><w:pPr><w:pStyle w:val='ToggleDerived'/></w:pPr><w:r><w:t>Style toggles return to regular</w:t></w:r></w:p></w:body></w:document>"
        });
        ResourcePackage(pptx, new()
        {
            ["[Content_Types].xml"] = contentTypes,
            ["ppt/presentation.xml"] = $"<p:presentation xmlns:p='{p}' xmlns:r='{r}'><p:sldIdLst><p:sldId id='256' r:id='s1'/></p:sldIdLst><p:sldSz cx='9144000' cy='6858000'/></p:presentation>",
            ["ppt/_rels/presentation.xml.rels"] = $"<Relationships xmlns='{rel}'><Relationship Id='s1' Target='slides/slide1.xml' Type='{r}/slide'/></Relationships>",
            ["ppt/theme/theme1.xml"] = theme.Replace("Courier New", "Arial"), // master theme must win over this global theme.
            ["ppt/slides/_rels/slide1.xml.rels"] = $"<Relationships xmlns='{rel}'><Relationship Id='layout' Target='../slideLayouts/slideLayout1.xml' Type='{r}/slideLayout'/></Relationships>",
            ["ppt/slideLayouts/slideLayout1.xml"] = $"<p:sldLayout xmlns:p='{p}' xmlns:a='{a}'><p:cSld><p:spTree><p:sp><p:nvSpPr><p:cNvPr id='2' name='Body'/><p:cNvSpPr/><p:nvPr><p:ph type='body'/></p:nvPr></p:nvSpPr><p:txBody><a:bodyPr/><a:lstStyle><a:lvl1pPr><a:defRPr i='1'/></a:lvl1pPr></a:lstStyle></p:txBody></p:sp></p:spTree></p:cSld></p:sldLayout>",
            ["ppt/slideLayouts/_rels/slideLayout1.xml.rels"] = $"<Relationships xmlns='{rel}'><Relationship Id='master' Target='../slideMasters/slideMaster1.xml' Type='{r}/slideMaster'/></Relationships>",
            ["ppt/slideMasters/slideMaster1.xml"] = $"<p:sldMaster xmlns:p='{p}' xmlns:a='{a}'><p:cSld><p:spTree/></p:cSld><p:txStyles><p:bodyStyle><a:lvl1pPr><a:defRPr sz='2800' b='1'><a:solidFill><a:schemeClr val='accent1'/></a:solidFill><a:latin typeface='+mj-lt'/><a:ea typeface='+mj-ea'/></a:defRPr></a:lvl1pPr></p:bodyStyle></p:txStyles></p:sldMaster>",
            ["ppt/slideMasters/_rels/slideMaster1.xml.rels"] = $"<Relationships xmlns='{rel}'><Relationship Id='theme' Target='../theme/master.xml' Type='{r}/theme'/></Relationships>",
            ["ppt/theme/master.xml"] = theme,
            ["ppt/slides/slide1.xml"] = $"<p:sld xmlns:p='{p}' xmlns:a='{a}'><p:cSld><p:spTree><p:sp><p:nvSpPr><p:cNvPr id='2' name='Body'/><p:cNvSpPr/><p:nvPr><p:ph type='body'/></p:nvPr></p:nvSpPr><p:spPr><a:xfrm><a:off x='500000' y='500000'/><a:ext cx='8000000' cy='5000000'/></a:xfrm></p:spPr><p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:pPr><a:defRPr u='sng'/></a:pPr><a:r><a:rPr strike='sngStrike'/><a:t>Master theme font and inherited effects</a:t></a:r></a:p><a:p><a:r><a:rPr b='0' i='0' sz='2400'/><a:t>Regular override</a:t></a:r><a:r><a:rPr baseline='30000' sz='1800'/><a:t>superscript</a:t></a:r></a:p><a:p><a:r><a:rPr lang='zh-CN'/><a:t>中文主题字体</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>"
        });
        ResourcePackage(xlsx, new()
        {
            ["[Content_Types].xml"] = contentTypes,
            ["xl/workbook.xml"] = $"<workbook xmlns='{x}' xmlns:r='{r}'><sheets><sheet name='Original fonts' sheetId='1' r:id='s1'/></sheets></workbook>",
            ["xl/_rels/workbook.xml.rels"] = $"<Relationships xmlns='{rel}'><Relationship Id='s1' Target='worksheets/sheet1.xml' Type='{r}/worksheet'/><Relationship Id='theme' Target='theme/custom.xml' Type='{r}/theme'/></Relationships>",
            ["xl/theme/custom.xml"] = theme,
            ["xl/styles.xml"] = $"<styleSheet xmlns='{x}'><fonts count='2'><font><name val='Arial'/><sz val='16'/><scheme val='minor'/><color theme='4'/></font><font><name val='Courier New'/><sz val='18'/><b/><i/><u/><strike/><color indexed='2'/></font></fonts><fills count='1'><fill><patternFill patternType='solid'><fgColor theme='4' tint='0.5'/></patternFill></fill></fills><cellStyleXfs count='1'><xf fontId='1'/></cellStyleXfs><cellXfs count='3'><xf fontId='0' fillId='0'/><xf fontId='1'/><xf xfId='0' fontId='0' applyFont='0'/></cellXfs></styleSheet>",
            ["xl/sharedStrings.xml"] = $"<sst xmlns='{x}'><si><r><rPr><rFont val='Arial'/><sz val='16'/><b val='0'/></rPr><t>Regular </t></r><r><rPr><rFont val='Courier New'/><sz val='24'/><b/><i/><u val='double'/><strike/><color theme='4'/></rPr><t>Mixed effects</t></r><rPh sb='0' eb='1'><t>phonetic annotation</t></rPh></si></sst>",
            ["xl/worksheets/sheet1.xml"] = $"<worksheet xmlns='{x}'><cols><col min='1' max='1' width='65'/></cols><sheetData><row r='1' ht='50' customHeight='1'><c r='A1' t='inlineStr' s='0'><is><t>Theme color and installed Arial</t></is></c></row><row r='2' ht='50' customHeight='1'><c r='A2' t='s' s='1'><v>0</v></c></row><row r='3' ht='50' customHeight='1'><c r='A3' t='inlineStr' s='0'><is><t>中文主题字体</t></is></c></row><row r='4' ht='50' customHeight='1'><c r='A4' t='inlineStr' s='2'><is><t>Inherited cell font</t></is></c></row></sheetData></worksheet>"
        });
        var hashes = new[] { docx, pptx, xlsx }.ToDictionary(path => path, path => SHA256.HashData(File.ReadAllBytes(path)));
        object? Get(object obj, string name) => obj.GetType().GetProperty(name)!.GetValue(obj);
        bool IsBlue(object color) => Math.Abs((float)Get(color, "R")! - 34f / 255) < .001 && Math.Abs((float)Get(color, "G")! - 85f / 255) < .001 && Math.Abs((float)Get(color, "B")! - 170f / 255) < .001;
        IEnumerable<object> Items(object obj, string name) => ((IEnumerable)Get(obj, name)!).Cast<object>();
        object Parse(string type, string file)
        {
            using var input = File.OpenRead(file);
            return typeof(MiniPdf).Assembly.GetType("MiniSoftware." + type)!.GetMethod("Read", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(null, [input])!;
        }
        var renderer = typeof(MiniPdf).Assembly;
        var writer = renderer.GetType("MiniSoftware.PdfWriter")!;
        var tables = renderer.GetType("MiniSoftware.SystemFontNameTables")!;
        foreach (var family in new[] { "Arial", "Courier New" })
        {
            var path = (string?)writer.GetMethod("FindExactFontByPreferredName", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [family]);
            if (path == null) continue;
            var offset = (long)writer.GetMethod("PreferredFaceOffset", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [path, family])!;
            var faces = (IReadOnlyList<(long Offset, byte[] Names)>)tables.GetMethod("ReadFaces")!.Invoke(null, [path])!;
            Check((bool)tables.GetMethod("IsRegular")!.Invoke(null, [faces.Single(face => face.Offset == offset).Names])!, family + " family selects its regular face rather than an arbitrary bold face");
        }
        var word = Parse("DocxReader", docx);
        var wordRuns = Items(word, "Elements").Where(element => element.GetType().GetProperty("Runs") != null).SelectMany(element => Items(element, "Runs")).ToArray();
        var accent = wordRuns.Single(run => (string)Get(run, "Text")! == "Inherited Courier bold italic underline strike");
        Check((string?)Get(accent, "FontName") == "Courier New" && (float)Get(accent, "FontSize")! == 20 && (bool)Get(accent, "Bold")! && (bool)Get(accent, "Italic")! && (bool)Get(accent, "Underline")! && (bool)Get(accent, "Strike")!,
            "DOCX character-style font survives inline size/effect overrides");
        Check(IsBlue(Get(accent, "Color")!), "DOCX theme color wins over a stale explicit saved color");
        Check((string?)Get(wordRuns.Single(run => ((string)Get(run, "Text")!).StartsWith("Major theme")), "FontName") == "Courier New", "DOCX major theme reference resolves independently of body defaults");
        var inherited = wordRuns.Single(run => (string)Get(run, "Text")! == "Inherited text effects");
        var plain = wordRuns.Single(run => (string)Get(run, "Text")! == " Explicit plain text");
        var toggled = wordRuns.Single(run => (string)Get(run, "Text")! == "Style toggles return to regular");
        Check((bool)Get(inherited, "Bold")! && (bool)Get(inherited, "Italic")! && (bool)Get(inherited, "Underline")! && (bool)Get(inherited, "Strike")!, "DOCX paragraph text effects are inherited by runs");
        Check(!(bool)Get(plain, "Bold")! && !(bool)Get(plain, "Italic")! && !(bool)Get(plain, "Underline")! && !(bool)Get(plain, "Strike")!, "DOCX explicit direct formatting turns inherited effects off");
        Check(!(bool)Get(toggled, "Bold")! && !(bool)Get(toggled, "Italic")! && !(bool)Get(toggled, "Strike")! && (bool)Get(toggled, "Underline")!, "DOCX style toggle semantics are distinct from direct formatting");
        var slides = Items(Parse("PptxReader", pptx), "Slides").ToArray();
        var slideRuns = Items(slides[0], "Elements").Where(element => element.GetType().GetProperty("Paragraphs") != null).SelectMany(element => Items(element, "Paragraphs")).SelectMany(paragraph => Items(paragraph, "Runs")).ToArray();
        var heading = slideRuns.First();
        Check((string?)Get(heading, "FontName") == "Courier New" && (float)Get(heading, "FontSize")! == 28, "PPTX uses its master theme font and inherited font size");
        Check((bool)Get(heading, "Bold")! && (bool)Get(heading, "Italic")! && (bool)Get(heading, "Underline")! && (bool)Get(heading, "Strike")!, "PPTX combines master, layout, paragraph and inline text effects");
        Check(IsBlue(Get(heading, "Color")!), "PPTX theme text color survives a partial local style");
        Check(!(bool)Get(slideRuns[1], "Bold")! && !(bool)Get(slideRuns[1], "Italic")! && (float)Get(slideRuns[2], "Baseline")! > 0, "PPTX explicit regular style and superscript baseline are retained");
        Check((string?)Get(slideRuns.Last(), "FontName") == "冬青黑体简体中文", "PPTX East Asian theme font resolves from supplemental script metadata");
        var sheet = SpreadsheetDocument.Read(xlsx, default).Sheets[0];
        var first = sheet.Cells[(0, 0)]; var rich = sheet.Cells[(1, 0)];
        Check(first.FontName == "Arial" && first.Foreground == "#2255AA" && first.Background != null && first.Background != first.Foreground, "XLSX theme font, theme text color and tinted fill are interpreted");
        Check(rich.Foreground == "#FF0000" && rich.Text == "Regular Mixed effects" && rich.Runs?.Count == 2 && rich.Runs[0].Bold == false && rich.Runs[1].FontSize == 32 && rich.Runs[1].Underline == "double" && rich.Runs[1].Strike == true,
            "XLSX preserves mixed run fonts, sizes, explicit regular style and effects without phonetic annotation duplication");
        Check(sheet.Cells[(2, 0)].FontName == "冬青黑体简体中文" && sheet.Cells[(3, 0)].FontName == "Courier New", "XLSX honors East Asian theme fonts and applyFont base-style inheritance");
        if (OperatingSystem.IsMacOS()) Check(InstalledFontNames.ResolveFamily("冬青黑体简体中文").Name != FontFamily.Default.Name,
            "Chinese font aliases resolve to an installed family without installation");
        byte[] DrawSheet(SpreadsheetCell? replacement, string name)
        {
            var old = sheet.Cells[(1, 0)]; if (replacement != null) sheet.Cells[(1, 0)] = replacement;
            var surface = new SpreadsheetSurface(); surface.SetSheet(sheet);
            var window = new Window { Width = 760, Height = 330, Content = surface, ShowInTaskbar = false, Opacity = 0 };
            try
            {
                window.Show(); Layout(window, 760, 330); Pump(Task.Delay(20));
                using var picture = new RenderTargetBitmap(new PixelSize(760, 330)); picture.Render(surface);
                picture.Save(Path.Combine(fixture, name)); using var stream = new MemoryStream(); picture.Save(stream); return stream.ToArray();
            }
            finally { window.Close(); sheet.Cells[(1, 0)] = old; }
        }
        Check(!DrawSheet(null, "xlsx-original-fonts.png").SequenceEqual(DrawSheet(rich with { Runs = null }, "xlsx-flat-comparison.png")), "XLSX mixed styles reach the actual rendered pixels");
        foreach (var file in new[] { docx, pptx })
        {
            using var pdf = new MemoryStream(); using (var input = File.OpenRead(file)) MiniPdf.ConvertToPdf(input, pdf);
            var bytes = Encoding.Latin1.GetString(pdf.ToArray());
            Check(bytes.Contains("/FontFile2") && bytes.Contains("Courier"), Path.GetExtension(file) + " reading pages embed the requested installed Latin font");
            if (file == docx)
            {
                const string invisibleThinSpace = @"(?m)^3 Tr\n<2009> Tj\n/F\d+ [\d.]+ Tf\n[02] Tr\n";
                Check(Regex.Matches(bytes, invisibleThinSpace).Count >= 2 && bytes.Contains("8201 [250]"),
                    "DOCX thin spaces advance by a quarter em without painting, then restore visible text");
            }
            var open = OfficeDocumentPages.OpenAsync(file, default); Pump(open, 30000);
            try
            {
                var render = open.Result.RenderAsync(0, new(1000, 1000), default); Pump(render, 30000);
                using var bitmap = render.Result; bitmap.Save(Path.Combine(fixture, Path.GetExtension(file)[1..] + "-original-fonts.png"));
                Check(bitmap.PixelSize.Width > 0 && bitmap.PixelSize.Height > 0, Path.GetExtension(file) + " styled content renders through the real reading worker");
            }
            finally { Pump(open.Result.DisposeAsync().AsTask(), 10000); }
        }
        Check(hashes.All(pair => pair.Value.SequenceEqual(SHA256.HashData(File.ReadAllBytes(pair.Key)))), "Office typography reading leaves all source bytes unchanged");
    }
}
