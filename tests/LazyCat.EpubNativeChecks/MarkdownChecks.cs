using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;
using SkiaSharp;

public partial class DesktopChecks
{
    private static async Task MarkdownChecks(MainWindow window)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        async Task Open(string path) =>
            await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [path])!;
        async Task WaitAsync(Func<Task<bool>> condition, string label)
        {
            for (var i = 0; i < 150; i++)
            {
                if (await condition()) return;
                await Task.Delay(40);
            }
            throw new Exception(label);
        }

        var folder = Directory.CreateDirectory(Path.Combine(Program.Root, "markdown")).FullName;
        var images = Directory.CreateDirectory(Path.Combine(folder, "assets")).FullName;
        using (var bitmap = new SKBitmap(80, 36))
        {
            bitmap.Erase(SKColors.MidnightBlue);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(images, "封面 A.png"), encoded.ToArray());
            File.WriteAllBytes(Path.Combine(Program.Root, "outside.png"), encoded.ToArray());
        }

        var path = Path.Combine(folder, "阅读示例.MD");
        var fixture = """
            # 阅读示例

            [跳到结尾](#结尾) · [官网](https://example.org/) · [脚本](javascript:alert(1))

            ![本地图片](assets/封面%20A.png)

            ![外部图片](https://example.org/remote.png)
            ![上级图片](../outside.png)

            ## 样式

            - [x] 只读任务
            - **粗体**和~~删除线~~

            | 第一列 | 第二列 |
            | --- | --- |
            | 单元格 | **表格** |

            > 这是一条引用。

            ```cs
            Console.WriteLine("<text>");
            ```

            <script>window.markdownUnsafe = true</script>

            """;
        await File.WriteAllTextAsync(path, fixture + string.Concat(Enumerable.Repeat("\n用于验证纵向连续滚动的段落。\n", 100))
            + "\n## 结尾\n\n这是一个可以从目录定位的标题。\n");
        var before = SHA256.HashData(await File.ReadAllBytesAsync(path));
        var view = window.FindControl<MarkdownReaderView>("MarkdownView")!;
        var tabs = window.FindControl<TabControl>("SidebarTabs")!;
        await Open(path);
        Program.Check(FileFormats.IsDocumentReadable(path) && view.IsVisible, "Uppercase Markdown opens in the main window");
        var web = view.GetVisualDescendants().OfType<NativeWebView>().Single();
        async Task<bool> JS(string script) => await web.InvokeReadingScript(script) == "true";
        Program.Check(await JS("document.querySelector('h1').textContent === '阅读示例' && document.querySelector('h2').id === '样式'"),
            "Markdown keeps semantic heading levels and Chinese anchors");
        Program.Check(await JS("!!document.querySelector('.table-scroll table') && !!document.querySelector('input[type=checkbox]:checked:disabled') && !!document.querySelector('del') && !!document.querySelector('blockquote') && document.querySelector('pre code').textContent.includes('<text>')"),
            "Markdown renders tables, read-only tasks, strikethrough, quotes and literal code");
        Program.Check(await JS("!window.markdownUnsafe && !document.querySelector('script') && Array.from(document.links).some(a=>a.href==='https://example.org/') && !Array.from(document.links).some(a=>a.href.startsWith('javascript:'))"),
            "Markdown escapes raw HTML and limits destinations to document anchors and web URLs");
        await WaitAsync(() => JS("document.querySelector('img[alt=本地图片]').naturalWidth === 80"), "Relative Markdown image did not render");
        Program.Check(await JS("Array.from(document.images).every(i=>new URL(i.src).origin===location.origin) && document.querySelector('img[alt=上级图片]').naturalWidth===0"),
            "Markdown loads registered relative images through the local origin only");
        var address = new Uri((await web.InvokeReadingScript("location.href"))!);
        using (var client = new HttpClient())
        {
            using var response = await client.GetAsync(address);
            Program.Check(response.IsSuccessStatusCode && response.Headers.TryGetValues("Content-Security-Policy", out var policies)
                && policies.Single().Contains("script-src 'none'"), "Markdown WebView uses the shared restricted resource server");
            using var unexpected = await client.GetAsync(new Uri(address, "assets/封面%20A.png"));
            Program.Check((int)unexpected.StatusCode == 404, "The Markdown origin serves registered resources instead of a directory");
        }
        var layout = window.FindControl<Button>("PageLayoutButton")!;
        var layoutMenu = window.FindControl<MenuItem>("PageLayoutMenu")!;
        var paper = view.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "MarkdownPaper");
        var scrollBar = view.GetVisualDescendants().OfType<ScrollBar>().Single(bar => bar.Name == "MarkdownScrollBar");
        bool FitsPaper(bool wide)
        {
            var available = view.Bounds.Size;
            var contentWidth = available.Width - 24;
            var expected = new ReadingViewportGeometry(contentWidth, available.Height)
                .Inset(16, 16).FitPaper(new(210, 297), wide, gap: 8, snap: true);
            return Math.Abs(paper.Bounds.Width - expected.Width) < 1 && Math.Abs(paper.Bounds.Height - expected.Height) < 1
                && Math.Abs(paper.Bounds.Center.X - contentWidth / 2) < 1
                && Math.Abs(paper.Bounds.Center.Y - available.Height / 2) < 1;
        }
        static bool AtReadingEdge(ScrollBar bar, Control reader) => bar.TranslatePoint(default, reader) is { } origin
            && Math.Abs(reader.Bounds.Width - origin.X - bar.Bounds.Width - 4) < 1
            && Math.Abs(origin.Y - 8) < 1 && Math.Abs(reader.Bounds.Height - origin.Y - bar.Bounds.Height - 8) < 1;
        Program.Check(await JS("document.scrollingElement.scrollHeight > innerHeight && document.scrollingElement.scrollWidth === innerWidth")
            && !window.FindControl<Border>("ReadingFooter")!.IsVisible && layout.IsEffectivelyVisible && layout.IsEnabled,
            "Markdown stays continuous with a paper size control and without a pagination footer");
        Program.Check(FitsPaper(false) && paper.BorderBrush is not null && paper.BorderThickness == new Thickness(1) && ReferenceEquals(paper.Child, web),
            "The browser is enclosed in a centered A4 boundary");
        await WaitAsync(() => Task.FromResult(scrollBar.IsEffectivelyVisible && scrollBar.Maximum > 0
            && AtReadingEdge(scrollBar, view)), "The Markdown scrollbar did not appear at the right edge");
        Program.Check(await JS("getComputedStyle(document.documentElement).scrollbarWidth === 'none'")
            && scrollBar.Bounds.Left > paper.Bounds.Right && AtReadingEdge(scrollBar, view),
            "The external scrollbar spans the reader edge independently of the paper");
        Program.Check(scrollBar.AllowAutoHide && !scrollBar.IsSet(ScrollBar.AllowAutoHideProperty)
            && scrollBar.Visibility == ScrollBarVisibility.Auto && scrollBar.GetVisualDescendants().OfType<Track>().Any(),
            "The external scrollbar uses the global template and automatic mode");
        scrollBar.Value = scrollBar.Maximum * .75;
        scrollBar.Value = scrollBar.Maximum * .5;
        const string atHalf = "Math.abs(scrollY - (document.scrollingElement.scrollHeight - innerHeight) / 2) <= 2";
        await WaitAsync(() => JS(atHalf), "The last scrollbar input did not scroll the Markdown document");
        Program.Check(true, "The external scrollbar controls the browser and applies the latest input");
        await web.InvokeReadingScript("window.scrollTo(0, 96);true");
        await WaitAsync(() => Task.FromResult(Math.Abs(scrollBar.Value - 96) <= 1), "Browser scrolling did not update the external scrollbar");
        Program.Check(true, "Browser scrolling keeps the external thumb in sync");
        var singleWidth = paper.Bounds.Width;
        layout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitAsync(() => Task.FromResult(FitsPaper(true)), "Double-page paper boundary did not settle");
        Program.Check(paper.Bounds.Width > singleWidth && ReferenceEquals(paper.Child, web)
            && AtReadingEdge(scrollBar, view)
            && await JS("document.scrollingElement.scrollHeight > innerHeight && document.scrollingElement.scrollWidth === innerWidth"),
            "Double-page dimensions widen the browser while the scrollbar stays at the reader edge");
        layoutMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitAsync(() => Task.FromResult(FitsPaper(false)), "Single-page paper boundary did not settle");
        Program.Check(ReferenceEquals(paper.Child, web) && layoutMenu.Header as string == "纸面尺寸：双页",
            "The shared View menu can restore single-page dimensions without reopening the Markdown document");

        await web.InvokeReadingScript("Array.from(document.links).find(a=>a.textContent==='跳到结尾').click();true");
        await WaitAsync(() => JS("scrollY > 300 && document.getElementById('结尾').getBoundingClientRect().top < innerHeight"), "In-document link did not scroll to the heading");
        Program.Check(true, "An inline anchor scrolls within the same Markdown page");
        await web.InvokeReadingScript("window.scrollTo(0,0);true");
        tabs.SelectedIndex = 1;
        var tree = window.FindControl<TreeView>("DocumentContentsTree")!;
        var outline = (IReadOnlyList<MainWindow.DocumentContentsItem>)tree.ItemsSource!;
        Program.Check(outline.Count == 1 && outline[0].Children.Select(item => item.Title).SequenceEqual(["样式", "结尾"]),
            "The existing contents panel reflects Markdown heading nesting");
        tree.SelectedItem = outline[0].Children[1];
        await WaitAsync(() => JS("scrollY > 300 && document.getElementById('结尾').getBoundingClientRect().top < innerHeight"), "Sidebar contents did not scroll to the heading");
        Program.Check(true, "Clicking the existing sidebar outline scrolls to the heading");

        window.RequestedThemeVariant = ThemeVariant.Dark;
        await WaitAsync(() => JS("document.documentElement.hasAttribute('data-dark')"), "Markdown did not switch to the app dark palette");
        Program.Check(await JS("getComputedStyle(document.querySelector('h1')).fontSize === '32px' && getComputedStyle(document.body).fontSize === '16px' && scrollY > 300"),
            "Changing the app theme retains Markdown hierarchy and scroll position");

        await web.InvokeReadingScript("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}));true");
        await WaitAsync(() => Task.FromResult(!view.IsVisible), "Escape did not leave the Markdown view");
        await WaitAsync(() => Task.FromResult(ResourceBudget.Shared.Snapshot().GetValueOrDefault("markdown-document") == 0
            && ResourceBudget.Shared.Snapshot().GetValueOrDefault("markdown-web-native-estimate") == 0), "Markdown resources were not released");
        Program.Check(!view.GetVisualDescendants().OfType<NativeWebView>().Any(), "Leaving Markdown detaches the native view and releases its resources");

        var grid = window.FindControl<FileGrid>("FileList")!;
        await WaitAsync(() => Task.FromResult(grid.IsVisible && grid.SelectedEntries.Count == 1
            && grid.SelectedEntry?.Location.Matches(ContentLocation.Local(path)) == true), "Returning to browsing did not select the original Markdown file");
        await (Task)typeof(MainWindow).GetMethod("OpenSelectedEntry", flags)!.Invoke(window, null)!;
        Program.Check(view.IsVisible, "Markdown opens from the normal file-grid selection command");
        var shortDocument = Path.Combine(folder, "短文档.md");
        await File.WriteAllTextAsync(shortDocument, "# 一行标题");
        await Open(shortDocument);
        Program.Check(view.IsVisible && !scrollBar.IsVisible && scrollBar.Maximum == 0,
            "A short Markdown document hides and resets the external scrollbar");
        var other = Path.Combine(folder, "普通文本.txt");
        await File.WriteAllTextAsync(other, "切回普通文本。");
        await Open(other);
        var textReader = window.FindControl<TextReaderView>("TextView")!;
        var textScrollBar = textReader.GetVisualDescendants().OfType<ScrollBar>().Single();
        Program.Check(!view.IsVisible && window.FindControl<TextReaderView>("TextView")!.IsVisible
            && window.FindControl<Button>("PageLayoutButton")!.IsVisible
            && tree.ItemsSource is null, "Switching to TXT restores its controls and clears the Markdown outline");
        await WaitAsync(() => Task.FromResult(AtReadingEdge(textScrollBar, textReader)),
            $"TXT scrollbar placement did not settle (reader {textReader.Bounds}, scrollbar {textScrollBar.Bounds})");
        Program.Check(textScrollBar.GetType() == scrollBar.GetType() && textScrollBar.Width == scrollBar.Width
            && textScrollBar.AllowAutoHide == scrollBar.AllowAutoHide && AtReadingEdge(textScrollBar, textReader),
            "TXT and Markdown share the scrollbar theme and reader-edge placement");
        var after = SHA256.HashData(await File.ReadAllBytesAsync(path));
        Program.Check(before.SequenceEqual(after), "Reading does not change the Markdown source");
    }
}
