using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckNativeExtractionAsk(string fixture, string name)
    {
        var archive = Path.Combine(fixture, "native-ask.zip");
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
        { using var writer = new StreamWriter(zip.CreateEntry("same.txt").Open()); writer.Write("new-data"); }
        var destination = Directory.CreateDirectory(Path.Combine(fixture, "output")).FullName;
        var file = Path.Combine(destination, "same.txt");
        File.WriteAllText(file, "old-data");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-1));
        var hash = SHA256.HashData(File.ReadAllBytes(archive));
        var tool = name == "winrar" ? new InstalledArchiveTool(@"C:\Program Files\WinRAR\WinRAR.exe", true)
            : new InstalledArchiveTool(@"C:\Program Files\7-Zip\7z.exe");
        var selection = new[] { new ContentItem(new ContentLocation(archive, "same.txt"), "same.txt", false, 8) };
        try { Pump(ZipExtraction.ExtractAsync(tool, ZipContentSource.Root(archive), selection, destination, ExtractionConflict.Ask, CancellationToken.None), 300000); }
        catch (OperationCanceledException) { Console.WriteLine("Native tool cancellation was propagated without LazyCat options."); }
        Check(File.ReadAllText(file) == "old-data", tool.Name + ": native Skip/Cancel preserves the existing file");
        Check(SHA256.HashData(File.ReadAllBytes(archive)).SequenceEqual(hash), tool.Name + ": native interaction leaves the source archive unchanged");
    }
    private sealed class RecordingExtractionTool : IArchiveExtractionTool
    {
        public string Name => "Fixture tool";
        public int Calls;
        public Task<bool>? Availability;
        public Task<bool> CanExtractAsync(string archive, CancellationToken token) => Availability ?? Task.FromResult(true);
        public Task ExtractAsync(string archive, string destination, IReadOnlyList<string> entries,
            ExtractionConflict conflict, CancellationToken token)
        {
            Calls++;
            foreach (var member in entries)
            {
                var output = Path.Combine(destination, member.Replace('/', Path.DirectorySeparatorChar));
                if (member.EndsWith('/')) Directory.CreateDirectory(output);
                else { Directory.CreateDirectory(Path.GetDirectoryName(output)!); File.WriteAllText(output, "fixture"); }
            }
            return Task.CompletedTask;
        }
    }

    private static void CheckZipExtraction(string fixture)
    {
        var archive = Path.Combine(fixture, "所选内容 空格.cbz");
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
        {
            void Add(string name, string text)
            { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(text); }
            zip.CreateEntry("第一章/");
            Add("第一章/keep.txt", "new data");
            Add("第一章/sub/child.bin", "child data");
            Add("第一章/.hidden", "hidden descendant");
            Add("selected [x] '100%'.txt", "literal special name");
            Add("unselected.txt", "must not extract");
            Add("keep.txt", "root-only");
            Add("000-order-padding.txt", "unselected reading fixture");
            Add("elsewhere/keep.txt", "must not extract matching basename");
            zip.CreateEntry("empty/");
            using var pixels = new SkiaSharp.SKBitmap(20, 30);
            using var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            foreach (var name in new[] { "deep/a/page1.png", "deep/a/page2.png" })
            { using var output = zip.CreateEntry(name).Open(); data.SaveTo(output); }
        }
        var source = ZipContentSource.Root(archive);
        ContentItem Item(string member, bool directory = false) => new(new ContentLocation(archive, member), member, directory, null);
        var selection = new[] { Item("第一章", true), Item("selected [x] '100%'.txt"), Item("empty", true) };
        var beforeHash = SHA256.HashData(File.ReadAllBytes(archive));
        using (var zip = ZipFile.OpenRead(archive))
        {
            var root = Path.GetPathRoot(Path.GetFullPath(fixture))!;
            var rootPlan = ZipExtraction.Plan(zip, source, selection, root, false);
            Check(rootPlan.Contains("第一章/sub/child.bin") && rootPlan.Contains("empty/")
                && !rootPlan.Contains("unselected.txt"),
                "Drive-root destinations accept selected files and folders without writing to the drive root");
            var directoryPlan = ZipExtraction.Plan(zip, source, selection, fixture + Path.DirectorySeparatorChar, false);
            Check(rootPlan.SequenceEqual(directoryPlan), "Root and ordinary trailing-separator destinations produce the same exact selection");
            var rootArchive = Path.Combine(root, "keep.txt.zip");
            // A ZIP source name is required by the planner; use an in-memory entry matching that source.
            using var memory = new MemoryStream();
            using (var self = new ZipArchive(memory, ZipArchiveMode.Create, true)) self.CreateEntry("keep.txt.zip");
            memory.Position = 0;
            using var selfZip = new ZipArchive(memory, ZipArchiveMode.Read);
            try
            {
                ZipExtraction.Plan(selfZip, ZipContentSource.Root(rootArchive),
                    new[] { new ContentItem(new ContentLocation(rootArchive, "keep.txt.zip"), "keep.txt.zip", false, null) }, root, false);
                throw new Exception("Root extraction accepted overwriting its source archive");
            }
            catch (IOException) { Check(true, "Drive-root destinations still reject overwriting the source archive"); }
        }
        var recording = new RecordingExtractionTool();
        var tools = new List<IArchiveExtractionTool>();
        var installed = InstalledArchiveTool.Find();
        if (installed is not null) tools.Add(installed);
        if (OperatingSystem.IsWindows() && File.Exists(@"C:\Program Files\WinRAR\WinRAR.exe"))
            tools.Add(new InstalledArchiveTool(@"C:\Program Files\WinRAR\WinRAR.exe", true));
        if (installed is not null) Check(true, "Installed compatible archive tool is detected without bundling an extractor");
        else Console.WriteLine("SKIP: no compatible extraction tool installed; testing read-only UI and validation only.");
        foreach (var tool in tools.OfType<InstalledArchiveTool>().DistinctBy(tool => tool.Name))
        {
            if (!tool.CanAskNatively)
            {
                try { tool.CreateCommand(archive, fixture, Path.Combine(fixture, "selection.txt"), ExtractionConflict.Ask); throw new Exception("Unverified native tool was accepted"); }
                catch (NotSupportedException) { Check(true, tool.Name + ": unverified native prompting is disabled instead of silently overwriting"); }
                continue;
            }
            var command = tool.CreateCommand(archive, fixture, Path.Combine(fixture, "selection.txt"), ExtractionConflict.Ask);
            Check(!command.ArgumentList.Any(arg => arg is "-y" or "-aoa" or "-aos" or "-aou" or "-o+" or "-o-" or "-or" or "-inul")
                && (tool.IsWinRar || Path.GetFileName(command.FileName) == "7zG.exe"),
                $"{tool.Name}: user extraction delegates collision choices to the native GUI without automatic overwrite switches");
            if (tool.IsWinRar)
                Check(command.ArgumentList.Contains("-o") && command.ArgumentList.Contains("-scfl")
                    && !command.ArgumentList.Contains("-tzip") && !command.Environment.ContainsKey("RAR")
                    && !command.RedirectStandardInput && !command.RedirectStandardOutput,
                    "WinRAR: dedicated native arguments explicitly ask about conflicts and isolate inherited defaults");
        }
        foreach (var tool in tools.DistinctBy(tool => tool.Name))
        foreach (var policy in Enum.GetValues<ExtractionConflict>().Where(policy => policy != ExtractionConflict.Ask))
        {
            var target = Path.Combine(fixture, tool.Name + "-" + policy);
            Directory.CreateDirectory(Path.Combine(target, "第一章"));
            var conflictFile = Path.Combine(target, "第一章", "keep.txt");
            File.WriteAllText(conflictFile, "old data");
            Pump(ZipExtraction.ExtractAsync(tool, source, selection, target, policy, CancellationToken.None), 30000);
            Check(File.ReadAllText(Path.Combine(target, "第一章", "sub", "child.bin")) == "child data"
                && File.ReadAllText(Path.Combine(target, "第一章", ".hidden")) == "hidden descendant"
                && Directory.Exists(Path.Combine(target, "empty")),
                $"{tool.Name}/{policy}: selected folders retain their structure, hidden children and empty directories");
            Check(File.ReadAllText(Path.Combine(target, "selected [x] '100%'.txt")) == "literal special name"
                && !File.Exists(Path.Combine(target, "unselected.txt")) && !Directory.Exists(Path.Combine(target, "elsewhere")),
                $"{tool.Name}/{policy}: literal Unicode/special names extract without unselected entries");
            if (policy == ExtractionConflict.Skip)
                Check(File.ReadAllText(conflictFile) == "old data", $"{tool.Name}: Skip preserves the existing file");
            else if (policy == ExtractionConflict.Replace)
                Check(File.ReadAllText(conflictFile) == "new data", $"{tool.Name}: Replace writes the selected content");
            else
                Check(File.ReadAllText(conflictFile) == "old data"
                    && Directory.GetFiles(Path.Combine(target, "第一章")).Any(file => File.ReadAllText(file) == "new data"),
                    $"{tool.Name}: KeepBoth preserves the old file and creates a distinct new copy");
        }
        Check(SHA256.HashData(File.ReadAllBytes(archive)).SequenceEqual(beforeHash), "All extraction policies leave the source archive byte-for-byte unchanged");
        foreach (var tool in tools.DistinctBy(tool => tool.Name))
        {
            var target = Path.Combine(fixture, tool.Name + "-single-root-file");
            Pump(ZipExtraction.ExtractAsync(tool, source, new[] { Item("keep.txt") }, target, ExtractionConflict.Skip, CancellationToken.None), 30000);
            Check(File.ReadAllText(Path.Combine(target, "keep.txt")) == "root-only"
                && Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length == 1,
                $"{tool.Name}: a single root filename does not also extract matching basenames in other folders");
        }
        var targetNew = Path.Combine(fixture, "new target");
        Pump(ZipExtraction.ExtractAsync(recording, new ContentLocation(archive, "第一章/sub"), new[] { Item("第一章/sub/child.bin") }, targetNew,
            ExtractionConflict.Skip, CancellationToken.None));
        Check(recording.Calls == 1 && Directory.Exists(targetNew), "A new destination folder can be created for a valid selection");
        void Reject(ContentLocation location, ContentItem[] selected, string destination, string description)
        {
            var prior = recording.Calls;
            try
            {
                Pump(ZipExtraction.ExtractAsync(recording, location, selected, destination, ExtractionConflict.Replace, CancellationToken.None));
                throw new Exception("Invalid extraction was accepted: " + description);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
            { Check(recording.Calls == prior, description); }
        }
        Reject(source, [], Path.Combine(fixture, "empty-selection"), "Empty selections never fall back to extracting the whole archive");
        Reject(source, new[] { Item("missing.txt") }, Path.Combine(fixture, "missing"), "Stale selection fails before launching the tool");
        Reject(source, new[] { Item("../escape") }, fixture, "Selections outside the current virtual folder are rejected");
        var unsafeZip = Path.Combine(fixture, "unsafe.zip");
        using (var zip = new ZipArchive(File.Create(unsafeZip), ZipArchiveMode.Create))
        {
            zip.CreateEntry("folder/../../escape.txt");
            var link = zip.CreateEntry("link"); link.ExternalAttributes = unchecked((int)0xa1ff0000);
            zip.CreateEntry("unsafe.zip");
        }
        var unsafeSource = ZipContentSource.Root(unsafeZip);
        ContentItem UnsafeItem(string name, bool directory = false) => new(new ContentLocation(unsafeZip, name), name, directory, null);
        Reject(unsafeSource, new[] { UnsafeItem("folder", true) }, fixture, "Path traversal inside selected descendants is rejected before launch");
        Reject(unsafeSource, new[] { UnsafeItem("link") }, fixture, "Selected symbolic links are rejected before launch");
        Reject(unsafeSource, new[] { UnsafeItem("unsafe.zip") }, fixture, "Extraction cannot overwrite its source archive");
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel();
            var calls = recording.Calls;
            try { Pump(ZipExtraction.ExtractAsync(recording, source, selection, fixture, ExtractionConflict.Skip, cancel.Token)); }
            catch (OperationCanceledException) { }
            Check(recording.Calls == calls, "Cancelled extraction does not launch a tool");
        }
        CheckExtractionMenu(fixture, archive, recording, available: false);
        CheckExtractionMenu(fixture, archive, recording, available: true);
    }

    private sealed class ExtractionPickerWindow(string fixture, string id, Func<IArchiveExtractionTool?>? provider = null)
        : MainWindow(new RecentFilesStore(Path.Combine(fixture, id + "-recent.json")),
            new SortSettingsStore(Path.Combine(fixture, id + "-sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, id + "-thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(fixture, id + "-theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, id + "-playback.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(fixture, id + "-window.json")),
            extractionToolProvider: provider)
    {
        public string? ExtractionFolder { get; set; }
        public string? LastPickerTitle { get; private set; }
        protected override Task<string?> ChooseExtractionLocationAsync(string title)
        {
            LastPickerTitle = title;
            return Task.FromResult(ExtractionFolder);
        }
    }

    private static MenuItem[] ExtractionDestinations(MenuItem menu) =>
        menu.Items.OfType<MenuItem>().Where(item => item.Header is TextBlock).ToArray();

    private static void CheckExtractionMenu(string fixture, string archive, IArchiveExtractionTool tool, bool available)
    {
        var id = available ? "tool-present" : "tool-absent";
        IArchiveExtractionTool visibleTool = tool;
        var window = new ExtractionPickerWindow(fixture, id, () => available ? visibleTool : null)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null, new[] { typeof(string), typeof(string) }, null)!;
            var openLocation = typeof(MainWindow).GetMethod("OpenDirectory", flags, null,
                new[] { typeof(ContentLocation), typeof(ContentLocation), typeof(bool), typeof(int?), typeof(bool), typeof(bool) }, null)!;
            var menuMethod = typeof(MainWindow).GetMethod("CreateExtractionMenu", flags)!;
            var grid = window.FindControl<FileGrid>("FileList")!;
            Pump((Task)open.Invoke(window, new object?[] { fixture, null })!);
            Layout(window, 1100, 800);
            FileEntry[] Entries() => ((List<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!).ToArray();
            var physical = Entries().Single(entry => entry.Location.FilePath == archive);
            grid.Select(physical);
            Check(!((MenuItem)menuMethod.Invoke(window, new object[] { physical })!).IsEnabled,
                $"{id}: physical archive selection does not enable whole-archive extraction");
            Pump((Task)openLocation.Invoke(window, new object?[] { ZipContentSource.Root(archive), null, false, null, false, true })!);
            Layout(window, 1100, 800);
            var selected = Entries().Where(entry => entry.Name is "第一章" or "empty").ToArray();
            grid.RestoreView(selected.Select(entry => entry.Location).ToArray(), default);
            var menu = (MenuItem)menuMethod.Invoke(window, new object[] { selected[0] })!;
            if (available) WaitUntil(() => ExtractionDestinations(menu).All(item => item.IsEnabled));
            Check(menu.IsEnabled && menu.Items.OfType<MenuItem>().Single(item => item.Header as string == "永久删除").IsEnabled
                && ExtractionDestinations(menu).All(item => item.IsEnabled == available),
                $"{id}: selected archive members enable extraction only when a compatible tool is installed");
            Check(menu.Header as string == "提取" && ExtractionDestinations(menu).Select(item => ((TextBlock)item.Header!).Text)
                .SequenceEqual(new[] { "解压到...", "解压到（所选内容 空格）" }),
                $"{id}: extraction uses the requested labels and the actual archive basename");
            var host = window.FindControl<Grid>("ReaderArea")!;
            var showContext = typeof(MainWindow).GetMethod("ShowFileContextMenu", flags)!;
            var availability = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            visibleTool = new RecordingExtractionTool { Availability = availability.Task };
            showContext.Invoke(window, [host, selected[0]]);
            var visibleMenu = host.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Header as string == "提取");
            bool HasExtraction() => ExtractionDestinations(visibleMenu).All(item => item.IsEnabled);
            Check(!HasExtraction(), $"{id}: pending or unavailable extraction keeps both destinations disabled");
            availability.SetResult(true);
            visibleTool = tool;
            if (available) WaitUntil(HasExtraction);
            Check(HasExtraction() == available, $"{id}: a successful probe enables both destinations in the same open menu");
            host.ContextMenu!.Close();
            if (available)
            {
                Check(typeof(MainWindow).GetMethod("ChooseExtractionAsync", flags) is null,
                    "LazyCat no longer presents an extraction options or conflict-policy dialog");
                showContext.Invoke(window, [host, selected[0]]);
                Layout(window, 1100, 800);
                using var preview = new RenderTargetBitmap(new PixelSize(1100, 800));
                preview.Render((Control)window.Content!);
                preview.Save(Path.Combine(fixture, "extraction-menu-preview.png"));
                host.ContextMenu!.Close();
            }
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, new object[] { archive })!);
            WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is not null);
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
            session.Select(new ContentLocation(archive, "deep/a/page1.png"));
            session.DoublePage = true;
            typeof(MainWindow).GetMethod("ShowPage", flags)!.Invoke(window, null);
            WaitUntil(() => window.FindControl<Image>("SecondPageImage")!.Source is not null);
            Layout(window, 1100, 800);
            var image = window.FindControl<Image>("SecondPageImage")!;
            var reader = window.FindControl<Grid>("ReaderArea")!;
            var origin = image.TranslatePoint(default, reader)!.Value;
            var point = new Point(origin.X + image.Bounds.Width / 2, origin.Y + image.Bounds.Height / 2);
            var readingTarget = (FileEntry)typeof(MainWindow).GetMethod("ReadingOperationTarget", flags)!.Invoke(window, new object?[] { point })!;
            var readingSelection = (ContentItem[])typeof(MainWindow).GetMethod("ArchiveMemberSelection", flags)!.Invoke(window, new object[] { readingTarget })!;
            var readingMenu = (MenuItem)menuMethod.Invoke(window, new object[] { readingTarget })!;
            if (available) WaitUntil(() => ExtractionDestinations(readingMenu).All(item => item.IsEnabled));
            Check(ExtractionDestinations(readingMenu).All(item => item.IsEnabled == available)
                && readingSelection.Single().Location == session.Pages[session.SpreadEnd].Location,
                $"{id}: reading extraction targets the pressed second image, including its real nested directory");
            Check(readingTarget.Location.IsLocal && readingTarget.Location.FilePath == archive,
                $"{id}: other reading commands still operate on the physical archive");
            if (available)
            {
                var before = session.Index;
                var extract = typeof(MainWindow).GetMethod("ExtractSelectionAsync", flags)!;
                var besideArchive = Path.Combine(fixture, "所选内容 空格");
                Pump((Task)extract.Invoke(window, [readingTarget, true])!);
                Check(window.LastPickerTitle == "选择“所选内容 空格”文件夹的保存位置" && !Directory.Exists(besideArchive),
                    "Cancelling named-folder extraction creates no folder beside the source");
                window.ExtractionFolder = Directory.CreateDirectory(Path.Combine(fixture, "picked-parent")).FullName;
                Pump((Task)extract.Invoke(window, [readingTarget, true])!);
                var targetFolder = Path.Combine(window.ExtractionFolder, "所选内容 空格");
                Check(File.Exists(Path.Combine(targetFolder, "deep", "a", "page2.png"))
                    && !File.Exists(Path.Combine(targetFolder, "deep", "a", "page1.png"))
                    && !Directory.Exists(besideArchive)
                    && !window.OwnedWindows.Any() && session.Index == before && window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                    "Named-folder extraction uses the picked parent and retains the pressed page and reading state");
                window.ExtractionFolder = Directory.CreateDirectory(Path.Combine(fixture, "picked-directly")).FullName;
                Pump((Task)extract.Invoke(window, [readingTarget, false])!);
                Check(window.LastPickerTitle == "解压到..." && File.Exists(Path.Combine(window.ExtractionFolder, "deep", "a", "page2.png")),
                    "Direct extraction writes to the chosen directory");
            }
        }
        finally { window.Close(); }
    }
}
