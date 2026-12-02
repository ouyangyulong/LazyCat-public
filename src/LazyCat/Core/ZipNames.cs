using System.Globalization;
using System.Text;
using ICSharpCode.SharpZipLib.Zip;

namespace LazyCat.Core;

// Decode names separately from member data. Entry ordinals retain identity even when encodings differ.
public static class ZipNames
{
    public sealed record Snapshot(string[] Names, int? ToolCodePage);
    private static readonly UTF8Encoding utf8 = new(false, true);
    static ZipNames() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    public static Snapshot Read(string path, CancellationToken token)
    {
        using var file = BackgroundFileRead.Open(path, FileShare.Read);
        return Read(file, token);
    }
    public static Snapshot Read(Stream file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var position = file.Position;
        try
        {
            file.Position = 0;
            using var zip = new ZipFile(file, true, StringCodec.FromEncoding(Encoding.Latin1));
            if (zip.Count > ZipContentSource.MaxEntries) throw new NotSupportedException("ZIP 条目过多，暂无法浏览。");
            var names = new string[zip.Count];
            var legacy = new List<(int Index, byte[] Raw)>();
            for (var index = 0; index < names.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var entry = zip[index];
                if (entry.IsUnicodeText) { names[index] = entry.Name; continue; }
                var raw = Encoding.Latin1.GetBytes(entry.Name);
                var unicode = UnicodeName(entry.ExtraData, raw);
                if (unicode is not null) names[index] = unicode;
                else legacy.Add((index, raw));
            }
            var validUtf8 = legacy.All(item => IsUtf8(item.Raw));
            var defaultCodePage = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
            if (defaultCodePage is 0 or 65001) defaultCodePage = 936;
            var codePage = validUtf8 ? 65001 : defaultCodePage;
            if (!validUtf8)
            {
                // Unlabelled byte sequences can be ambiguous. Prefer the system language;
                // use the current language when multiple legacy code pages are valid.
                codePage = new[] { defaultCodePage, 932, 950, 437 }.Distinct().First(candidate =>
                {
                    var decoder = Encoding.GetEncoding(candidate, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                    try { foreach (var item in legacy) _ = decoder.GetString(item.Raw); return true; }
                    catch (DecoderFallbackException) { return false; }
                });
            }
            var encoding = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            foreach (var item in legacy)
            {
                token.ThrowIfCancellationRequested();
                try { names[item.Index] = encoding.GetString(item.Raw); }
                catch (DecoderFallbackException)
                { throw new NotSupportedException("暂时无法正确读取此压缩包的文件名。"); }
            }
            return new(names, legacy.Any(item => item.Raw.Any(value => value >= 128)) ? codePage : null);
        }
        catch (ZipException ex) { throw new InvalidDataException("ZIP 目录索引无法读取。", ex); }
        finally { file.Position = position; }
    }
    private static bool IsUtf8(byte[] raw)
    {
        try { _ = utf8.GetString(raw); return true; }
        catch (DecoderFallbackException) { return false; }
    }
    private static string? UnicodeName(byte[]? extra, byte[] raw)
    {
        if (extra is null) return null;
        for (var offset = 0; offset + 4 <= extra.Length;)
        {
            var tag = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(extra.AsSpan(offset));
            var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(extra.AsSpan(offset + 2));
            offset += 4;
            if (offset + length > extra.Length) break;
            if (tag == 0x7075 && length >= 5 && extra[offset] == 1)
            {
                var crc = new ICSharpCode.SharpZipLib.Checksum.Crc32(); crc.Update(raw);
                if ((uint)crc.Value == System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(extra.AsSpan(offset + 1)))
                {
                    try { return utf8.GetString(extra, offset + 5, length - 5); }
                    catch (DecoderFallbackException) { }
                }
            }
            offset += length;
        }
        return null;
    }
}
