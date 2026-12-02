using System.Security.Cryptography;
using System.Text;
using LazyCat.Core;
using LazyCat.Services;
using ICSharpCode.SharpZipLib.Zip;

internal static partial class Program
{
    private static void CheckZipNames(string fixture, string? sample)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ZipPasswords.Clear();
        var originalCulture = System.Globalization.CultureInfo.CurrentCulture;
        var source = new ZipContentSource();
        using var pixels = new SkiaSharp.SKBitmap(20, 30);
        using var png = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var data = png.ToArray();
        var tool = InstalledArchiveTool.Find() as InstalledArchiveTool;
        string? unicodePath = null;
        foreach (var page in new[] { 936, 932, 65001 })
        foreach (var encrypted in new[] { false, true })
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(page == 932 ? "ja-JP" : "zh-CN");
            var path = Path.Combine(fixture, $"names-{page}-{encrypted}.zip");
            var directory = page == 932 ? "さあ、やってみよう" : "来来日本語かな";
            var member = directory + "/画像01.png";
            var codec = StringCodec.FromCodePage(page);
            if (page != 65001) codec = codec.WithForcedLegacyEncoding();
            using (var zip = new ZipOutputStream(File.Create(path), codec) { Password = encrypted ? "Synthetic123" : null })
            {
                zip.PutNextEntry(new ZipEntry(member) { IsUnicodeText = page == 65001 });
                zip.Write(data); zip.CloseEntry(); zip.Finish();
            }
            if (page == 65001) unicodePath = path;
            var hash = SHA256.HashData(File.ReadAllBytes(path));
            var names = ZipNames.Read(path, default);
            Check(names.Names.Single() == member, $"{page}/{encrypted}: original Chinese/Japanese member names decode without replacement characters");
            var root = source.ListAsync(ZipContentSource.Root(path), default); Pump(root);
            Check(root.Result.Single().Name == directory, $"{page}/{encrypted}: virtual directory names match their original text");
            var reading = source.ReadingItemsAsync(ZipContentSource.Root(path), default); Pump(reading);
            Check(reading.Result.Single().Location.MemberPath == member, $"{page}/{encrypted}: recursive reading uses the same decoded path");
            if (encrypted) Pump(ZipPasswords.UnlockAsync(path, "Synthetic123", default));
            var read = source.OpenReadAsync(new ContentLocation(path, member), default); Pump(read);
            using (var stream = read.Result)
            using (var copy = new MemoryStream())
            { stream.CopyTo(copy); Check(copy.ToArray().SequenceEqual(data), $"{page}/{encrypted}: renamed display paths retain the exact original entry identity"); }
            if (tool is not null && !encrypted)
            {
                var destination = Path.Combine(fixture, "extract-" + page);
                Pump(ZipExtraction.ExtractAsync(tool, new ContentLocation(path, directory), reading.Result, destination,
                    ExtractionConflict.Skip, default), 30000);
                Check(File.ReadAllBytes(Path.Combine(destination, directory, "画像01.png")).SequenceEqual(data),
                    $"{page}: real 7-Zip selection and output names agree with the browser");
            }
            Check(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(hash), $"{page}/{encrypted}: name decoding and extraction leave source bytes unchanged");
        }
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("ja-JP");
        Check(ZipNames.Read(unicodePath!, default).Names.Single() == "来来日本語かな/画像01.png",
            "The system legacy code page never overrides a valid UTF-8 flag");
        System.Globalization.CultureInfo.CurrentCulture = originalCulture;
        CheckUnicodeZipExtra(fixture);
        if (sample is not null)
        {
            var hash = SHA256.HashData(File.ReadAllBytes(sample));
            var root = source.ListAsync(ZipContentSource.Root(sample), default); Pump(root);
            Check(root.Result.Any(item => item.Name == "来来") && root.Result.Any(item => item.Name == "333"),
                "User-provided archive: GBK 来来 and ASCII 333 directory names both display correctly without needing a password");
            Check(SHA256.HashData(File.ReadAllBytes(sample)).SequenceEqual(hash), "User-provided archive was inspected read-only and remains unchanged");
        }
        ZipPasswords.Clear();
    }
    private static void CheckUnicodeZipExtra(string fixture)
    {
        foreach (var valid in new[] { true, false })
        {
            var path = Path.Combine(fixture, "unicode-extra-" + valid + ".zip");
            const string rawName = "legacy.txt";
            var crc = new ICSharpCode.SharpZipLib.Checksum.Crc32(); crc.Update(Encoding.ASCII.GetBytes(rawName));
            var unicode = Encoding.UTF8.GetBytes("日本語目录.txt");
            var extra = new byte[9 + unicode.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(extra, 0x7075);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(extra.AsSpan(2), (ushort)(5 + unicode.Length));
            extra[4] = 1;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(extra.AsSpan(5), valid ? (uint)crc.Value : 0);
            unicode.CopyTo(extra, 9);
            using (var zip = new ZipOutputStream(File.Create(path)))
            { zip.PutNextEntry(new ZipEntry(rawName) { IsUnicodeText = false, ExtraData = extra }); zip.WriteByte(42); zip.CloseEntry(); zip.Finish(); }
            Check(ZipNames.Read(path, default).Names.Single() == (valid ? "日本語目录.txt" : rawName),
                valid ? "Validated Unicode path extra fields take precedence over legacy names" : "Unicode path fields with a mismatched CRC cannot replace an entry name");
        }
    }
}
