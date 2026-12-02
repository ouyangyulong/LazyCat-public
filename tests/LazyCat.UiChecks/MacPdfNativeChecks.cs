using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckMacPdfNative(string fixture)
    {
        if (!OperatingSystem.IsMacOS()) return;
        var path = Path.Combine(fixture, "裁剪与批注.pdf");
        static string Stream(string content, string attributes = "") => $"<< {attributes} /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}endstream";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 4 /Kids [3 0 R 4 0 R 5 0 R 9 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /CropBox [50 100 250 400] /Resources <<>> /Contents 6 0 R /Annots [7 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /CropBox [50 100 250 400] /Rotate 90 /Resources <<>> /Contents 6 0 R /Annots [7 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /CropBox [50 100 250 400] /Rotate 270 /Resources <<>> /Contents 6 0 R >>",
            Stream("1 0 0 rg 70 120 60 60 re f\n"),
            "<< /Type /Annot /Subtype /Square /Rect [100 200 180 260] /F 4 /C [0 1 0] /AP << /N 8 0 R >> >>",
            Stream("0 1 0 rg 0 0 80 60 re f\n", "/Type /XObject /Subtype /Form /BBox [0 0 80 60] /Resources <<>>"),
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 600] /CropBox [-50 -50 450 650] /Resources <<>> /Contents 6 0 R >>"
        };
        var data = new StringBuilder("%PDF-1.7\n"); var offsets = new List<int> { 0 };
        for (var i = 0; i < objects.Length; i++)
        { offsets.Add(data.Length); data.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        var xref = data.Length; data.Append($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) data.Append($"{offset:D10} 00000 n \n");
        data.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(path, data.ToString(), Encoding.ASCII);
        var before = SHA256.HashData(File.ReadAllBytes(path));
        var open = OfficeDocumentPages.OpenPdfAsync(path, null, default); Pump(open, 30000);
        using (var document = open.Result)
        {
            Check(document.Sizes[0].Width < 270 && document.Sizes[0].Height == 400 && document.Sizes[1].Width == 400
                && document.Sizes[2].Width == 400, "Native PDF uses the crop box and both intrinsic rotation directions");
            Check(document.Sizes[3].Width == 533 && document.Sizes[3].Height == 800,
                "A CropBox extending outside the MediaBox uses their intersection for display dimensions");
            for (var page = 0; page < 4; page++)
            {
                var rendering = document.RenderAsync(page, new(600, 600), default); Pump(rendering, 30000);
                using var bitmap = rendering.Result;
                bitmap.Save(Path.Combine(fixture, $"native-crop-annotation-{page}.png"));
                using var stream = new MemoryStream(); bitmap.Save(stream); stream.Position = 0;
                using var pixels = SkiaSharp.SKBitmap.Decode(stream);
                var red = pixels.Pixels.Count(color => color.Red > 240 && color.Green < 20 && color.Blue < 20);
                var green = pixels.Pixels.Count(color => color.Green > 240 && color.Red < 20 && color.Blue < 20);
                Check(red > 1000 && (page >= 2 ? green == 0 : green > 1000),
                    $"Native PDF page {page + 1} preserves cropped content and only its visible annotation appearance");
                if (page == 0)
                {
                    var center = pixels.GetPixel(pixels.Width * 45 / 100, pixels.Height * 57 / 100);
                    Check(center.Green > 240 && center.Red < 20, "PDFKit annotation drawing uses the same upright crop coordinates as the reader");
                }
            }
            // Disposal also releases PDFKit's lazily opened annotation document.
            var worker = typeof(OfficeDocumentPages).GetField("worker", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(document)!;
            var pid = (int)worker.GetType().GetProperty("ProcessId", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker)!;
            document.Dispose();
            WaitUntil(() =>
            {
                try { using var process = System.Diagnostics.Process.GetProcessById(pid); return process.HasExited; }
                catch (ArgumentException) { return true; }
            });
            Check(true, "Closing an annotated native PDF releases its worker and PDFKit resources");
        }
        Check(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), "Native page and annotation rendering never writes the source PDF");
    }
}
