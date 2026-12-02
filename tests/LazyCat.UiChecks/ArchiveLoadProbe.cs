using System.Diagnostics;
using LazyCat.Core;
using LazyCat.Services;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Readers;

internal static partial class Program
{
    private static void ProbeArchiveLoad(string path)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        var watch = Stopwatch.StartNew();
        Console.WriteLine($"METADATA ms={watch.Elapsed.TotalMilliseconds:F1} bytes={new FileInfo(path).Length} dataless={MacFileSystem.IsDataLess(path)}");
        watch.Restart();
        using (var input = File.OpenRead(path))
        using (var archive = SevenZipArchive.OpenArchive(input, new ReaderOptions()))
        {
            var entries = archive.Entries.ToArray();
            var images = entries.Where(entry => !entry.IsDirectory && FileFormats.CanReadInternally(entry.Key ?? ""))
                .OrderBy(entry => entry.Key ?? "", Comparer<string>.Create(FileOrdering.CompareNames)).ToArray();
            var cover = images.FirstOrDefault();
            var replay = cover is null ? 0 : entries.TakeWhile(entry => !ReferenceEquals(entry, cover)).Sum(entry => Math.Max(0, entry.Size));
            Console.WriteLine($"INDEX ms={watch.Elapsed.TotalMilliseconds:F1} solid={archive.IsSolid} entries={entries.Length} images={images.Length} expanded={entries.Sum(entry => Math.Max(0, entry.Size))} firstImageSize={cover?.Size} replayPrefix={replay}");
        }
        var source = new RarSevenZipContentSource();
        watch.Restart();
        var task = source.OpenCoverAsync(ZipContentSource.Root(path), token); Pump(task, 95000);
        using (var cover = task.Result)
            Console.WriteLine($"COVER_STREAM ms={watch.Elapsed.TotalMilliseconds:F1} bytes={cover?.Stream.Length}");
        watch.Restart();
        var thumbnails = new ThumbnailService(new ContentSources(source, new LocalContentSource()));
        var image = thumbnails.ReadAsync(new(ContentLocation.Local(path), Path.GetFileName(path), false, null), token);
        Pump(image, 95000); using (image.Result)
            Console.WriteLine($"THUMBNAIL ms={watch.Elapsed.TotalMilliseconds:F1} pixels={image.Result?.PixelSize}");
    }
}
