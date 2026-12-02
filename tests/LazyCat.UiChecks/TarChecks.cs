using System.Formats.Tar;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckTar(string fixture)
    {
        var source = new TarContentSource();
        using var pixels = new SkiaSharp.SKBitmap(20, 30);
        using var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var image = encoded.ToArray();
        var paths = new List<string>();
        foreach (var format in new[] { TarEntryFormat.Pax, TarEntryFormat.Gnu, TarEntryFormat.Ustar, TarEntryFormat.V7 })
        {
            var path = Path.Combine(fixture, format + ".tar");
            paths.Add(path);
            using (var writer = new TarWriter(File.Create(path), format))
            {
                if (format == TarEntryFormat.Pax)
                    writer.WriteEntry(new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string> { ["comment"] = "LazyCat TAR test" }));
                void Add(string name, byte[]? bytes, TarEntryType type = TarEntryType.RegularFile)
                {
                    if (format == TarEntryFormat.V7 && type == TarEntryType.RegularFile) type = TarEntryType.V7RegularFile;
                    TarEntry entry = format switch
                    {
                        TarEntryFormat.Gnu => new GnuTarEntry(type, name),
                        TarEntryFormat.Ustar => new UstarTarEntry(type, name),
                        TarEntryFormat.V7 => new V7TarEntry(type, name),
                        _ => new PaxTarEntry(type, name)
                    };
                    if (type == TarEntryType.SymbolicLink) entry.LinkName = "../../outside.png";
                    using var data = bytes is null ? null : new MemoryStream(bytes);
                    if (data is not null) entry.DataStream = data;
                    writer.WriteEntry(entry);
                }
                Add("./", null, TarEntryType.Directory);
                Add("./10.png", image);
                Add("./2.png", image);
                Add("./章节/01.png", image);
                Add("./章节/说明.txt", "hello"u8.ToArray());
                Add("./empty/", null, TarEntryType.Directory);
                Add("./inner.cbz", []);
                Add("./link.png", null, TarEntryType.SymbolicLink);
                Add("../escape.png", image);
                Add("./.hidden.png", image);
                if (format is TarEntryFormat.Pax or TarEntryFormat.Gnu)
                    Add("./章节/" + new string('长', 110) + ".png", image);
            }
            var hash = SHA256.HashData(File.ReadAllBytes(path));
            var root = ZipContentSource.Root(path);
            Check(FileFormats.IsReadableArchive(path) && source.CanHandle(root), format + ": TAR is a virtual archive");
            var list = source.ListAsync(root, default); Pump(list);
            Check(list.Result.Count == 6 && list.Result.First().IsDirectory && list.Result.Any(item => item.Name == "章节"), format + ": visible root and implicit Unicode directory");
            var tree = source.ListAsync(root, default, true); Pump(tree);
            Check(tree.Result.Count == 2 && tree.Result.All(item => item.IsDirectory), format + ": tree lists directories only");
            var pages = source.ReadingItemsAsync(root, default); Pump(pages);
            Check(pages.Result[0].Name == "2.png" && pages.Result[1].Name == "10.png" && pages.Result.Any(item => item.Name == "inner.cbz")
                && pages.Result.All(item => !item.Name.Contains("escape") && !item.Name.Contains("hidden")), format + ": natural order, placeholders and path filtering");
            var cover = source.OpenCoverAsync(root, default); Pump(cover);
            using (var content = cover.Result!)
            using (var actual = new MemoryStream())
            {
                content.Stream.CopyTo(actual);
                Check(content.Item.Name == "2.png" && actual.ToArray().SequenceEqual(image), format + ": cover reads correct payload after indexing all entries");
            }
            foreach (var item in pages.Result.Where(item => item.Name.EndsWith(".png") && item.Name != "link.png"))
            {
                var pending = source.OpenReadAsync(item.Location, default); Pump(pending);
                using var data = pending.Result;
                using var actual = new MemoryStream(); data.CopyTo(actual);
                Check(actual.ToArray().SequenceEqual(image), format + ": selected image bytes " + item.Name);
            }
            var children = source.ReadingItemsAsync(new(path, "章节"), default); Pump(children);
            Check(children.Result.Count == (format is TarEntryFormat.Pax or TarEntryFormat.Gnu ? 3 : 2), format + ": child reading stays in subtree");
            Check(source.GetParent(new(path, "章节/01.png")) == new ContentLocation(path, "章节"), format + ": member parent navigation");
            var link = source.OpenReadAsync(new(path, "link.png"), default);
            try { Pump(link); throw new Exception("TAR link was read"); } catch (NotSupportedException) { }
            Check(link.IsFaulted && ArchiveHealth.DamagedMember(path) is null, format + ": links never followed or labelled corrupt");
            var properties = new FilePropertyReader().ReadAsync(pages.Result[0], default); Pump(properties);
            Check(properties.Result.Values[PropertyField.Type].Contains("TAR") && properties.Result.Values[PropertyField.PixelDimensions].Contains("20"), format + ": TAR properties and image dimensions");
            Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))), format + ": original archive unchanged");
            using var released = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Check(true, format + ": all source handles released");
        }
        var cbt = Path.Combine(fixture, "comic.cbt"); File.Copy(paths[0], cbt);
        paths.Add(cbt);
        Check(FileFormats.Classify(cbt) == FileFamily.Archive && source.CanHandle(ZipContentSource.Root(cbt)) && !FileFormats.IsReadableArchive("book.tar.gz"), "CBT alias supported; compound compression stays outside scope");
        var local = new LocalContentSource().ListAsync(ContentLocation.Local(fixture), default, true); Pump(local);
        Check(paths.All(path => local.Result.Any(item => item.Location.FilePath == path && !item.Location.IsLocal)), "Local tree discovers all TAR/CBT roots");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel(); var pending = source.ListAsync(ZipContentSource.Root(cbt), cancelled.Token);
            try { Pump(pending); } catch (OperationCanceledException) { }
            Check(pending.IsCanceled, "TAR cancellation is not damage");
        }
        var duplicate = Path.Combine(fixture, "duplicate.tar");
        using (var writer = new TarWriter(File.Create(duplicate)))
            foreach (var name in new[] { "2.png", "./2.png" })
            {
                using var bytes = new MemoryStream(image);
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = bytes });
            }
        var duplicateList = source.ListAsync(ZipContentSource.Root(duplicate), default);
        try { Pump(duplicateList); throw new Exception("Duplicate TAR path accepted"); } catch (InvalidDataException) { }
        Check(duplicateList.IsFaulted, "Normalized duplicate paths rejected");
        var broken = Path.Combine(fixture, "broken.tar");
        var damaged = File.ReadAllBytes(paths[2]); damaged[0] ^= 1; File.WriteAllBytes(broken, damaged);
        var damagedList = source.ListAsync(ZipContentSource.Root(broken), default);
        try { Pump(damagedList); throw new Exception("Damaged TAR header accepted"); } catch (InvalidDataException) { }
        Check(damagedList.IsFaulted, "Invalid TAR header checksum rejected");
        var extendedBroken = Path.Combine(fixture, "broken-pax.tar");
        damaged = File.ReadAllBytes(paths[0]); damaged[0] ^= 1; File.WriteAllBytes(extendedBroken, damaged);
        var extendedList = source.ListAsync(ZipContentSource.Root(extendedBroken), default);
        try { Pump(extendedList); throw new Exception("Damaged PAX header accepted"); } catch (InvalidDataException) { }
        Check(extendedList.IsFaulted, "PAX extension header checksum rejected");
        var truncated = Path.Combine(fixture, "truncated.tar");
        File.WriteAllBytes(truncated, File.ReadAllBytes(paths[2]).Take(1040).ToArray());
        var truncatedList = source.ListAsync(ZipContentSource.Root(truncated), default);
        try { Pump(truncatedList); throw new Exception("Truncated TAR accepted"); } catch (InvalidDataException) { }
        Check(truncatedList.IsFaulted, "Truncated TAR member rejected during discovery");
        var empty = Path.Combine(fixture, "empty.tar");
        using (var writer = new TarWriter(File.Create(empty))) { }
        var emptyPages = source.ReadingItemsAsync(ZipContentSource.Root(empty), default); Pump(emptyPages);
        Check(emptyPages.Result.Count == 0, "Empty TAR returns no reading pages");
        var emptyCover = source.OpenCoverAsync(ZipContentSource.Root(empty), default); Pump(emptyCover);
        Check(emptyCover.Result is null, "Empty TAR has no cover");
        var oversized = Path.Combine(fixture, "oversized.tar");
        var header = File.ReadAllBytes(paths[2]).Skip(512).Take(512).ToArray();
        var memberLength = ZipContentSource.MaxMemberBytes + 512;
        System.Text.Encoding.ASCII.GetBytes(Convert.ToString(memberLength, 8).PadLeft(11, '0') + "\0").CopyTo(header, 124);
        Array.Fill(header, (byte)32, 148, 8);
        System.Text.Encoding.ASCII.GetBytes(Convert.ToString(header.Sum(value => (int)value), 8).PadLeft(6, '0') + "\0 ").CopyTo(header, 148);
        using (var large = File.Create(oversized)) { large.Write(header); large.SetLength(512 + memberLength + 1024); }
        var largeRead = source.OpenReadAsync(new(oversized, "10.png"), default);
        try { Pump(largeRead); throw new Exception("Oversized TAR member accepted"); } catch (NotSupportedException) { }
        Check(largeRead.IsFaulted && ArchiveHealth.DamagedMember(oversized) is null, "128 MiB member bound is enforced without classifying size as damage");
        var metadataTooLarge = Path.Combine(fixture, "metadata-too-large.tar");
        header = File.ReadAllBytes(paths[0]).Take(512).ToArray();
        System.Text.Encoding.ASCII.GetBytes(Convert.ToString(5 * 1024 * 1024, 8).PadLeft(11, '0') + "\0").CopyTo(header, 124);
        Array.Fill(header, (byte)32, 148, 8);
        System.Text.Encoding.ASCII.GetBytes(Convert.ToString(header.Sum(value => (int)value), 8).PadLeft(6, '0') + "\0 ").CopyTo(header, 148);
        File.WriteAllBytes(metadataTooLarge, header);
        var metadataList = source.ListAsync(ZipContentSource.Root(metadataTooLarge), default);
        try { Pump(metadataList); throw new Exception("Oversized TAR metadata accepted"); } catch (NotSupportedException) { }
        Check(metadataList.IsFaulted && ArchiveHealth.DamagedMember(metadataTooLarge) is null, "Metadata bound is checked before framework payload allocation");

        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")), new SortSettingsStore(Path.Combine(fixture, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumbs.json")), themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "playback.json")), windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Call(string method, params object?[] args) => typeof(MainWindow).GetMethod(method, flags)!.Invoke(window, args);
        var reading = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
        try
        {
            foreach (var path in new[] { paths[0], cbt })
            {
                Pump((Task)Call("OpenFilePath", path)!);
                WaitUntil(() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible && typeof(MainWindow).GetField("bitmap", flags)!.GetValue(window) is not null);
                Check(reading.Pages.Count == 7 && reading.Current?.Name == "2.png", Path.GetExtension(path) + ": opens reader with natural order and all members");
                var entry = (FileEntry)Call("ReadingOperationTarget", new object?[] { null })!;
                var backend = ArchiveExtractionTools.Find();
                var capability = backend?.CanExtractAsync(path, default);
                if (capability is not null) Pump(capability);
                var menu = (MenuItem)Call("CreateExtractionMenu", entry)!;
                if (capability?.Result == true) WaitUntil(() => ExtractionDestinations(menu).All(item => item.IsEnabled));
                Check(ExtractionDestinations(menu).All(item => item.IsEnabled == (capability?.Result == true)), "TAR reading extraction follows current platform capability");
                reading.Select(new(path, "章节/说明.txt")); Call("ShowPage");
                WaitUntil(() => FilePlaceholderPages.FileName((Avalonia.Media.Imaging.Bitmap?)typeof(MainWindow).GetField("bitmap", flags)!.GetValue(window)) == "说明.txt");
                Check(true, Path.GetExtension(path) + ": non-image placeholder renders");
            }
        }
        finally { window.Close(); }
        if (OperatingSystem.IsWindows()) CheckTarExtraction(Directory.CreateDirectory(Path.Combine(fixture, "extraction")).FullName);
        else Console.WriteLine("INFO: Mac system extraction is covered by --system-extraction-ui; the Windows graphical-tool group is platform-specific.");
    }
}
