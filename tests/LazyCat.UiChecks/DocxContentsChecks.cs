using System.Reflection;
using System.Security.Cryptography;
using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckDocxContents(string fixture, string source)
    {
        var hash = SHA256.HashData(File.ReadAllBytes(source));
        var availability = FileAvailability.Read(source);
        Check(availability.Managed && availability.CanPreview && availability.Residence == FileResidence.Local,
            "The downloaded source keeps its confirmed sync-root identity and local availability");
        for (var i = 0; i < 5; i++) Check(FileAvailability.Read(source) == availability,
            "Repeated metadata probes preserve the downloaded cloud badge: " + i);
        var local = Path.Combine(fixture, "local.docx"); File.Copy(source, local, true);
        Check(!FileAvailability.Read(local).Managed, "An ordinary local copy is not mistaken for a managed cloud item");
        foreach (var path in new[] { source, local })
        {
            var task = new PlatformSystemIconProvider().ReadAsync(new(ContentLocation.Local(path), Path.GetFileName(path), false, null), default);
            Pump(task); using var icon = task.Result;
            Check(icon is not null, "Office gets a native system icon: " + Path.GetFileName(path));
            var output = Path.Combine(fixture, path == source ? "cloud-office-icon.png" : "local-office-icon.png");
            icon!.Save(output);
            using var pixels = SkiaSharp.SKBitmap.Decode(output);
            var visible = pixels.Pixels.Count(pixel => pixel.Alpha > 0);
            Console.WriteLine($"ICON {Path.GetFileName(path)}: {pixels.Width}x{pixels.Height}, visible pixels={visible}");
            Check(visible > 100, "An Office icon contains actual artwork rather than an invisible bitmap");
        }
        var entries = new[] { source, local }.Select(path => new FileEntry(new(ContentLocation.Local(path), Path.GetFileName(path), false, null))).ToArray();
        using (var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource()))))
        {
            loader.SetVisible(entries); WaitUntil(() => !loader.HasPending, 30000);
            Check(entries.All(entry => entry.HasSystemIcon && !entry.HasThumbnail), "Office grid entries display their native icons through the actual preview loader");
            for (var i = 0; i < 3; i++) { loader.MaintainResources(); Pump(System.Threading.Tasks.Task.Delay(250)); }
            Check(entries.All(entry => entry.HasSystemIcon) && entries[0].LocallyAvailable && !entries[1].ShowAvailabilityBadge,
                "Availability refresh preserves Office icons and only shows a check for the confirmed cloud source");
            var grid = new LazyCat.Controls.FileGrid();
            var iconsWindow = new Window { Width = 600, Height = 300, Content = grid };
            try
            {
                iconsWindow.Show(); grid.SetEntries(entries); Pump(grid.LayoutCompletion); Pump(System.Threading.Tasks.Task.Delay(100));
                using var shot = new RenderTargetBitmap(PixelSize.FromSize(iconsWindow.ClientSize, 1));
                shot.Render(grid); shot.Save(Path.Combine(fixture, "office-icons-and-cloud-badge.png"));
            }
            finally { iconsWindow.Close(); grid.SetEntries([]); }
            loader.SetVisible([]); loader.SetVisible(entries); WaitUntil(() => !loader.HasPending, 30000);
            Check(entries.All(entry => entry.HasSystemIcon), "Office icons reload after leaving and returning to the viewport");
        }
        foreach (var entry in entries) entry.Dispose();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumb.json")), locationProvider: () => []) { Width = 1200, Height = 850 };
        window.Show();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Get(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        void Loaded() => WaitUntil(() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
            && Get("displayedPageNumbers") is ValueTuple<int,int,int,int> shown && shown.Item1 == ((ReadingSession)Get("reading")!).Index, 30000);
        try
        {
            Pump((Task)Call("OpenFilePath", source)!, 60000); Loaded();
            var tabs = window.FindControl<TabControl>("SidebarTabs")!; tabs.SelectedIndex = 1;
            Pump((Task)Call("EnsureDocumentContentsAsync")!, 30000);
            var tree = window.FindControl<TreeView>("DocumentContentsTree")!;
            var roots = (IReadOnlyList<MainWindow.DocumentContentsItem>)tree.ItemsSource!;
            IEnumerable<(MainWindow.DocumentContentsItem Item, int Depth)> Flatten(IEnumerable<MainWindow.DocumentContentsItem> items, int depth = 0)
            { foreach (var item in items) { yield return (item, depth); foreach(var child in Flatten(item.Children, depth + 1)) yield return child; } }
            var flat = Flatten(roots).ToArray();
            Console.WriteLine("DOCX OUTLINE: " + string.Join("; ", flat.Select(row => $"{row.Depth}:{row.Item.Title}@{row.Item.PageNumber}")));
            Check(tree.IsVisible && flat.Select(row => row.Item.Title).SequenceEqual(new[] { "第一", "第二", "第二", "第三", "第一", "第二", "第四" }),
                "DOCX outline preserves every source heading including duplicate titles");
            Check(flat.Select(row => row.Depth).SequenceEqual(new[] { 0, 1, 1, 2, 0, 1, 2 }),
                "Numeric Word styles resolve to their original heading hierarchy, including skipped levels");
            Check(flat.Select(row => row.Item.PageIndex).SequenceEqual(new int?[] { 0, 1, 2, 3, 4, 4, 4 }),
                "Heading destinations use actual converted pages rather than title matching or cached Word page numbers");
            foreach (var row in flat)
            {
                tree.SelectedItem = row.Item; Loaded();
                Check(((ReadingSession)Get("reading")!).Index == row.Item.PageIndex,
                    "Selecting a DOCX heading reaches its rendered page: " + row.Item.Title);
            }
            tree.SelectedItem = flat[0].Item; Loaded();
            Pump(System.Threading.Tasks.Task.Delay(300));
            using var screenshot = new RenderTargetBitmap(PixelSize.FromSize(window.ClientSize, 1));
            screenshot.Render((Control)window.Content!); screenshot.Save(Path.Combine(fixture, "docx-contents.png"));
            Call("ShowFolderView");
            Check(tree.ItemsSource is null && !tree.IsVisible, "Leaving DOCX clears its outline");
            var generated = Path.Combine(fixture, "inherited-headings.docx");
            using (var zip = ZipFile.Open(generated, ZipArchiveMode.Create))
            {
                void Part(string name, string xml) { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(xml); }
                Part("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>");
                Part("word/styles.xml", "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:style w:type=\"paragraph\" w:styleId=\"Child\"><w:basedOn w:val=\"Base\"/></w:style><w:style w:type=\"paragraph\" w:styleId=\"Base\"><w:pPr><w:outlineLvl w:val=\"0\"/></w:pPr></w:style></w:styles>");
                var body = "<w:p><w:pPr><w:pStyle w:val=\"Child\"/></w:pPr><w:r><w:t>Inherited heading</w:t></w:r></w:p>";
                body += "<w:p><w:pPr><w:pStyle w:val=\"Child\"/><w:outlineLvl w:val=\"9\"/></w:pPr><w:r><w:t>Explicit body text</w:t></w:r></w:p>";
                body += string.Concat(Enumerable.Repeat("<w:p><w:r><w:t>Automatic pagination body text spanning several pages.</w:t></w:r></w:p>", 100));
                body += "<w:p><w:pPr><w:pStyle w:val=\"Base\"/></w:pPr><w:r><w:t>Final heading</w:t></w:r></w:p>";
                Part("word/document.xml", "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" + body + "</w:body></w:document>");
            }
            Pump((Task)Call("OpenFilePath", generated)!, 60000); Loaded(); Pump((Task)Call("EnsureDocumentContentsAsync")!, 30000);
            var generatedRows = Flatten((IReadOnlyList<MainWindow.DocumentContentsItem>)tree.ItemsSource!).ToArray();
            Check(generatedRows.Select(row => row.Item.Title).SequenceEqual(new[] { "Inherited heading", "Final heading" }),
                "Inherited custom heading styles work and explicit body outline level suppresses a heading");
            var pages = (OfficeDocumentPages)Get("officePages")!;
            Check(generatedRows[0].Item.PageIndex == 0 && generatedRows[1].Item.PageIndex == pages.Sizes.Count - 1 && pages.Sizes.Count > 1,
                "Automatic line and page wrapping records real heading pages without relying on explicit page breaks");
        }
        finally { window.Close(); }
        Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))), "DOCX analysis and navigation leave the original unchanged");
    }
}
