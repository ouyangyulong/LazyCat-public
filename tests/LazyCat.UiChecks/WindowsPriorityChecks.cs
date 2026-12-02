using Avalonia;
using Avalonia.Controls;
using LazyCat.Core;
using LazyCat.Services;
using System.Diagnostics;
using System.Text;
using System.Formats.Tar;
using System.Reflection;

internal static partial class Program
{
    private static void CheckWindowsCacheProof(string path, string output)
    {
        Check(LocalPreviewRevision.Capture(path) is not null, "The selected source supports reliable local revision reuse");
        var item = new ContentItem(ContentLocation.Local(path), Path.GetFileName(path), false, new FileInfo(path).Length);
        var disk = new ThumbnailDiskCache(Path.Combine(output, "cache"), 16L << 20);
        using var cache = new ThumbnailMemoryCache(new ThumbnailService(new ContentSources(new LocalContentSource(), new ZipContentSource())), capacity: 0, disk: disk);
        for (var pass = 0; pass < 2; pass++)
        {
            var before = cache.ValidationBytes;
            var clock = Stopwatch.StartNew();
            var read = cache.ReadAsync(item, 190, default); Pump(read, 120000);
            using var lease = read.Result;
            Check(lease is not null, "The selected source returns a real thumbnail on pass " + (pass + 1));
            Console.WriteLine($"pass={pass + 1} elapsedMs={clock.ElapsedMilliseconds} validationBytes={cache.ValidationBytes - before} diskHits={disk.Hits}");
            Check(cache.ValidationBytes == before, "NTFS preview preparation does not hash the full source");
            if (pass == 1) Check(disk.Hits > 0, "Returning to the source reuses its disk thumbnail");
        }
    }

    private static void CheckWindowsPriority(string fixture)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        CheckWindowsLocationTree(fixture);
        var path = Path.Combine(fixture, "revision.bin");
        File.WriteAllText(path, "original");
        var originalTime = File.GetLastWriteTimeUtc(path);
        var revision = LocalPreviewRevision.Capture(path);
        Console.WriteLine("NTFS revision available: " + (revision is not null));
        Check(revision is not null, "A local NTFS file supplies a journal-backed revision");
        Check(LocalPreviewRevision.Capture(path) == revision, "Reading a stable NTFS revision does not change its evidence");
        using (var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            Check(LocalPreviewRevision.Capture(path) is null, "An active writer prevents reusing a potentially stale NTFS proof");
        File.WriteAllText(path, "modified"); File.SetLastWriteTimeUtc(path, originalTime);
        Check(LocalPreviewRevision.Capture(path) != revision, "Same-length content changes with restored modification time invalidate NTFS proof");
        var changed = LocalPreviewRevision.Capture(path);
        var replacement = Path.Combine(fixture, "replacement.bin"); File.WriteAllText(replacement, "modified");
        File.SetLastWriteTimeUtc(replacement, originalTime); File.Move(replacement, path, true);
        Check(LocalPreviewRevision.Capture(path) != changed, "Replacing a file with equal bytes and timestamps changes its NTFS identity");

        Check(!BackgroundFileRead.Active, "Foreground reads begin unrestricted");
        using (BackgroundFileRead.Enter())
        {
            Check(BackgroundFileRead.Active, "Windows background intent is tracked across the shared scope");
            var task = Task.Run(() => { using var stream = BackgroundFileRead.Open(path); return new StreamReader(stream).ReadToEnd(); }); Pump(task);
            Check(task.Result == "modified", "Local background data remains readable across an await boundary");
            using var read = BackgroundFileRead.Open(path);
            try
            {
                using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                Check(false, "A normal background handle must reject concurrent conversion or writes");
            }
            catch (IOException) { Check(true, "Local background handle denies concurrent writers while it borrows resident data"); }
        }
        Check(!BackgroundFileRead.Active, "Leaving a Windows background scope restores foreground intent");

        var image = Path.Combine(fixture, "cached.png");
        using (var bitmap = ResourceBitmap()) bitmap.Save(image);
        using (var padding = new FileStream(image, FileMode.Append)) padding.Write(new byte[8]);
        var imageTime = File.GetLastWriteTimeUtc(image);
        var item = new ContentItem(ContentLocation.Local(image), "cached.png", false, new FileInfo(image).Length);
        var sources = new ContentSources(new LocalContentSource());
        var disk = new ThumbnailDiskCache(Path.Combine(fixture, "cache"), 16L << 20);
        using (var cache = new ThumbnailMemoryCache(new ThumbnailService(sources), disk: disk))
        {
            void Read() { var operation = cache.ReadAsync(item, 190, default); Pump(operation); using var lease = operation.Result; Check(lease is not null, "The real thumbnail cache returns a picture"); }
            var clock = Stopwatch.StartNew(); Read();
            var first = cache.ValidationBytes;
            Console.WriteLine($"Initial proof: bytes={first}, elapsedMs={clock.ElapsedMilliseconds}");
            clock.Restart(); Read();
            Check(first == 0 && cache.ValidationBytes == 0 && disk.Writes == 1,
                "First and repeated NTFS thumbnails avoid whole-source hashing and write one PNG");
            Console.WriteLine($"Repeated proof: bytes={cache.ValidationBytes-first}, elapsedMs={clock.ElapsedMilliseconds}");
            using (var edited = new FileStream(image, FileMode.Open, FileAccess.Write, FileShare.Read))
            { edited.Position = edited.Length - 1; edited.WriteByte(1); }
            File.SetLastWriteTimeUtc(image, imageTime);
            Read();
            Check(cache.ValidationBytes == 0 && disk.Writes == 2,
                "Changing content with unchanged size and timestamp generates a new versioned PNG without hashing");
        }
        var reopened = new ThumbnailDiskCache(disk.DirectoryPath, 16L << 20);
        using (var cache = new ThumbnailMemoryCache(new ThumbnailService(sources), disk: reopened))
        {
            var operation = cache.ReadAsync(item, 190, default); Pump(operation); using var lease = operation.Result;
            Check(lease is not null && cache.ValidationBytes == 0 && reopened.Hits == 1 && reopened.Writes == 0,
                "A fresh store finds the disk picture from the current NTFS version without reading source content");
            using (var writer = new FileStream(image, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                operation = cache.ReadAsync(item, 190, default); Pump(operation);
                using var unproven = operation.Result;
                Check(unproven is null && reopened.Hits == 1, "A source with an active writer cannot reuse a previously verified thumbnail");
            }
            var next = Path.Combine(fixture, "next.png");
            File.Copy(image, next);
            File.SetLastWriteTimeUtc(next, imageTime);
            File.Move(next, image, true);
            operation = cache.ReadAsync(item, 190, default); Pump(operation);
            using var replacementLease = operation.Result;
            Check(replacementLease is not null && !ReferenceEquals(replacementLease.Bitmap, lease!.Bitmap)
                && cache.ValidationBytes == 0 && reopened.Writes == 1 && reopened.Hits == 1,
                "Atomic replacement with the same length and timestamp cannot reuse the old disk or memory picture");
        }

        var primary = new PriorityExtractionTool(); var secondary = new PriorityExtractionTool(); var discoveries = 0;
        var preferred = new PreferredArchiveExtractionTool(primary, (_, _) => { discoveries++; return Task.FromResult<IArchiveExtractionTool?>(secondary); });
        var choice = preferred.ResolveAsync(path, default); Pump(choice);
        Check(ReferenceEquals(choice.Result, primary) && discoveries == 0, "Available system extraction does not discover or call a third-party tool");
        primary.Available = false;
        choice = preferred.ResolveAsync(path, default); Pump(choice);
        Check(ReferenceEquals(choice.Result, secondary) && discoveries == 1, "An unsupported system capability falls back to the eligible installed tool");
        secondary.Available = false;
        var unavailable = preferred.CanExtractAsync(path, default); Pump(unavailable);
        Check(!unavailable.Result, "No usable backend keeps extraction unavailable");
        primary.Available = true; primary.FailExtraction = true; secondary.Available = true;
        var extraction = preferred.ExtractAsync(path, fixture, ["selected"], ExtractionConflict.Ask, default);
        try { Pump(extraction); Check(false, "Partial extraction failures must not silently retry another backend"); }
        catch (IOException) { Check(secondary.Extractions == 0, "A chosen extraction backend failing after start never retries the other tool"); }
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        var before = discoveries;
        try { Pump(preferred.ResolveAsync(path, cancellation.Token)); Check(false, "Cancelled extraction must not choose a tool"); }
        catch (OperationCanceledException) { Check(discoveries == before, "Cancelled capability selection does not probe fallback tools"); }

        var archive = Path.Combine(fixture, "unicode.tar");
        using (var writer = new TarWriter(File.Create(archive), TarEntryFormat.Pax))
        {
            using var bytes = new MemoryStream(Encoding.UTF8.GetBytes("generated fallback payload"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "中文条目.txt") { DataStream = bytes });
        }
        var installed = ArchiveExtractionTools.Find()!;
        choice = ArchiveExtractionTools.ResolveAsync(installed, archive, default); Pump(choice, 30000);
        Console.WriteLine("Unicode TAR selected backend: " + choice.Result?.Name);
        Check(choice.Result is InstalledArchiveTool, "A real non-ASCII TAR resolves to an installed third-party tool when the system rejects its manifest");
        var target = Path.Combine(fixture, "unicode-output");
        var sourceHash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(archive));
        Pump(ZipExtraction.ExtractAsync(installed, ZipContentSource.Root(archive),
            [new(new(archive, "中文条目.txt"), "中文条目.txt", false, null)], target, ExtractionConflict.Skip, default), 30000);
        Check(File.ReadAllText(Path.Combine(target, "中文条目.txt")) == "generated fallback payload",
            "The real fallback preserves Unicode selection names and extracts only the generated member");
        Check(sourceHash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(archive))),
            "Selecting and running the fallback leaves the source archive unchanged");
    }

    private static void CheckWindowsLocationTree(string fixture)
    {
        var physical = Path.GetPathRoot(fixture)!;
        var external = Directory.CreateDirectory(Path.Combine(fixture, "external")).FullName;
        var syncRoot = Directory.CreateDirectory(Path.Combine(fixture, "sync-root")).FullName;
        BrowserLocation[] locations =
        [
            new(physical, physical),
            new("External", external, PlatformBrowserLocations.ExternalSection),
            new("Sync", syncRoot, PlatformBrowserLocations.MountedSection)
        ];
        var window = new LazyCat.MainWindow(new RecentFilesStore(Path.Combine(fixture, "location-recents.json")),
            locationProvider: () => locations);
        try
        {
            var tree = window.FindControl<LazyCat.Controls.VirtualFolderTree>("FolderTree")!;
            var roots = tree.Items.OfType<LazyCat.FolderNode>().ToArray();
            Check(roots.Select(node => node.Name).SequenceEqual([physical, PlatformBrowserLocations.ExternalSection, PlatformBrowserLocations.MountedSection]),
                "Windows tree orders internal disks, external drives and mounted or synchronized locations");
            var provider = roots[2].Children.Single();
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var sync = typeof(LazyCat.MainWindow).GetMethod("SynchronizeFolderTree", flags)!;
            var request = (int)typeof(LazyCat.MainWindow).GetField("directoryRequest", flags)!.GetValue(window)!;
            roots[2].IsExpanded = false;
            Pump((Task)sync.Invoke(window, [provider.Location, request, false])!);
            Check(ReferenceEquals(tree.SelectedItem, provider) && roots[2].IsExpanded && !roots[0].IsExpanded,
                "Opening a registered folder selects its direct tree entry without expanding its physical drive");
            var update = typeof(LazyCat.MainWindow).GetMethod("UpdateLocationRoots", flags)!;
            update.Invoke(window, [locations]);
            Check(ReferenceEquals(tree.Items.OfType<LazyCat.FolderNode>().Last().Children.Single(), provider),
                "A location refresh reuses existing folder nodes and their navigation state");
            update.Invoke(window, [locations[..2]]);
            Check(tree.Items.OfType<LazyCat.FolderNode>().All(node => node.Name != PlatformBrowserLocations.MountedSection),
                "The mounted-locations group disappears when its last registration is removed");
        }
        finally { window.Close(); }
    }

    private sealed class PriorityExtractionTool : IArchiveExtractionTool
    {
        public bool Available = true, FailExtraction;
        public int Extractions;
        public string Name => "controlled";
        public Task<bool> CanExtractAsync(string archive, CancellationToken token) => Task.FromResult(Available);
        public Task ExtractAsync(string archive, string destination, IReadOnlyList<string> entries, ExtractionConflict conflict, CancellationToken token)
        { Extractions++; return FailExtraction ? Task.FromException(new IOException("controlled partial failure")) : Task.CompletedTask; }
    }
}
