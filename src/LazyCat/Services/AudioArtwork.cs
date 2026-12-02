using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;

namespace LazyCat.Services;

internal static class AudioArtwork
{
    private const int MaximumArtworkBytes = 8 << 20;
    private const int DefaultDisplaySide = 1024;
    private const int MaximumDisplaySide = 4096;

    internal static async Task<ResourceLease<WriteableBitmap>?> ReadAsync(string path, PixelSize screen, CancellationToken token)
    {
        try
        {
            using var priority = ContentWorkScheduler.Use(ContentWorkPriority.Reading);
            var stamp = SourceVersion.Capture(path);
            using var artwork = await Task.Run(async () =>
            {
                using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Metadata, token).ConfigureAwait(false);
                using var tagAllowance = ResourceBudget.Shared.Reserve("audio-artwork-tag-input", 3L * MaximumArtworkBytes);
                using var tags = FilePropertyReader.OpenMediaTags(path, TagLib.ReadStyle.PictureLazy, token);
                var pictures = tags.Tag.Pictures;
                var picture = pictures.FirstOrDefault(picture => picture.Type == TagLib.PictureType.FrontCover)
                    ?? pictures.FirstOrDefault();
                if (picture is null) return null;
                var data = picture.Data;
                token.ThrowIfCancellationRequested();
                return data.Count is > 0 and <= MaximumArtworkBytes
                    ? ResourceLease<byte[]>.Create(() => data.Data, _ => { }, "audio-artwork-encoded", data.Count)
                    : null;
            }, token).ConfigureAwait(false);
            if (artwork is null) return null;

            return await Task.Run(async () =>
            {
                using var pixels = await ImageReadGate.EnterAsync(token).ConfigureAwait(false);
                using var source = new MemoryStream(artwork.Value, writable: false);
                var sizeLimit = new PageDecodeSize(Math.Clamp(screen.Width, DefaultDisplaySide, MaximumDisplaySide),
                    Math.Clamp(screen.Height, DefaultDisplaySide, MaximumDisplaySide));
                using var decoded = StreamImageDecoder.Decode(source, true, sizeLimit, token, out var originalSize);
                token.ThrowIfCancellationRequested();
                if (SourceVersion.Capture(path) != stamp) return null;
                var size = decoded.PixelSize;
                var cover = ResourceLease<WriteableBitmap>.Create(
                    () => new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul),
                    bitmap => bitmap.Dispose(), "audio-artwork-display", (long)size.Width * size.Height * 4);
                try
                {
                    using var buffer = cover.Value.Lock();
                    decoded.CopyPixels(buffer, AlphaFormat.Premul);
                    DecodedPageInfo.Register(cover.Value, originalSize);
                    return cover;
                }
                catch { cover.Dispose(); throw; }
            }, token).ConfigureAwait(false);
        }
        catch (Exception error) when (ContentDisplayIssues.IsReadFailure(error)
            || error is TagLib.CorruptFileException or TagLib.UnsupportedFormatException)
        {
            System.Diagnostics.Trace.WriteLine("Audio artwork: " + error.Message);
            return null;
        }
    }
}
