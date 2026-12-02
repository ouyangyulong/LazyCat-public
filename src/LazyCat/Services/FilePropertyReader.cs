using LazyCat.Core;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Jfif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Png;
using MetadataExtractor.Formats.Bmp;
using MetadataExtractor.Formats.Gif;
using MetadataExtractor.Formats.WebP;
using MetadataExtractor.Formats.Photoshop;

namespace LazyCat.Services;

public interface IFilePropertyReader
{
    Task<FilePropertySnapshot> ReadAsync(ContentItem item, CancellationToken token);
}

public sealed class FilePropertyReader : IFilePropertyReader
{
    private readonly ResourceLoadGate gate = new(1);
    private readonly ISystemFileProperties systemProperties;
    private readonly ContentSources sources;
    public FilePropertyReader(ISystemFileProperties? systemProperties = null, ContentSources? sources = null)
    {
        this.systemProperties = systemProperties ?? new SystemFileProperties();
        this.sources = sources ?? new ContentSources(new TarContentSource(), new ZipContentSource(), new RarSevenZipContentSource());
    }
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".mp3", ".wav", ".flac", ".aac", ".m4a", ".m4b", ".ogg", ".oga", ".opus", ".wma", ".aiff", ".aif", ".ape", ".wv", ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".asf", ".mpeg", ".mpg", ".ogv" };
    private static readonly HashSet<string> ExtraImages = new(StringComparer.OrdinalIgnoreCase)
    { ".tif", ".tiff", ".psd", ".psb", ".heic", ".heif", ".avif" };
    public async Task<FilePropertySnapshot> ReadAsync(ContentItem item, CancellationToken token)
    {
        using var urgency = ContentWorkScheduler.Use(ContentWorkPriority.Visible);
        using var local = await gate.EnterAsync(token).ConfigureAwait(false);
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Metadata, token).ConfigureAwait(false);
        return await Task.Run(() => Read(item, token), token).ConfigureAwait(false);
    }
    private FilePropertySnapshot Read(ContentItem item, CancellationToken token)
    {
        using var background = BackgroundFileRead.Enter();
        using var policy = BackgroundFileRead.DenyHydration();
        var values = new Dictionary<PropertyField, string>
        { [PropertyField.Name] = item.DisplayName };
        IReadOnlyList<ExifEntry>? exif = null;
        if (!item.Location.IsLocal)
        {
            token.ThrowIfCancellationRequested();
            var format = FileFormats.IsTar(item.Location.FilePath) ? "TAR" : FileFormats.IsZip(item.Location.FilePath) ? "ZIP" : Path.GetExtension(item.Location.FilePath).ToLowerInvariant() is ".rar" or ".cbr" ? "RAR" : "7z";
            values[PropertyField.Type] = item.IsDirectory ? $"{format} 内文件夹" : $"{Path.GetExtension(item.Name).TrimStart('.').ToUpperInvariant()} · {format} 内文件";
            if (!item.IsDirectory && !item.IsPackage && item.Size is { } size) values[PropertyField.Size] = FormatBytes(size);
            if (!item.IsDirectory && FileFormats.CanReadInternally(item.Name)
                && FileAvailability.CanPreviewPath(item.Location.FilePath)
                && ContentDisplayIssues.Get(item.Location, ContentDisplayScope.Reading) is null
                && ContentDisplayIssues.Get(item.Location, ContentDisplayScope.Preview) is null)
            {
                values[PropertyField.PixelDimensions] = values[PropertyField.Resolution] = "";
                try
                {
                    using var read = ImageSourceRead.OpenAsync(sources.Resolve(item.Location), item.Location, token,
                        reading: false).GetAwaiter().GetResult();
                    exif = ReadImage(read.Stream, values, token);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ImageProcessingException)
                { return new(item, values, "属性读取失败。"); }
            }
            return new(item, values, Exif: exif);
        }
        string? notice = null;
        try
        {
            token.ThrowIfCancellationRequested();
            FileSystemInfo info = item.IsDirectory || item.IsPackage ? new DirectoryInfo(item.Location.FilePath) : new FileInfo(item.Location.FilePath);
            info.Refresh();
            if (!info.Exists) return new(item, values, "文件找不到。");
            var extension = Path.GetExtension(item.Name).ToLowerInvariant();
            var isImage = !item.IsDirectory && !item.IsPackage && (FileFormats.CanReadInternally(item.Name) || ExtraImages.Contains(extension));
            var isMedia = !item.IsDirectory && !item.IsPackage && MediaExtensions.Contains(extension);
            var isKindleBook = !item.IsDirectory && !item.IsPackage && FileFormats.IsKindleBook(item.Name);
            NativeFileProperties native;
            var dataLess = ContentFileAvailability.Shared.IsDataLess(item.Location);
            try { native = dataLess ? NativeFileProperties.Empty : systemProperties.Read(info.FullName, token); }
            catch (NotSupportedException) { native = NativeFileProperties.Empty; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            { native = NativeFileProperties.Empty; notice = "属性读取失败。"; }
            values[PropertyField.Type] = item.IsPackage ? (extension == ".app" ? "应用程序" : "macOS 软件包")
                : item.IsDirectory ? "文件夹" : extension.Length == 0 ? "文件（无扩展名）" :
                $"{extension.TrimStart('.').ToUpperInvariant()} · {FileFormats.Classify(item.Name) switch
                { FileFamily.Image => "图片", FileFamily.Archive => "压缩包", FileFamily.Pdf => "PDF 文档", FileFamily.Text => "文本文档", FileFamily.Markdown => "Markdown 文档", FileFamily.Ebook => "电子书", FileFamily.Office => "Office 文档", FileFamily.SystemPreview => "特殊格式", _ => MediaExtensions.Contains(extension) ? "音视频文件" : "文件" }}";
            values[PropertyField.Created] = info.CreationTime.ToString("yyyy-MM-dd HH:mm:ss");
            void ApplyNative()
            {
                foreach (var (field, value) in native.Values)
                {
                    if (field == PropertyField.Size && (item.IsDirectory || item.IsPackage)) continue;
                    // Finder and Explorer can use one handler's registered identifier for both Kindle formats.
                    if (field == PropertyField.Type && isKindleBook) continue;
                    if (!string.IsNullOrWhiteSpace(value)) values[field] = value;
                }
            }
            if (item.IsDirectory || item.IsPackage)
            {
                ApplyNative();
                return new(item, values, notice);
            }
            values[PropertyField.Size] = FormatBytes(((FileInfo)info).Length);
            if (isImage && !dataLess)
            {
                values[PropertyField.PixelDimensions] = "";
                values[PropertyField.Resolution] = "";
                try
                {
                    exif = ReadImage(info.FullName, values, token);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) when (native.Values.ContainsKey(PropertyField.PixelDimensions)
                    && native.Values.ContainsKey(PropertyField.Resolution) && native.Exif is { Count: > 0 }) { }
                catch (Exception) { notice = "属性读取失败。"; }
            }
            else if (isMedia && !dataLess)
            {
                try
                {
                    using var media = OpenMediaTags(info.FullName, TagLib.ReadStyle.Average, token);
                    var p = media.Properties;
                    var tag = media.Tag;
                    if (!string.IsNullOrWhiteSpace(tag.Album)) values[PropertyField.Album] = tag.Album;
                    if (!string.IsNullOrWhiteSpace(tag.MusicBrainzReleaseId)) values[PropertyField.AlbumId] = tag.MusicBrainzReleaseId + "（MusicBrainz Release ID）";
                    var artists = tag.Performers.Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
                    if (artists.Length == 0) artists = tag.AlbumArtists.Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
                    if (artists.Length > 0) values[PropertyField.Artist] = string.Join("; ", artists);
                    if (p.Duration > TimeSpan.Zero)
                        values[PropertyField.Duration] = $"{(int)p.Duration.TotalHours:00}:{p.Duration.Minutes:00}:{p.Duration.Seconds:00}.{p.Duration.Milliseconds:000}";
                    if (p.VideoWidth > 0 && p.VideoHeight > 0) values[PropertyField.PixelDimensions] = $"{p.VideoWidth} × {p.VideoHeight} 像素";
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { notice = "属性读取失败。"; }
            }
            exif ??= native.Exif;
            ApplyNative();
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { notice = "属性读取失败。"; }
        return new(item, values, notice, exif);
    }

    public static string FormatBytes(long bytes)
    {
        var units = new[] { "B", "KiB", "MiB", "GiB", "TiB" };
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes:N0} 字节" : $"{value:0.##} {units[unit]}（{bytes:N0} 字节）";
    }
    private static IReadOnlyList<ExifEntry>? ReadImage(string path, Dictionary<PropertyField, string> values, CancellationToken token)
    {
        using var permit = ImageReadGate.EnterAsync(token).AsTask().GetAwaiter().GetResult();
        using var stream = new CancellableReadStream(path, token);
        return ReadImage(stream, values, token);
    }
    private static IReadOnlyList<ExifEntry>? ReadImage(Stream stream, Dictionary<PropertyField, string> values, CancellationToken token)
    {
        if (OperatingSystem.IsMacOS() && stream.CanSeek && stream.Length >= 4)
        {
            var position = stream.Position;
            Span<byte> signature = stackalloc byte[4];
            stream.ReadExactly(signature); stream.Position = position;
            if (signature.SequenceEqual(new byte[] { 0x49, 0x49, 0xbc, 0x01 }))
            {
                var info = MacJpegXrDecoder.ReadInfo(stream, token);
                values[PropertyField.PixelDimensions] = $"{info.Size.Width} × {info.Size.Height} 像素";
                values[PropertyField.Resolution] = $"{info.Dpi.X:0.##} × {info.Dpi.Y:0.##} DPI";
                return null;
            }
        }
        var directories = ImageMetadataReader.ReadMetadata(stream);
        List<ExifEntry>? exif = null;
        foreach (var d in directories)
        {
            token.ThrowIfCancellationRequested();
            if (d is ExifDirectoryBase exifDirectory)
                foreach (var tag in d.Tags)
                    if (ExifDisplay.Read(exifDirectory, tag) is { } entry) (exif ??= []).Add(entry);
            var tags = d switch
            {
                JpegDirectory => (JpegDirectory.TagImageWidth, JpegDirectory.TagImageHeight),
                PngDirectory => (PngDirectory.TagImageWidth, PngDirectory.TagImageHeight),
                BmpHeaderDirectory => (BmpHeaderDirectory.TagImageWidth, BmpHeaderDirectory.TagImageHeight),
                GifHeaderDirectory => (GifHeaderDirectory.TagImageWidth, GifHeaderDirectory.TagImageHeight),
                WebPDirectory => (WebPDirectory.TagImageWidth, WebPDirectory.TagImageHeight),
                PsdHeaderDirectory => (PsdHeaderDirectory.TagImageWidth, PsdHeaderDirectory.TagImageHeight),
                ExifIfd0Directory => (ExifDirectoryBase.TagImageWidth, ExifDirectoryBase.TagImageHeight),
                _ => (0, 0)
            };
            if (tags.Item1 != 0 && d.TryGetInt32(tags.Item1, out var width) && d.TryGetInt32(tags.Item2, out var height)
                && width > 0 && height != 0 && string.IsNullOrWhiteSpace(values[PropertyField.PixelDimensions]))
                values[PropertyField.PixelDimensions] = $"{width} × {Math.Abs((long)height)} 像素";
            if (d is ExifIfd0Directory && d.TryGetInt32(ExifDirectoryBase.TagResolutionUnit, out var exifUnit))
                SetDpi(d, ExifDirectoryBase.TagXResolution, ExifDirectoryBase.TagYResolution, exifUnit == 2 ? 1 : exifUnit == 3 ? 2.54 : 0, values);
            else if (d is JfifDirectory && d.TryGetInt32(JfifDirectory.TagUnits, out var jfifUnit))
                SetDpi(d, JfifDirectory.TagResX, JfifDirectory.TagResY, jfifUnit == 1 ? 1 : jfifUnit == 2 ? 2.54 : 0, values);
            else if (d is PngDirectory && d.TryGetInt32(PngDirectory.TagUnitSpecifier, out var pngUnit) && pngUnit == 1)
                SetDpi(d, PngDirectory.TagPixelsPerUnitX, PngDirectory.TagPixelsPerUnitY, 0.0254, values);
            else if (d is BmpHeaderDirectory)
                SetDpi(d, BmpHeaderDirectory.TagXPixelsPerMeter, BmpHeaderDirectory.TagYPixelsPerMeter, 0.0254, values);
        }
        return exif?.Distinct().ToArray();
    }
    private static void SetDpi(MetadataExtractor.Directory directory, int xTag, int yTag, double scale, Dictionary<PropertyField, string> values)
    {
        if (scale > 0 && directory.TryGetDouble(xTag, out var x) && directory.TryGetDouble(yTag, out var y)
            && x > 0 && y > 0 && double.IsFinite(x) && double.IsFinite(y))
            values[PropertyField.Resolution] = $"{x * scale:0.##} × {y * scale:0.##} DPI";
    }
    internal static TagLib.File OpenMediaTags(string path, TagLib.ReadStyle style, CancellationToken token) =>
        TagLib.File.Create(new ReadOnlyMediaFile(path, token), null, style);

    private sealed class ReadOnlyMediaFile(string path, CancellationToken token) : TagLib.File.IFileAbstraction
    {
        public string Name => path;
        public Stream ReadStream => new CancellableReadStream(path, token);
        public Stream WriteStream => throw new NotSupportedException("属性读取不会写入文件。");
        public void CloseStream(Stream stream) => stream.Dispose();
    }
    private sealed class CancellableReadStream(string path, CancellationToken token)
        : ResidentReadStream(path)
    {
        public override int Read(byte[] buffer, int offset, int count) { token.ThrowIfCancellationRequested(); return base.Read(buffer, offset, count); }
        public override int Read(Span<byte> buffer) { token.ThrowIfCancellationRequested(); return base.Read(buffer); }
        public override int ReadByte() { token.ThrowIfCancellationRequested(); return base.ReadByte(); }
        public override long Seek(long offset, SeekOrigin origin) { token.ThrowIfCancellationRequested(); return base.Seek(offset, origin); }
    }
}
