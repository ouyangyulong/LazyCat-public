using LazyCat.Core;
using System.IO.Compression;

var fixture = Path.Combine(Path.GetTempPath(), "LazyCat-CoreChecks-" + Guid.NewGuid());
Directory.CreateDirectory(fixture);
try
{
    ContentSchedulingChecks.RunAsync().GetAwaiter().GetResult();
    PageTurnControllerChecks.RunAsync().GetAwaiter().GetResult();
    CoreReuseChecks.RunAsync(fixture).GetAwaiter().GetResult();
    RemainingPublicModulesChecks.Run();
    ReaderInteractionChecks.Run();
    ReadingMarkupRecoveryChecks.Run();
    var previousData = Path.Combine(fixture, "Book");
    var renamedData = Path.Combine(fixture, "LazyCat");
    Check(ProjectStorage.ResolveUserDirectory(fixture) == renamedData,
        "A new user profile uses the LazyCat data directory");
    Directory.CreateDirectory(previousData);
    Check(ProjectStorage.ResolveUserDirectory(fixture) == previousData,
        "An existing user profile keeps its previous data directory");
    Directory.CreateDirectory(renamedData);
    Check(ProjectStorage.ResolveUserDirectory(fixture) == renamedData,
        "An established LazyCat data directory takes precedence");
    var legacyWindowPath = Path.Combine(fixture, "legacy-window.json");
    File.WriteAllText(legacyWindowPath, """{"Width":980,"Height":680,"TreeWidth":312,"PropertiesWidth":274,"TreeVisible":false,"PropertiesVisible":true}""");
    var legacyWindowStore = new WindowSettingsStore(legacyWindowPath);
    var migratedWindow = legacyWindowStore.Load();
    Check(migratedWindow.TreeWidth == 312 && migratedWindow.PropertiesWidth == 274 && migratedWindow.PropertiesHeight == 320
        && !migratedWindow.TreeVisible && migratedWindow.PropertiesVisible,
        "Legacy two-sidebar settings retain visibility and width while defaulting the new bottom-card height");
    File.WriteAllText(legacyWindowPath, """{"Width":980,"Height":680,"TreeWidth":312,"PropertiesHeight":-1}""");
    Check(legacyWindowStore.Load(new WindowSettings(TreeWidth: 233)).TreeWidth == 233,
        "Invalid property-card height falls back safely instead of creating an unusable sidebar");
    Check(FileAvailability.Classify(0x80, 0, 0).CanPreview, "Ordinary local files permit covers");
    Check(FileAvailability.Read(fixture).CanPreview, "The native metadata-only query recognizes an actual local directory");
    Check(FileAvailability.Classify(0x80000, 0x9000001a, 1).Residence == FileResidence.Pinned, "Resident pinned placeholders use the solid local badge");
    Check(FileAvailability.Classify(0x100000, 0x9000001a, 1).Residence == FileResidence.Local, "Unpinned does not mean data is missing");
    Check(!FileAvailability.Classify(0x480000, 0x9000001a, 0x31).CanPreview, "Pinned intent never overrides missing data");
    Check(!FileAvailability.Classify(0, 0x9000001a, 0x11).CanPreview, "Unvalidated cloud content cannot generate covers");
    Check(FileAvailability.Classify(0, 0x9000001a, 1, 4) is { Syncing: true, CanPreview: true }, "An uploading local file retains cover eligibility");
    Check(!FileAvailability.Classify(0, 0x9000001a, 1, 1).Syncing, "Pending upload is not falsely reported as active transfer");
    Check(FileAvailability.Classify(0x400, 0x9000701a, 1).CanPreview, "Cloud reparse tag variants use the same provider-neutral rules");
    Check(!FileAvailability.Classify(0x400, 0x12345678, uint.MaxValue).CanPreview, "Unknown provider states do not trigger cover reads");
    Check(MacMemoryPressure.TryClassify(1, out var normal) && !normal, "Darwin normal pressure permits background recovery");
    Check(MacMemoryPressure.TryClassify(2, out var warning) && warning, "Darwin warning pressure stops speculative work");
    Check(MacMemoryPressure.TryClassify(4, out var critical) && critical, "Darwin critical pressure stops speculative work");
    Check(!MacMemoryPressure.TryClassify(0, out _) && !MacMemoryPressure.TryClassify(8, out _),
        "Unknown Darwin pressure values fall back rather than being mistaken for normal");
    if (OperatingSystem.IsMacOS())
    {
        Check(MacMemoryPressure.TryRead(out var nativePressure), "Darwin current pressure can be sampled without collecting garbage");
        var nativeBudget = new ResourceBudget(long.MaxValue / 4);
        nativeBudget.SamplePressure();
        Console.WriteLine($"MAC_PRESSURE elevated={nativePressure}; budgetPressure={nativeBudget.UnderPressure}");
    }
    var budget = new ResourceBudget(1000);
    var owner = budget.Reserve("display", 600);
    owner.Resize(650);
    Check(budget.Used == 650, "A growing resource reuses one reservation and updates its existing category");
    try { owner.Resize(1001); throw new Exception("Expected resize rejection"); }
    catch (ResourceLimitException) { Check(budget.Used == 650, "Rejected reservation growth keeps the original accounting intact"); }
    owner.Resize(600);
    Check(budget.Used == 600 && budget.Snapshot()["display"] == 600, "Resource reservations account for shared display ownership");
    try { using var denied = budget.Reserve("native", 401); throw new Exception("Expected budget rejection"); }
    catch (ResourceLimitException) { Check(budget.Used == 600, "Rejected allocation does not consume budget"); }
    owner.Dispose(); owner.Dispose();
    Check(budget.Used == 0, "Repeated resource disposal releases only once");
    try { owner.Resize(1); throw new Exception("Expected disposed lease rejection"); }
    catch (ObjectDisposedException) { Check(budget.Used == 0, "A released reservation cannot be revived by a late memory sample"); }
    using (var growing = budget.Reserve("worker", 1))
    {
        for (var i = 1; i <= 100000; i++) growing.Resize(i % 900);
        Check(budget.Snapshot()["worker"] == 100000 % 900, "Long-running memory sampling updates one reservation rather than accumulating lease objects");
    }
    budget.UpdatePressure(95, 100, 0);
    Check(budget.UnderPressure, "System memory pressure starts automatic retreat");
    budget.UpdatePressure(85, 100, 0);
    Check(budget.UnderPressure, "Pressure hysteresis avoids repeated oscillation");
    try { using var denied = budget.Reserve("prefetch", 1, true); throw new Exception("Expected background rejection"); }
    catch (ResourceLimitException) { Check(budget.Used == 0, "Pressure prevents speculative allocation without leaking reservations"); }
    using (budget.Reserve("foreground", 20)) Check(budget.Used == 20, "Necessary foreground work remains bounded but admitted under pressure");
    budget.UpdatePressure(70, 100, 0);
    Check(!budget.UnderPressure, "Background resources recover after pressure falls");
    using (budget.Reserve("prefetch", 100, true)) { }
    Parallel.For(0, 10000, _ => { using var reservation = budget.Reserve("parallel", 1); });
    Check(budget.Used == 0, "Concurrent resource accounting releases every reservation");
    var sharedOwner = new object();
    var trackedBudget = new ResourceBudget(1024);
    Parallel.For(0, 1000, _ => trackedBudget.Track(sharedOwner, "metadata", 800));
    Check(trackedBudget.Used == 800, "Concurrent tracking of one shared metadata object reserves its bytes only once");
    GC.KeepAlive(sharedOwner);
    using (var speculativeLease = budget.Reserve("speculative-resize", 100, true))
    {
        budget.UpdatePressure(95, 100, 0);
        try { speculativeLease.Resize(200); throw new Exception("Expected speculative growth rejection"); }
        catch (ResourceLimitException) { Check(budget.Used == 100, "An existing speculative reservation cannot grow through a pressure limit"); }
        speculativeLease.Resize(50);
        Check(budget.Used == 50, "Resources can shrink their reservation even while the system is under pressure");
        budget.UpdatePressure(0, 100, 0);
    }
    var memberBytes = ResourceBudget.Shared.Snapshot().GetValueOrDefault("archive-members");
    using (var budgetMember = new SegmentedMemoryStream())
    {
        budgetMember.SetLength(SegmentedMemoryStream.BlockSize + 1);
        Check(ResourceBudget.Shared.Snapshot()["archive-members"] == memberBytes + SegmentedMemoryStream.BlockSize * 2L,
            "Archive member buffers reserve actual allocated blocks before allocation");
    }
    Check(ResourceBudget.Shared.Snapshot()["archive-members"] == memberBytes, "Archive member disposal returns all block reservations");
    var tied = Enumerable.Range(0, 1001).Select(i => (Key: i % 17, Original: i)).Reverse().ToList();
    var stable = tied.OrderBy(value => value.Key).ToArray();
    CancellableStableSort.Sort(tied, (a, b) => a.Key.CompareTo(b.Key), default);
    Check(tied.SequenceEqual(stable), "Cancellable directory sort retains the original order of equal keys across odd merge sizes");
    foreach (var count in new[] { 0, 1, 2, 3, 256, 257 })
    {
        var values = Enumerable.Range(0, count).Reverse().ToList();
        CancellableStableSort.Sort(values, (a, b) => a.CompareTo(b), default);
        Check(values.SequenceEqual(Enumerable.Range(0, count)), "Cancellable stable sorting covers empty and merge-boundary counts: " + count);
    }
    var numbers = Enumerable.Range(0, 100000).Reverse().ToList();
    var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
    CancellableStableSort.Sort(numbers, (a, b) => a.CompareTo(b), default);
    var sortBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
    Check(numbers.SequenceEqual(Enumerable.Range(0, numbers.Count)) && sortBytes <= numbers.Count * sizeof(int) + 4096,
        "100,000-item sorting uses a bounded single scratch buffer without a second result list");
    Console.WriteLine($"SORT items={numbers.Count}; allocated={sortBytes} bytes");
    using (var cancelSort = new CancellationTokenSource())
    {
        var calls = 0; var unordered = Enumerable.Range(0, 100000).Reverse().ToList();
        try
        {
            CancellableStableSort.Sort(unordered, (a, b) =>
            {
                if (++calls == 300) cancelSort.Cancel();
                return a.CompareTo(b);
            }, cancelSort.Token);
            throw new Exception("Canceled directory sort completed");
        }
        catch (OperationCanceledException)
        { Check(calls is >= 300 and <= 600, "Cancellation during sorting stops comparisons promptly without becoming a sort/comparer failure"); }
    }
    var directoryItems = Enumerable.Range(0, 10000).Reverse().Select(i => new ContentItem(
        ContentLocation.Local(Path.Combine(fixture, i.ToString())), $"page{i % 1000}.png", i % 9 == 0, null)).ToList();
    var baselineStart = GC.GetAllocatedBytesForCurrentThread();
    var sortWatch = System.Diagnostics.Stopwatch.StartNew();
    var expectedItems = directoryItems.OrderByDescending(item => item.IsDirectory)
        .ThenBy(item => item.Name, Comparer<string>.Create(FileOrdering.CompareNames)).ToArray();
    var baselineBytes = GC.GetAllocatedBytesForCurrentThread() - baselineStart;
    var baselineMs = sortWatch.Elapsed.TotalMilliseconds;
    var sharedStart = GC.GetAllocatedBytesForCurrentThread(); sortWatch.Restart();
    CancellableStableSort.Sort(directoryItems, (a, b) => a.IsDirectory == b.IsDirectory
        ? FileOrdering.CompareNames(a.Name, b.Name) : a.IsDirectory ? -1 : 1, default);
    var sharedBytes = GC.GetAllocatedBytesForCurrentThread() - sharedStart;
    Console.WriteLine($"DIRECTORY-SORT items={directoryItems.Count}; previous={baselineBytes} bytes/{baselineMs:F1}ms; shared={sharedBytes} bytes/{sortWatch.Elapsed.TotalMilliseconds:F1}ms");
    Check(directoryItems.SequenceEqual(expectedItems), "Directory sort preserves folders first, platform natural naming and equal-name stability without dropping entries");
    using (var segmented = new SegmentedMemoryStream())
    {
        var expected = new byte[3 * 65536 + 19];
        new Random(319).NextBytes(expected);
        foreach (var chunk in expected.Chunk(12345)) await segmented.WriteAsync(chunk);
        segmented.Position = 0;
        var blockActual = new byte[expected.Length];
        segmented.ReadExactly(blockActual);
        Check(blockActual.SequenceEqual(expected) && segmented.ReadByte() == -1, "ZIP block storage preserves bytes across boundaries and EOF");
        segmented.Seek(65530, SeekOrigin.Begin);
        var overlap = new byte[40]; segmented.ReadExactly(overlap);
        Check(overlap.SequenceEqual(expected.Skip(65530).Take(40)), "ZIP block storage supports decoder rewinds and cross-block seeks");
        segmented.SetLength(10); segmented.Position = 65540; segmented.WriteByte(7);
        segmented.Position = 10;
        var gap = new byte[65530]; segmented.ReadExactly(gap);
        Check(gap.All(value => value == 0) && segmented.ReadByte() == 7, "ZIP block storage zeroes gaps after truncation");
        using var blockCancelled = new CancellationTokenSource(); blockCancelled.Cancel();
        try { await segmented.WriteAsync(new byte[1], blockCancelled.Token); throw new Exception("Cancelled block write ran"); }
        catch (OperationCanceledException) { Check(true, "ZIP block writes honor cancellation"); }
        segmented.Dispose();
        try { _ = segmented.Length; throw new Exception("Disposed block storage remained readable"); }
        catch (ObjectDisposedException) { Check(true, "Disposed ZIP block storage releases and rejects further access"); }
    }
    Directory.CreateDirectory(Path.Combine(fixture, "chapter"));
    foreach (var name in new[] { "10.jpg", "2.jpg", "1.jpg", "notes.docx", "cover.psd", "book.cbz", ".hidden.jpg" })
        File.WriteAllText(Path.Combine(fixture, name), "fixture");
    var location = ContentLocation.Local(fixture);
    var local = new LocalContentSource();
    var sources = new ContentSources(local);
    var items = await local.ListAsync(location, CancellationToken.None);
    Check(items[0].IsDirectory, "Folders precede files");
    Check(items.Where(item => FileFormats.CanReadInternally(item.Name)).Select(item => item.Name)
        .SequenceEqual(new[] { "1.jpg", "2.jpg", "10.jpg" }), "Natural page ordering");
    Check(!items.Any(item => item.Name.StartsWith('.')), "Hidden entries excluded");
    var sortingItems = new[]
    {
        new ContentItem(ContentLocation.Local(Path.Combine(fixture, "10.png")), "10.png", false, 10, new DateTime(2026, 1, 3)),
        new ContentItem(ContentLocation.Local(Path.Combine(fixture, "2.jpg")), "2.jpg", false, 30, new DateTime(2026, 1, 1)),
        new ContentItem(ContentLocation.Local(Path.Combine(fixture, "1.jpg")), "1.jpg", false, 20, new DateTime(2026, 1, 2)),
        new ContentItem(ContentLocation.Local(Path.Combine(fixture, "z-folder")), "z-folder", true, null)
    };
    Check(new ContentSortOptions().Apply(sortingItems).Select(item => item.Name).SequenceEqual(new[] { "z-folder", "1.jpg", "2.jpg", "10.png" }),
        "Default sorting keeps folders first and names in natural order");
    Check(new ContentSortOptions(ContentSortField.Size, true).Apply(sortingItems).Select(item => item.Name).SequenceEqual(new[] { "z-folder", "2.jpg", "1.jpg", "10.png" }),
        "Size descending preserves folders first without scanning folder sizes");
    Check(new ContentSortOptions(ContentSortField.Modified).Apply(sortingItems).Skip(1).Select(item => item.Name).SequenceEqual(new[] { "2.jpg", "1.jpg", "10.png" }),
        "Modification sorting uses timestamps rather than names");
    Check(new ContentSortOptions(ContentSortField.Type, true).Apply(sortingItems)[1].Name == "10.png",
        "Type sorting uses extensions with natural name ties");
    Check(new ContentSortOptions(ContentSortField.Name, true, true).Apply(sortingItems).Last().Name == "1.jpg",
        "Mixed folder sorting follows the selected field and direction");
    var sortSettingsPath = Path.Combine(fixture, "sort-settings.json");
    var typeGroups = ContentGrouping.Groups(sortingItems, ContentGroupField.Type);
    Check(typeGroups.Select(group => group.Title).SequenceEqual(new[] { "文件夹", "JPG 文件", "PNG 文件" })
        && typeGroups[1].Items.Select(item => item.Name).SequenceEqual(new[] { "2.jpg", "1.jpg" }),
        "Type groups retain the supplied sort order inside each group");
    var descendingGroups = ContentGrouping.Groups(sortingItems, ContentGroupField.Type, descending: true);
    Check(descendingGroups.Select(group => group.Title).SequenceEqual(typeGroups.Select(group => group.Title).Reverse())
        && descendingGroups.Single(group => group.Title == "JPG 文件").Items.Select(item => item.Name).SequenceEqual(new[] { "2.jpg", "1.jpg" }),
        "Descending groups reverse group order without reversing file order within groups");
    Check(ContentGrouping.Groups(sortingItems, ContentGroupField.None).Single().Items.Count == 4,
        "No grouping preserves the complete item sequence");
    Check(ContentGrouping.Groups(sortingItems, ContentGroupField.Name).First().Title == "0–9",
        "Name grouping combines numeric initials");
    Check(ContentGrouping.Groups(sortingItems, ContentGroupField.Size).Select(group => group.Title).SequenceEqual(new[] { "文件夹", "小于 1 MB" }),
        "Size grouping separates folders without scanning their contents");
    Check(ContentGrouping.Groups(sortingItems, ContentGroupField.Modified, new DateTime(2026, 1, 3)).Any(group => group.Title == "今天")
        && ContentGrouping.Groups(sortingItems, ContentGroupField.Modified, new DateTime(2026, 1, 3)).Any(group => group.Title == "日期未知"),
        "Date grouping has a testable day boundary and a missing-date group");
    var sortSettings = new SortSettingsStore(sortSettingsPath);
    Check(!sortSettings.LoadMixDirectories(), "Missing folder sorting preference keeps directories first");
    sortSettings.SaveMixDirectories(true);
    Check(new SortSettingsStore(sortSettingsPath).LoadMixDirectories(), "Folder sorting preference survives a new store instance");
    sortSettings.SaveMixDirectories(false);
    Check(!new SortSettingsStore(sortSettingsPath).LoadMixDirectories(), "Disabled folder mixing also persists");
    File.WriteAllText(sortSettingsPath, "broken json");
    Check(!sortSettings.LoadMixDirectories(), "Damaged folder sorting preference falls back safely");
    var folders = await local.ListAsync(location, CancellationToken.None, directoriesOnly: true);
    Check(folders.Any(item => item.Name == "chapter" && item.Location.IsLocal)
        && folders.Any(item => item.Name == "book.cbz" && !item.Location.IsLocal) && folders.All(item => item.IsDirectory),
        "Tree scan includes directories and ZIP-compatible virtual containers");
    Check((await local.FindCoverAsync(location, CancellationToken.None))?.Name == "1.jpg", "Cover uses first naturally sorted image");
    Check(await local.FindCoverAsync(folders.Single(item => item.Name == "chapter").Location, CancellationToken.None) is null, "Empty folder has no cover");
    Check(GridLayout.Columns(0) == 1 && GridLayout.Columns(800) == 3, "Responsive grid column count");
    var grouped = GridLayout.Rows(Enumerable.Range(0, 10000).ToArray(), 3);
    Check(grouped.Count == 3334 && grouped.SelectMany(row => row).SequenceEqual(Enumerable.Range(0, 10000)),
        "Large grid rows preserve order and final partial row");
    Check(GridLayout.Move(-1, 3, 10) == 0 && GridLayout.Move(8, 3, 10) == 9 && GridLayout.Move(0, -1, 10) == 0,
        "Grid keyboard navigation boundaries");
    Check(GridLayout.Move(-1, 1, 0) == -1, "Empty grid navigation");
    Check(FileFormats.Classify("COVER.PSD") == FileFamily.SystemPreview &&
        !FileFormats.CanReadInternally("COVER.PSD") && !FileFormats.CanReadInternally("drawing.dwg"),
        "Special formats use external opening");
    Check(FileFormats.Classify("book.cbz") == FileFamily.Archive &&
        FileFormats.IsZip("book.cbz") && FileFormats.IsZip("BOOK.ZIP") && !FileFormats.IsZip("book.rar"),
        "ZIP and CBZ have a dedicated archive provider while other archive formats remain external");
    var portrait = new ReadingImageSize(600, 1200);
    var landscape = new ReadingImageSize(1600, 800);
    var heightFit = ReadingZoom.Calculate(ReadingZoomMode.FitHeight, portrait, default, 800, 600);
    Check(heightFit.FirstHeight == 600 && heightFit.FirstWidth == 300, "Fit height sets the single-page height independently of available width");
    var widthFit = ReadingZoom.Calculate(ReadingZoomMode.FitWidth, portrait, default, 800, 600);
    Check(widthFit.FirstWidth == 800 && widthFit.FirstHeight == 1600, "Fit width preserves a tall page beyond the viewport for vertical scrolling");
    var windowFit = ReadingZoom.Calculate(ReadingZoomMode.FitWindow, portrait, default, 800, 600);
    Check(windowFit.FirstWidth == 300 && windowFit.FirstHeight == 600, "Fit window contains a portrait in both viewport dimensions");
    var wideHeight = ReadingZoom.Calculate(ReadingZoomMode.FitHeight, landscape, default, 800, 600);
    Check(wideHeight.FirstWidth == 1200 && wideHeight.FirstHeight == 600, "Fit height allows a wide page to extend horizontally");
    var wideWindow = ReadingZoom.Calculate(ReadingZoomMode.FitWindow, landscape, default, 800, 600);
    Check(wideWindow.FirstWidth == 800 && wideWindow.FirstHeight == 400, "Fit window limits a landscape by width");
    var mixedWidth = ReadingZoom.Calculate(ReadingZoomMode.FitWidth, portrait, landscape, 800, 600, gap: 8);
    Check(Math.Abs(mixedWidth.TotalWidth + 8 - 800) < 0.001 && mixedWidth.FirstHeight == mixedWidth.SecondHeight,
        "Double fit width fits the complete pair and gap, not each page to the full viewport");
    Check(Math.Abs(mixedWidth.SecondWidth / mixedWidth.FirstWidth - 4) < 0.001, "Mixed portrait and landscape pages retain their original relative aspect ratios");
    var mixedHeight = ReadingZoom.Calculate(ReadingZoomMode.FitHeight, portrait, landscape, 800, 600, gap: 8);
    Check(mixedHeight.FirstHeight == 600 && mixedHeight.SecondHeight == 600 && mixedHeight.TotalWidth > 800,
        "Double fit height matches displayed heights and permits horizontal overflow");
    var mixedWindow = ReadingZoom.Calculate(ReadingZoomMode.FitWindow, portrait, landscape, 800, 600, gap: 8);
    Check(mixedWindow.TotalWidth + 8 <= 800.001 && mixedWindow.Height <= 600, "Double fit window contains the whole spread");
    var actual = ReadingZoom.Calculate(ReadingZoomMode.ActualSize, portrait, landscape, 800, 600);
    Check(actual.FirstWidth == 600 && actual.SecondWidth == 1600 && actual.FirstHeight != actual.SecondHeight,
        "Actual size retains each page's original pixel extent rather than forcing a shared height");
    var retina = ReadingZoom.Calculate(ReadingZoomMode.ActualSize, portrait, landscape, 800, 600, 2);
    Check(retina.FirstWidth == 300 && retina.SecondHeight == 400, "Actual size maps source pixels to physical pixels on a high-DPI display");
    var magnified = ReadingZoom.Calculate(ReadingZoomMode.Custom, portrait, landscape, 800, 600, 2, factor: 16);
    Check(magnified.FirstWidth == 4800 && magnified.SecondHeight == 6400,
        "Custom 1600 percent maps both pages from source pixels through the physical display scale");
    var reduced = ReadingZoom.Calculate(ReadingZoomMode.Custom, portrait, default, 800, 600, factor: 0.5);
    Check(reduced.FirstWidth == 300 && reduced.FirstHeight == 600, "Custom 50 percent uses half the original pixel dimensions");
    Check(ReadingZoom.Calculate(ReadingZoomMode.FitWidth, default, default, 800, 600) == default, "Empty reading frames expose no fabricated image dimensions");
    var partnerOnly = ReadingZoom.Calculate(ReadingZoomMode.FitWidth, default, landscape, 800, 600);
    Check(partnerOnly.FirstWidth == 0 && partnerOnly.SecondWidth == 800, "An unreadable local partner does not prevent fitting the readable page");
    Check(ReadingZoom.Calculate(ReadingZoomMode.FitWindow, portrait, default, 0, 0).Height > 0,
        "Transitional zero viewports produce finite positive fitted sizes");
    var reading = new ReadingSession();
    reading.Open(location, items);
    Check(reading.Current?.Name == "1.jpg", "Start at first page without a bookmark");
    Check(!reading.MoveTo(-1) && reading.Index == 0, "First page boundary");
    Check(reading.MoveTo(100) && reading.Current?.Name == "10.jpg", "Last page boundary");
    Check(!reading.MoveTo(100), "Boundary does not reload same page");
    Check(reading.Select(items.Single(item => item.Name == "2.jpg").Location), "Selecting a page");
    Check(reading.CapturePosition()?.PageIndex == 1, "Bookmark captures explicit current position");
    reading.Open(location, items);
    Check(reading.Index == 0, "Reopening does not silently resume progress");
    reading.Open(location, Array.Empty<ContentItem>());
    Check(reading.Current is null && reading.Index == -1 && !reading.MoveTo(0), "Empty reading session");
    var spreads = new ReadingSession();
    var spreadPages = Enumerable.Range(1, 5).Select(i => new ContentItem(ContentLocation.Local(Path.Combine(fixture, $"spread{i}.jpg")), $"spread{i}.jpg", false, null)).ToArray();
    spreads.Open(location, spreadPages);
    Check(!spreads.DoublePage && !spreads.RightToLeft && spreads.SpreadStart == 0 && spreads.SpreadEnd == 0,
        "Reading defaults to one page and rightward navigation");
    spreads.DoublePage = true;
    Check(spreads.SpreadStart == 0 && spreads.SpreadEnd == 1 && !spreads.CanMovePrevious && spreads.CanMoveNext,
        "First double spread contains pages one and two without an implicit cover exception");
    Check(spreads.MoveSpread(1) && spreads.Index == 2 && spreads.SpreadEnd == 3, "Double-page next advances one complete pair");
    Check(spreads.MoveSpread(1) && spreads.Index == 4 && spreads.SpreadEnd == 4 && !spreads.CanMoveNext,
        "An odd final page is a single final spread");
    Check(!spreads.MoveSpread(1) && spreads.MoveSpread(-1) && spreads.Index == 2, "Spread edges do not wrap or overlap");
    spreads.MoveTo(3);
    Check(spreads.SpreadStart == 2 && spreads.SpreadEnd == 3 && spreads.Current == spreadPages[3],
        "Jumping to the second member preserves that exact active page inside its fixed pair");
    spreads.RightToLeft = true;
    Check(spreads.Index == 3 && spreads.MoveSpread(-1) && spreads.Index == 0,
        "Logical previous and next retain content order independently of physical reading direction");
    spreads.MoveTo(3); spreads.DoublePage = false;
    Check(spreads.Index == 3 && spreads.SpreadStart == 3 && spreads.SpreadEnd == 3,
        "Returning to single-page layout retains the exact active page");
    Check(spreads.MoveSpread(1) && spreads.Index == 4, "Single-page navigation advances one page");
    spreads.DoublePage = true; spreads.Open(location, spreadPages.Take(4)); spreads.MoveTo(3);
    Check(spreads.SpreadStart == 2 && spreads.SpreadEnd == 3 && !spreads.CanMoveNext, "An even final pair disables next without a redundant overlapping spread");
    spreads.Open(location, spreadPages.Take(1));
    Check(spreads.SpreadEnd == 0 && !spreads.CanMoveNext && !spreads.CanMovePrevious, "One image works in double-page mode");
    spreads.Clear();
    Check(spreads.SpreadStart == -1 && spreads.SpreadEnd == -1 && !spreads.MoveSpread(1) && !spreads.MoveSpread(-1),
        "Empty sessions expose no spread or enabled navigation");
    Check(spreads.DoublePage && spreads.RightToLeft, "Reading preferences survive source changes for the current session");
    var mixedPages = Enumerable.Range(1, 7).Select(i => new ContentItem(
        ContentLocation.Local(Path.Combine(fixture, $"mixed{i}.jpg")), $"mixed{i}.jpg", false, null)).ToArray();
    var groupSizes = new[] { 2, 1, 1, 1, 2 }; // portrait pair, landscape, lone portrait, landscape, portrait pair
    var mixedLayout = ReadingLayout.FromGroupSizes(mixedPages.Length, groupSizes);
    groupSizes[0] = 1;
    Check(mixedLayout.GroupAt(1) == new ReadingGroup(0, 2), "Resolved grouping owns its boundaries independently of caller metadata");
    Check(mixedLayout.GroupAt(-1) == ReadingGroup.Empty && mixedLayout.GroupAt(7) == ReadingGroup.Empty
        && ReadingLayout.PairedPages(0).GroupAt(0) == ReadingGroup.Empty,
        "Grouping outside the sequence exposes an empty range without clamping to another page");
    var mixedReading = new ReadingSession { DoublePage = true, RightToLeft = true };
    mixedReading.Open(location, mixedPages);
    mixedReading.MoveTo(1);
    var layoutVersion = mixedReading.SequenceVersion;
    Check(mixedReading.TrySetDoublePageLayout(mixedLayout, layoutVersion), "Resolved grouping publishes only for the sequence that requested it");
    Check(mixedReading.Current == mixedPages[1] && mixedReading.Group == new ReadingGroup(0, 2)
        && mixedReading.GetSpreadPages().SequenceEqual(mixedPages.Take(2)),
        "Publishing resolved grouping preserves the exact active content and exposes its complete group");
    var forward = new List<int> { mixedReading.Group.Start };
    while (mixedReading.MoveSpread(1)) forward.Add(mixedReading.Group.Start);
    Check(forward.SequenceEqual(new[] { 0, 2, 3, 4, 5 }) && mixedReading.GetSpreadPages().Length == 2,
        "Variable groups advance by boundaries rather than a hard-coded two-page step");
    var backward = new List<int> { mixedReading.Group.Start };
    while (mixedReading.MoveSpread(-1)) backward.Add(mixedReading.Group.Start);
    Check(backward.SequenceEqual(forward.AsEnumerable().Reverse()) && mixedReading.DoublePage && mixedReading.RightToLeft,
        "Reverse navigation visits the identical groups without changing layout or reading direction");
    mixedReading.MoveTo(6);
    Check(mixedReading.Group == new ReadingGroup(5, 2) && mixedReading.CapturePosition()?.Page == mixedPages[6].Location
        && mixedReading.CapturePosition()?.PageIndex == 6,
        "Jumping inside a resolved pair retains source identity and index rather than a simulated half-page");
    mixedReading.DoublePage = false;
    Check(mixedReading.Group == new ReadingGroup(6, 1) && mixedReading.Current == mixedPages[6],
        "Switching to single-page view retains the same content independently of grouped layout");
    mixedReading.DoublePage = true;
    mixedReading.Open(location, mixedPages.Reverse());
    Check(mixedReading.Group == new ReadingGroup(0, 2), "Reopening or reordering resets old metadata grouping even when the item count is unchanged");
    Check(!mixedReading.TrySetDoublePageLayout(mixedLayout, layoutVersion),
        "Late grouping metadata cannot replace a reordered sequence with the same number of pages");
    mixedReading.Clear();
    Check(mixedReading.GetSpreadPages().Length == 0 && mixedReading.Group == ReadingGroup.Empty,
        "Clearing a reading source drops its grouping and exposes no stale content");
    foreach (var invalid in new[] { new[] { 2, 2 }, new[] { 2, 2, 2, 2 }, new[] { 0, 2, 2, 2, 1 }, new[] { 3, 2, 2 } })
    {
        var rejected = false;
        try { ReadingLayout.FromGroupSizes(7, invalid); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "Incomplete, oversized and invalid grouping metadata is rejected before publication");
    }
    mixedReading.Open(location, mixedPages);
    Check(!mixedReading.TrySetDoublePageLayout(ReadingLayout.PairedPages(6), mixedReading.SequenceVersion)
        && mixedReading.Group == new ReadingGroup(0, 2),
        "A layout for a different sequence length cannot replace the current grouping");
    Check(local.GetParent(ContentLocation.Local(Path.Combine(fixture, "chapter"))) == location,
        "Parent directory navigation");
    Check(local.GetParent(ContentLocation.Local(Path.GetPathRoot(fixture)!)) is null, "Filesystem root boundary");
    var member = new ContentLocation(Path.Combine(fixture, "book.cbz"), "chapter/1.jpg");
    Check(!local.CanHandle(member), "Archive members cannot be treated as local files");
    try { sources.Resolve(member); throw new Exception("Unregistered archive provider unexpectedly resolved"); }
    catch (NotSupportedException) { Console.WriteLine("PASS: Unavailable providers are explicit"); }
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    try { await local.ListAsync(location, cancelled.Token); throw new Exception("Cancelled scan unexpectedly completed"); }
    catch (OperationCanceledException) { Console.WriteLine("PASS: Directory scan cancellation"); }
    using var stream = await local.OpenReadAsync(items.Single(item => item.Name == "1.jpg").Location, CancellationToken.None);
    Check(stream.CanRead, "Content source exposes a readable stream");
    var packageArea = Path.Combine(fixture, "package-checks");
    var appPath = Path.Combine(packageArea, "Sample.app");
    Directory.CreateDirectory(Path.Combine(appPath, "Contents", "Resources"));
    Directory.CreateDirectory(Path.Combine(packageArea, "ordinary"));
    File.WriteAllText(Path.Combine(appPath, "Contents", "Info.plist"),
        "<?xml version=\"1.0\"?><plist version=\"1.0\"><dict><key>CFBundlePackageType</key><string>APPL</string>" +
        "<key>CFBundleIdentifier</key><string>org.book.test-package</string><key>CFBundleName</key><string>Sample</string></dict></plist>");
    File.WriteAllText(Path.Combine(appPath, "Contents", "Resources", "secret-page.png"), "package content");
    var packageItems = await local.ListAsync(ContentLocation.Local(packageArea), CancellationToken.None);
    var appItem = packageItems.Single(item => item.Name == "Sample.app");
    if (OperatingSystem.IsMacOS())
    {
        Check(MacFileSystem.IsPackage(appPath) && appItem.IsPackage && !appItem.IsDirectory,
            "macOS recognizes an application bundle as one atomic item");
        Check(!MacFileSystem.IsPackage(Path.Combine(packageArea, "ordinary")),
            "Normal macOS directories remain browsable");
        var treeItems = await local.ListAsync(ContentLocation.Local(packageArea), CancellationToken.None, directoriesOnly: true);
        Check(treeItems.Select(item => item.Name).SequenceEqual(new[] { "ordinary" }),
            "The folder tree excludes application packages");
        foreach (var path in new[] { appPath, Path.Combine(appPath, "Contents", "Resources") })
        {
            try { await local.ListAsync(ContentLocation.Local(path), CancellationToken.None); throw new Exception("Package directory was browsed"); }
            catch (NotSupportedException) { Check(true, "Direct package and nested Contents navigation is rejected"); }
        }
        Console.WriteLine("Browsable Mac volumes: " + string.Join(", ", MacFileSystem.GetBrowsableVolumes().Select(v => v.Name + "=" + v.Path)));
        Check(MacFileSystem.GetBrowsableVolumes().All(v => v.Path == "/" || v.Path.StartsWith("/Volumes/")),
            "Mac volume locations exclude internal system mount points");
    }
    else Check(appItem.IsDirectory && !appItem.IsPackage, "Non-Mac application-named directories retain normal directory behavior");
    var packageReading = new ReadingSession();
    packageReading.Open(location, new[] { new ContentItem(ContentLocation.Local(appPath), "package.png", false, null, IsPackage: true) });
    Check(packageReading.Pages.Count == 0, "Atomic packages cannot enter an image reading sequence");
    var properties = new FilePropertySnapshot(items[0], new Dictionary<PropertyField, string>
    { [PropertyField.Name] = "sample", [PropertyField.Size] = "100 字节" });
    var fixedRows = PropertyFields.Rows(properties);
    Check(PropertyFields.All.Select(row => row.Label).SequenceEqual(new[] { "名称", "类型", "大小", "创建日期",
        "像素尺寸", "DPI", "时长", "唱片集", "唱片集 ID", "艺术家" }), "The inspector defines ten fixed property fields");
    var extraMetadata = new FilePropertySnapshot(items[0], new Dictionary<PropertyField, string>
    { [PropertyField.AlbumId] = "album-id", [PropertyField.Name] = "sample" }, Exif: [new("相机型号", "camera metadata")]);
    Check(PropertyFields.Rows(extraMetadata).Select(row => row.Field).SequenceEqual(new[] { PropertyField.Name, PropertyField.AlbumId }),
        "Album ID is displayed as a property row and EXIF is reserved for the details dialog");
    Check(fixedRows.Select(row => row.Field).SequenceEqual(new[] { PropertyField.Name, PropertyField.Size }),
        "Missing fixed properties are hidden while available values retain their display order");
    var unavailable = new FilePropertySnapshot(items[0], new Dictionary<PropertyField, string>
    { [PropertyField.Artist] = "  ", [PropertyField.Album] = "",
        [PropertyField.Size] = "0 字节" });
    Check(PropertyFields.Rows(unavailable).Single().Field == PropertyField.Size, "Empty values are hidden without hiding a valid zero-byte size");
    var historyPath = Path.Combine(fixture, "recent-files.json");
    var history = new RecentFilesStore(historyPath);
    history.Load();
    Check(history.Files.Count == 0, "A new recent-file store starts empty");
    var recentPaths = Enumerable.Range(0, 7).Select(i => Path.Combine(fixture, $"recent-{i}.png")).ToArray();
    foreach (var recentPath in recentPaths) history.Record(recentPath);
    Check(history.Files.SequenceEqual(recentPaths.Skip(2).Reverse()), "Only the five newest explicit file opens are retained");
    history.Record(recentPaths[3]);
    Check(history.Files.Count == 5 && history.Files[0] == recentPaths[3] && history.Files.Distinct(FileOrdering.PathComparer).Count() == 5,
        "Reopening a file moves its one history entry to the top");
    var loadedHistory = new RecentFilesStore(historyPath); loadedHistory.Load();
    Check(loadedHistory.Files.SequenceEqual(history.Files), "Recent files persist in order across launches");
    history.Clear(); loadedHistory.Load();
    Check(loadedHistory.Files.Count == 0, "Clearing recent files also clears persisted history");
    File.WriteAllText(historyPath, "broken JSON"); loadedHistory.Load();
    Check(loadedHistory.Files.Count == 0, "Broken recent history does not prevent startup");
    File.WriteAllText(historyPath, System.Text.Json.JsonSerializer.Serialize(new[] { "relative.png", recentPaths[0], recentPaths[0], recentPaths[1] }));
    loadedHistory.Load();
    Check(loadedHistory.Files.SequenceEqual(recentPaths.Take(2)), "Loaded history ignores relative paths and duplicates");
    reading.Clear();
    Check(reading.Source is null && reading.Current is null && reading.Pages.Count == 0 && reading.Index == -1,
        "Resetting startup browsing removes the directory and reading position");
    await CheckZipSource(fixture);
    var presented=new ReadingPresentation<ReadingPageNumbers>();
    var current=new ReadingPageNumbers(1,2,20);var replacement=new ReadingPageNumbers(3,4,20);
    var oldOwner=presented.Hold(current);var newOwner=presented.Hold(replacement);oldOwner.Dispose();
    Check(presented.Current(current)==replacement,"An old display owner cannot release a newer page presentation");
    newOwner.Dispose();Check(presented.Current(current)==current,"Completing a presentation publishes its current source state");
    using(var reset=presented.Hold(replacement)){presented.Reset();Check(presented.Current(current)==current,"Canceling a display hold restores live page state");}
    Check(current.Footer(0,null)=="页码：1–2 / 20"&&ReadingPageNumbers.Label(null)=="…"&&ReadingPageNumbers.Label(null,false)=="",
        "Footer and reference labels distinguish a spread, pending measurement and unavailable target");
    var selected=new object();var other=new object();
    Check(ReferenceEquals(ReadingBookmarkSelection.Unique(new[]{selected},_=>true),selected)
        &&ReadingBookmarkSelection.Unique(new[]{selected,other},_=>true) is null,
        "Shared bookmark selection rejects ambiguous visible anchors instead of choosing the first");
    var chrome=new ReadingPageChrome(true);
    Check(chrome.Label(5)=="— 05 —"&&chrome.Label(100)=="— 100 —"&&chrome.Label(0) is null&&chrome.Label(null) is null,
        "Shared paper numbers pad only to two digits and never invent unknown pages");
    Check(chrome.Margin(0)==24&&chrome.ContentHeight(600,0)==552&&chrome.FooterTop(600,0)==576,
        "Paper content and footer share a reserved minimum margin");
    Check(new ReadingPageChrome(false).Label(5) is null&&new ReadingPageChrome(true,true).Label(1) is null,
        "Fixed canvases and covers opt out without changing their navigation units");
    var boundedJson=Path.Combine(fixture,"bounded-output.json");File.WriteAllText(boundedJson,"{\"old\":true}");
    var refusedJson=false;
    try{LocalJsonFile.Write(boundedJson,new{value=new string('X',1024)},maximumBytes:64);}catch(InvalidDataException){refusedJson=true;}
    Check(refusedJson&&File.ReadAllText(boundedJson)=="{\"old\":true}"&&!Directory.GetFiles(fixture,"bounded-output.json.*.tmp").Any(),
        "A bounded JSON write rejects oversized temporary output without replacing the readable original");
    Console.WriteLine("All core checks passed.");
}
finally
{
    // Delete only the unique fixture created by this check.
    Directory.Delete(fixture, recursive: true);
}

static async Task CheckZipSource(string fixture)
{
    var path = Path.Combine(fixture, "中文 漫画.zip");
    using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
    {
        foreach (var name in new[] { "10.jpg", "2.jpg", "章节2/10.png", "章节2/2.png", "章节10/1.png", "notes.txt",
            "../escape.jpg", "/absolute.jpg", "C:/drive.jpg", "__MACOSX/skip.jpg", ".hidden.jpg", "nested.zip", "Case.jpg", "case.jpg" })
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(name);
        }
        archive.CreateEntry("空目录/");
    }
    var source = new ZipContentSource();
    var root = ZipContentSource.Root(path);
    var items = await source.ListAsync(root, CancellationToken.None);
    Check(items.Any(item => item.Name == "章节2" && item.IsDirectory) && items.Any(item => item.Name == "空目录" && item.IsDirectory),
        "ZIP lists implicit folders and explicit empty folders as virtual directories");
    Check(items.All(item => !item.Location.IsLocal && item.Location.FilePath == path), "ZIP members never masquerade as local paths");
    var pages = await source.ReadingItemsAsync(root, CancellationToken.None);
    Check(pages.Select(item => item.Name).Contains("章节2/2.png") && !pages.Any(item => item.Name.Contains("escape")
        || item.Name.Contains("absolute") || item.Name.Contains("drive") || item.Name.Contains("hidden") || item.Name.Contains("skip")),
        "ZIP recursive reading excludes traversal, absolute and hidden metadata paths");
    Check(pages.ToList().FindIndex(item => item.Name == "2.jpg") < pages.ToList().FindIndex(item => item.Name == "10.jpg")
        && pages.ToList().FindIndex(item => item.Name == "章节2/2.png") < pages.ToList().FindIndex(item => item.Name == "章节10/1.png"),
        "ZIP page names use natural order including chapter paths");
    var chapter = new ContentLocation(path, "章节2");
    Check((await source.FindCoverAsync(root, CancellationToken.None))?.Location == pages.First().Location,
        "ZIP cover discovery chooses the same natural first page as reading without sorting a complete reading list");
    Check((await source.FindCoverAsync(chapter, CancellationToken.None))?.Name == "2.png"
        && await source.FindCoverAsync(new(path, "空目录"), CancellationToken.None) is null,
        "ZIP covers stay within the selected chapter and empty directories have no cover");
    using (var cover = await source.OpenCoverAsync(root, CancellationToken.None))
    {
        using var reader = new StreamReader(cover!.Stream, leaveOpen: true);
        Check(cover.Item.Location == pages.First().Location && cover.Stream.CanSeek
            && await reader.ReadToEndAsync() == pages.First().Location.MemberPath,
            "A request-scoped ZIP cover returns the same natural first member and its verified seekable data");
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Check(true, "The ZIP archive handle is released even while the returned cover data is still alive");
    }
    using (var cover = await source.OpenCoverAsync(chapter, CancellationToken.None))
    {
        using var reader = new StreamReader(cover!.Stream);
        Check(cover.Item.Name == "2.png" && await reader.ReadToEndAsync() == "章节2/2.png",
            "Combined cover discovery/read stays within the requested virtual chapter");
    }
    Check(await source.OpenCoverAsync(new(path, "空目录"), CancellationToken.None) is null,
        "Combined cover discovery/read returns no stream for an empty directory");
    Check((await source.ListAsync(chapter, CancellationToken.None)).Count == 2
        && (await source.ReadingItemsAsync(chapter, CancellationToken.None)).All(item => item.Location.MemberPath!.StartsWith("章节2/", StringComparison.Ordinal)),
        "ZIP subdirectory listing and reading remain scoped to that chapter");
    Check(source.GetParent(chapter) == root && source.GetParent(root) == ContentLocation.Local(fixture),
        "ZIP navigation climbs virtual directories and then the physical containing folder");
    Check((await source.ListAsync(root, CancellationToken.None, directoriesOnly: true)).All(item => item.IsDirectory),
        "ZIP tree requests include only virtual directories");
    using (var stream = await source.OpenReadAsync(new(path, "章节2/2.png"), CancellationToken.None))
    {
        using var reader = new StreamReader(stream);
        Check(stream.CanSeek && await reader.ReadToEndAsync() == "章节2/2.png", "ZIP member streams are seekable and contain exactly the selected entry");
    }
    using (var upper = await source.OpenReadAsync(new(path, "Case.jpg"), CancellationToken.None))
    using (var lower = await source.OpenReadAsync(new(path, "case.jpg"), CancellationToken.None))
    {
        using var upperReader = new StreamReader(upper);
        using var lowerReader = new StreamReader(lower);
        Check(await upperReader.ReadToEndAsync() != await lowerReader.ReadToEndAsync(), "ZIP member identity is case-sensitive even on Windows");
    }
    var localTree = await new LocalContentSource().ListAsync(ContentLocation.Local(fixture), CancellationToken.None, directoriesOnly: true);
    Check(localTree.Any(item => item.Location == root && item.IsDirectory), "Local tree discovery exposes ZIP as an expandable virtual directory");
    using (var cancelled = new CancellationTokenSource())
    {
        cancelled.Cancel();
        try { await source.OpenReadAsync(new(path, "2.jpg"), cancelled.Token); throw new Exception("ZIP ignored cancellation"); }
        catch (OperationCanceledException) { Check(true, "ZIP member reads respect cancellation before accessing data"); }
        try { using var ignored = await source.OpenCoverAsync(root, cancelled.Token); throw new Exception("ZIP cover ignored cancellation"); }
        catch (OperationCanceledException) { Check(true, "A cancelled combined cover request does not open the archive"); }
    }
    var moved = path + ".moved";
    File.Move(path, moved);
    File.Move(moved, path);
    using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        Check(true, "ZIP listing and member streams release archive handles after use");
    var empty = Path.Combine(fixture, "empty.cbz");
    using (ZipFile.Open(empty, ZipArchiveMode.Create)) { }
    Check((await source.ReadingItemsAsync(ZipContentSource.Root(empty), CancellationToken.None)).Count == 0,
        "Empty ZIP and CBZ containers expose an empty readable sequence");
    var broken = Path.Combine(fixture, "broken.zip");
    File.WriteAllText(broken, "not a ZIP");
    try { await source.ListAsync(ZipContentSource.Root(broken), CancellationToken.None); throw new Exception("Broken ZIP accepted"); }
    catch (InvalidDataException) { Check(true, "Corrupt ZIP headers report an explicit failure"); }
    var duplicate = Path.Combine(fixture, "duplicate.zip");
    using (var archive = ZipFile.Open(duplicate, ZipArchiveMode.Create)) { archive.CreateEntry("same.jpg"); archive.CreateEntry("same.jpg"); }
    try { await source.ListAsync(ZipContentSource.Root(duplicate), CancellationToken.None); throw new Exception("Duplicate ZIP accepted"); }
    catch (InvalidDataException) { Check(true, "Ambiguous duplicate ZIP entries are rejected instead of reading the wrong image"); }
    var guarded = Path.Combine(fixture, "guarded.zip");
    using (var archive = ZipFile.Open(guarded, ZipArchiveMode.Create))
    using (var writer = new StreamWriter(archive.CreateEntry("page.jpg", CompressionLevel.NoCompression).Open())) writer.Write("CRC fixture");
    var original = File.ReadAllBytes(guarded);
    var central = Enumerable.Range(0, original.Length - 3).Single(index => BitConverter.ToUInt32(original, index) == 0x02014b50);
    var encrypted = original.ToArray();
    encrypted[6] |= 1; encrypted[central + 8] |= 1;
    File.WriteAllBytes(guarded, encrypted);
    try { using var ignored = await source.OpenReadAsync(new(guarded, "page.jpg"), CancellationToken.None); throw new Exception("Encrypted ZIP accepted"); }
    catch (ArchiveEncryptedException) { Check(true, "Locked ZIP entries request a password without marking the archive damaged"); }
    Check(ArchiveHealth.DamagedMember(guarded) is null, "Password protection does not mark an archive as damaged");
    var unsupported = original.ToArray();
    BitConverter.GetBytes((ushort)98).CopyTo(unsupported, 8);
    BitConverter.GetBytes((ushort)98).CopyTo(unsupported, central + 10);
    File.WriteAllBytes(guarded, unsupported);
    try { using var ignored = await source.OpenReadAsync(new(guarded, "page.jpg"), CancellationToken.None); throw new Exception("Unsupported compression accepted"); }
    catch (NotSupportedException) { Check(ArchiveHealth.DamagedMember(guarded) is null, "Unsupported ZIP compression is distinct from confirmed corruption"); }
    var oversized = original.ToArray();
    BitConverter.GetBytes((uint)(ZipContentSource.MaxMemberBytes + 1)).CopyTo(oversized, central + 24);
    File.WriteAllBytes(guarded, oversized);
    try { using var ignored = await source.OpenReadAsync(new(guarded, "page.jpg"), CancellationToken.None); throw new Exception("Oversized ZIP accepted"); }
    catch (NotSupportedException) { Check(true, "Oversized ZIP members are rejected before decompression allocation"); }
    Check(ArchiveHealth.DamagedMember(guarded) is null, "Resource limits do not mark an archive as damaged");
    var corrupted = original.ToArray();
    corrupted[30 + BitConverter.ToUInt16(corrupted, 26) + BitConverter.ToUInt16(corrupted, 28)] ^= 1;
    File.WriteAllBytes(guarded, corrupted);
    try { using var ignored = await source.OpenReadAsync(new(guarded, "page.jpg"), CancellationToken.None); throw new Exception("CRC error accepted"); }
    catch (InvalidDataException) { Check(true, "Stored ZIP data corruption is detected by CRC rather than silently published"); }
    try { using var ignored = await source.OpenCoverAsync(ZipContentSource.Root(guarded), CancellationToken.None); throw new Exception("Cover CRC error accepted"); }
    catch (InvalidDataException) { Check(true, "Combined cover reads retain full member CRC validation"); }
    Check(ArchiveHealth.DamagedMember(guarded) == "page.jpg", "CRC observations retain the damaged member identity");
    File.SetLastWriteTimeUtc(guarded, File.GetLastWriteTimeUtc(guarded).AddSeconds(5));
    Check(ArchiveHealth.DamagedMember(guarded) is null, "Replacing or updating an archive invalidates the prior observation");
}

static void Check(bool success, string description)
{
    if (!success) throw new Exception(description);
    Console.WriteLine("PASS: " + description);
}
