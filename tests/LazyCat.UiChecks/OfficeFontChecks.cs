using System.Reflection;
using System.Security.Cryptography;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckOfficeFontLoading(string fixture)
    {
        var renderer = typeof(MiniSoftware.MiniPdf).Assembly;
        var tables = renderer.GetType("MiniSoftware.SystemFontNameTables")!;
        var writer = renderer.GetType("MiniSoftware.PdfWriter")!;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var readNames = writer.GetMethod("ReadFontNames", flags)!;
        var parseCmap = writer.GetMethod("ParseCmapTable", flags)!;
        var extract = writer.GetMethod("ExtractTtfFromTtc", flags)!;
        var select = writer.GetMethod("PreferredFaceOffset", flags)!;
        var fontPath = OperatingSystem.IsMacOS() ? "/System/Library/Fonts/AppleSDGothicNeo.ttc"
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts", "msyh.ttc");
        var fontPaths = OperatingSystem.IsWindows()
            ? new[] { "msyh.ttc", "msyhbd.ttc", "msyhl.ttc", "cambria.ttc", "simsun.ttc" }
                .Select(name => Path.Combine(Path.GetDirectoryName(fontPath)!, name))
            : new[] { fontPath }.AsEnumerable();
        foreach (var installedFont in fontPaths.Where(File.Exists))
        {
            fontPath = installedFont;
            var hash = SHA256.HashData(File.ReadAllBytes(fontPath));
            var faces = (IReadOnlyList<(long Offset, byte[] Names)>)tables.GetMethod("ReadFaces")!.Invoke(null, [fontPath])!;
            Check(faces.Count > 1 && faces.Select(face => face.Offset).Distinct().Count() == faces.Count,
                "TTC metadata preserves separate physical faces for weight and fallback selection");
            Check(faces.Sum(face => (long)face.Names.Length) < new FileInfo(fontPath).Length / 2,
                "TTC discovery reads name metadata without retaining all font programs");
            var raw = File.ReadAllBytes(fontPath);
            foreach (var face in faces)
            {
                var names = ((string Family, string Full))readNames.Invoke(null, [face.Names, 0])!;
                Check((long)select.Invoke(null, [fontPath, names.Full])! == face.Offset,
                    "A requested TTC full name resolves to its actual face: " + names.Full);
                var find = writer.GetMethod("FindExactFontByPreferredName", flags)!;
                var resolved = (string?)find.Invoke(null, [names.Full]);
                Check(resolved is not null && string.Equals(resolved, fontPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal),
                    "System font discovery preserves the physical family/style file: " + names.Full);
                var view = (byte[])tables.GetMethod("ReadCmap")!.Invoke(null, [fontPath, face.Offset])!;
                var full = (byte[])extract.Invoke(null, [raw, checked((int)face.Offset)])!;
                var expected = (Dictionary<int, ushort>)parseCmap.Invoke(null, [full])!;
                var actual = (Dictionary<int, ushort>)parseCmap.Invoke(null, [view])!;
                Check(actual.Count > 0 && actual.Count == expected.Count && actual.All(pair => expected.GetValueOrDefault(pair.Key) == pair.Value),
                    "Coverage preflight matches the actual TTC face, including non-first faces");
            }
            Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(fontPath))), "System font metadata and face selection remain read-only");
        }

        // Windows Office families may be absent on Mac. A missing/PUA glyph must
        // not cause every TTC weight or an unrelated large emoji program to load.
        var path = Path.Combine(fixture, "office-cjk-fallback.docx");
        var paragraphs = string.Concat(new[] { "仿宋", "宋体", "微软雅黑", "LazyCat-Missing-Font" }.Select(family =>
            $"<w:p><w:r><w:rPr><w:rFonts w:ascii='{family}' w:eastAsia='{family}'/></w:rPr><w:t>中文阅读 · Office 中文标点，缺字\uf022\u200b。</w:t></w:r>" +
            $"<w:r><w:rPr><w:rFonts w:ascii='{family}' w:eastAsia='{family}'/><w:b/></w:rPr><w:t>粗体内容</w:t></w:r></w:p>"));
        ResourcePackage(path, new()
        {
            ["[Content_Types].xml"] = "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Override PartName='/word/document.xml' ContentType='application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml'/></Types>",
            ["word/document.xml"] = "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body>" + paragraphs + "</w:body></w:document>"
        });
        var before = SHA256.HashData(File.ReadAllBytes(path));
        var open = OfficeDocumentPages.OpenAsync(path, default); Pump(open, 30000);
        try
        {
            Check(open.Result.Sizes.Count > 0 && !open.Result.IsPdf, "Chinese Office font fallback opens within the unchanged worker resource limits");
            var pixels = open.Result.RenderAsync(0, new(800, 1000), default); Pump(pixels, 30000);
            using (pixels.Result) Check(pixels.Result.PixelSize.Height > 0, "CJK, bold and missing-glyph fallback still produce a readable document page");
        }
        finally { Pump(open.Result.DisposeAsync().AsTask(), 10000); }
        Check(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "Office font fallback leaves original document bytes unchanged");
    }
}
