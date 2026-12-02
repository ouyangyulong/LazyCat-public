using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using LazyCat.Services;
using MiniSoftware;

internal static partial class Program
{
    private static void CheckReadOnlyContents(string fixture)
    {
        // Compare the rendered document, not private parser implementation details.
        foreach (var cached in new[] { false, true })
        {
            var source = Path.Combine(fixture, cached ? "cached-toc.docx" : "empty-toc.docx");
            using (var stream = File.Create(source))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                void Part(string name, string xml)
                { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(xml); }
                Part("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="xml" ContentType="application/xml"/></Types>""");
                var result = cached ? "<w:r><w:t>Saved directory entry 77</w:t></w:r>" : "";
                Part("word/document.xml", """<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:fldChar w:fldCharType="begin"/></w:r><w:r><w:instrText> TOC \o "1-3" </w:instrText></w:r><w:r><w:fldChar w:fldCharType="separate"/></w:r>"""
                    + result + """<w:r><w:fldChar w:fldCharType="end"/></w:r></w:p><w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Unique source heading</w:t></w:r></w:p><w:p><w:r><w:rPr><w:b/><w:sz w:val="40"/></w:rPr><w:t>Large bold body text</w:t></w:r></w:p></w:body></w:document>""");
            }
            var hash = SHA256.HashData(File.ReadAllBytes(source));
            IReadOnlyList<MiniPdfOutlineEntry> outline = [];
            using var output = new MemoryStream();
            using (var input = File.OpenRead(source))
                MiniPdf.ConvertToPdf(input, output, new() { OutlineReady = entries => outline = entries });
            Check(outline.Count == 1 && outline[0].Title == "Unique source heading" && outline[0].PageIndex == 0,
                "Heading styles still provide navigation; large bold body text is not inferred as a heading");
            var rendered = Path.Combine(fixture, cached ? "cached-toc.pdf" : "empty-toc.pdf");
            File.WriteAllBytes(rendered, output.ToArray());
            var content = ReadFixturePdfText(rendered);
            Check(content.Split("Unique source heading", StringSplitOptions.None).Length - 1 == 1,
                "An empty TOC does not manufacture a second copy of the source heading in the document body");
            Check(content.Contains("Large bold body text"), "Body text remains readable");
            Check(content.Contains("Saved directory entry 77") == cached,
                "Saved TOC text and its original page number are preserved without rebuilding or correcting them");
            Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))), "Reading leaves the source DOCX byte-identical");
        }
    }
    private static string ReadFixturePdfText(string path)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("This rendered-text regression uses PDFKit on macOS.");
        _ = FixturePdfNative.Library;
        var pool = FixturePdfNative.Push();
        var url = IntPtr.Zero; var document = IntPtr.Zero;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(path);
            url = FixturePdfNative.CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, bytes, bytes.Length, false);
            document = FixturePdfNative.Arg(FixturePdfNative.Send(FixturePdfNative.Class("PDFDocument"), FixturePdfNative.Sel("alloc")), FixturePdfNative.Sel("initWithURL:"), url);
            if (document == IntPtr.Zero) throw new InvalidDataException("Cannot inspect the generated fixture PDF.");
            var text = new StringBuilder();
            var count = FixturePdfNative.Send(document, FixturePdfNative.Sel("pageCount")).ToInt64();
            for (var index = 0; index < count; index++)
            {
                var page = FixturePdfNative.Arg(document, FixturePdfNative.Sel("pageAtIndex:"), (IntPtr)index);
                var value = FixturePdfNative.Send(page, FixturePdfNative.Sel("string"));
                if (value != IntPtr.Zero) text.Append(System.Runtime.InteropServices.Marshal.PtrToStringUTF8(FixturePdfNative.Send(value, FixturePdfNative.Sel("UTF8String"))));
            }
            return text.ToString();
        }
        finally
        {
            if (document != IntPtr.Zero) FixturePdfNative.Send(document, FixturePdfNative.Sel("release"));
            if (url != IntPtr.Zero) FixturePdfNative.CFRelease(url);
            FixturePdfNative.Pop(pool);
        }
    }
    private static class FixturePdfNative
    {
        internal static readonly IntPtr Library = System.Runtime.InteropServices.NativeLibrary.Load("/System/Library/Frameworks/Quartz.framework/Frameworks/PDFKit.framework/PDFKit");
        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        [System.Runtime.InteropServices.DllImport(ObjC, EntryPoint = "objc_getClass")] internal static extern IntPtr Class(string name);
        [System.Runtime.InteropServices.DllImport(ObjC, EntryPoint = "sel_registerName")] internal static extern IntPtr Sel(string name);
        [System.Runtime.InteropServices.DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPush")] internal static extern IntPtr Push();
        [System.Runtime.InteropServices.DllImport(ObjC, EntryPoint = "objc_autoreleasePoolPop")] internal static extern void Pop(IntPtr pool);
        [System.Runtime.InteropServices.DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern IntPtr Send(IntPtr value, IntPtr selector);
        [System.Runtime.InteropServices.DllImport(ObjC, EntryPoint = "objc_msgSend")] internal static extern IntPtr Arg(IntPtr value, IntPtr selector, IntPtr argument);
        [System.Runtime.InteropServices.DllImport(CF)] internal static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte[] bytes, nint length, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.I1)] bool directory);
        [System.Runtime.InteropServices.DllImport(CF)] internal static extern void CFRelease(IntPtr value);
    }

}
