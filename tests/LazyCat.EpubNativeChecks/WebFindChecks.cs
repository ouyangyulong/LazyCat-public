using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task WebFindChecks(MainWindow window, EpubReaderView view, Func<NativeWebView> primary)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        async Task Open(string path) => await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [path])!;
        var reader = window.FindControl<Grid>("ReaderArea")!;
        var popup = (Popup)typeof(MainWindow).GetField("webFindPopup", flags)!.GetValue(window)!;
        var bar = (Border)popup.Child!;
        var row = (Grid)bar.Child!;
        var input = row.Children.OfType<TextBox>().Single();
        var total = row.Children.OfType<TextBlock>().Single();
        var next = row.Children.OfType<Button>().Single(button => button.Name == "WebFindNext");
        var previous = row.Children.OfType<Button>().Single(button => button.Name == "WebFindPrevious");
        async Task Wait(Func<bool> ready, string description)
        {
            for (var attempt = 0; attempt < 1000; attempt++)
            {
                if (ready()) return;
                await Task.Delay(40);
            }
            throw new Exception(description + " · " + total?.Text + " · " + window.FindControl<TextBlock>("StatusText")?.Text);
        }
        void Start(string query, bool menuAlreadyOpen = false)
        {
            if (!menuAlreadyOpen)
            {
                var target = typeof(MainWindow).GetMethod("ReadingOperationTarget", flags)!.Invoke(window, [null]);
                typeof(MainWindow).GetMethod("ShowFileContextMenu", flags)!.Invoke(window, [reader, target]);
            }
            var menu = reader.ContextMenu!;
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "页面内查找"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
            input.Text = query;
            Program.Check(popup.IsOpen && !popup.IsUsingOverlayLayer, "Search opens its own popup surface over the native WebView");
            Click(next);
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task CheckContextCopy(string expected)
        {
            Task<string?> ReadSelection() => (Task<string?>)typeof(MainWindow).GetMethod("ReadWebReaderSelectionAsync", flags)!.Invoke(window, [null])!;
            var before = await ReadSelection();
            Program.Check(before == expected, "Context copy captures the exact text selected before the native reader loses focus");
            var target = typeof(MainWindow).GetMethod("ReadingOperationTarget", flags)!.Invoke(window, [null]);
            typeof(MainWindow).GetMethod("ShowFileContextMenu", flags)!.Invoke(window, [reader, target]);
            var menu = reader.ContextMenu!;
            var items = menu.Items.OfType<MenuItem>().ToArray();
            var index = Array.FindIndex(items, item => Equals(item.Header, "页面内查找"));
            Program.Check(index > 0 && Equals(items[index - 1].Header, "文字识别") && Equals(items[index + 1].Header, "复制"),
                "Web reader menu orders selection, find and copy");
            await Wait(() => menu.IsOpen && items[index + 1].IsEnabled, "The web selection enables context copy");
            menu.Close();
        }
        async Task ToggleSelection(string label = "文字识别")
        {
            var target = typeof(MainWindow).GetMethod("ReadingOperationTarget", flags)!.Invoke(window, [null]);
            typeof(MainWindow).GetMethod("ShowFileContextMenu", flags)!.Invoke(window, [reader, target]);
            var menu = reader.ContextMenu!;
            await Wait(() => menu.IsOpen, "The reader context menu opens");
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
        }
        async Task CheckStandaloneSelection(NativeWebView native, string expression, string label)
        {
            await ToggleSelection();
            for (var attempt = 0; attempt < 50 && await native.InvokeReadingScript(expression) != "true"; attempt++)
                await Task.Delay(40);
            Program.Check(!popup.IsOpen && await native.InvokeReadingScript(expression) == "true",
                label + " enables text selection without a search query");
            await ToggleSelection("退出文字识别");
            for (var attempt = 0; attempt < 50 && await native.InvokeReadingScript(expression) != "false"; attempt++)
                await Task.Delay(40);
            Program.Check(await native.InvokeReadingScript(expression) == "false", label + " restores ordinary reading after selection");
        }
        async Task CloseFind()
        {
            typeof(MainWindow).GetMethod("CloseWebFind", flags)!.Invoke(window, [true]);
            await Wait(() => !popup.IsOpen, "Search closes");
        }

        var paintFailures = new List<string>();
        async Task CheckVisiblePaint(NativeWebView target, string label)
        {
            const string visibleRectangles = """
                JSON.stringify((()=>{
                  const rects=[];
                  let painted=0;
                  const visit=(w,x,y,clip)=>{
                    const r=w.__lazycatFind?.range();
                    painted+=w.document.querySelectorAll('[data-lazycat-find-ink] span').length;
                    if(r){
                      const ink=w.getComputedStyle(r.startContainer.parentElement).color.match(/\d+/g).slice(0,3).map(Number);
                      for(const rect of r.getClientRects()){
                        const a=[Math.max(clip[0],x+rect.left),Math.max(clip[1],y+rect.top),
                          Math.min(clip[2],x+rect.right),Math.min(clip[3],y+rect.bottom)];
                        if(a[0]<a[2]&&a[1]<a[3])rects.push({box:a,ink});
                      }
                    }
                    for(const frame of w.document.querySelectorAll('iframe')){
                      const rect=frame.getBoundingClientRect();
                      const a=[Math.max(clip[0],x+rect.left),Math.max(clip[1],y+rect.top),
                        Math.min(clip[2],x+rect.right),Math.min(clip[3],y+rect.bottom)];
                      if(a[0]<a[2]&&a[1]<a[3]&&frame.contentWindow)visit(frame.contentWindow,x+rect.left,y+rect.top,a);
                    }
                  };
                  visit(window,0,0,[0,0,innerWidth,innerHeight]);
                  return {width:innerWidth,height:innerHeight,rects,painted};
                })())
                """;
            var report = "";
            for (var attempt = 0; attempt < 5; attempt++)
            {
                await Task.Delay(60);
                var json = await target.InvokeReadingScript(visibleRectangles);
                if (json is null) continue;
                using var data = JsonDocument.Parse(json);
                var layout = data.RootElement;
                var boxes = layout.GetProperty("rects");
                report = json;
                if (boxes.GetArrayLength() == 0) continue;
                using var frame = await MacWebPageSnapshot.CaptureAsync(target, default);
                using var bytes = new MemoryStream();
                frame.Value.Image.Save(bytes);
                using var pixels = SkiaSharp.SKBitmap.Decode(bytes.ToArray());
                var sx = pixels.Width / layout.GetProperty("width").GetDouble();
                var sy = pixels.Height / layout.GetProperty("height").GetDouble();
                var painted = 0;
                foreach (var match in boxes.EnumerateArray())
                {
                    var box = match.GetProperty("box");
                    var expectedInk = match.GetProperty("ink");
                    var red = expectedInk[0].GetInt32();
                    var green = expectedInk[1].GetInt32();
                    var blue = expectedInk[2].GetInt32();
                    var x1 = Math.Clamp((int)Math.Ceiling(box[0].GetDouble() * sx), 0, pixels.Width);
                    var y1 = Math.Clamp((int)Math.Ceiling(box[1].GetDouble() * sy), 0, pixels.Height);
                    var x2 = Math.Clamp((int)Math.Floor(box[2].GetDouble() * sx), 0, pixels.Width);
                    var y2 = Math.Clamp((int)Math.Floor(box[3].GetDouble() * sy), 0, pixels.Height);
                    var gold = 0;
                    var ink = 0;
                    for (var y = y1; y < y2; y++)
                    for (var x = x1; x < x2; x++)
                    {
                        var color = pixels.GetPixel(x, y);
                        if (color.Red >= 252 && Math.Abs(color.Green - 212) <= 3 && color.Blue <= 3) gold++;
                        if (Math.Abs(color.Red - red) <= 15 && Math.Abs(color.Green - green) <= 15
                            && Math.Abs(color.Blue - blue) <= 15) ink++;
                    }
                    if (gold > 10 && ink > 1) painted++;
                }
                if (painted == boxes.GetArrayLength())
                {
                    Program.Check(true, label + " paints the TXT gold behind the unchanged text color");
                    return;
                }
            }
            paintFailures.Add(label + " " + report);
            Console.WriteLine("Missing visible highlight: " + paintFailures[^1]);
        }

        var markdown = Path.Combine(Program.Root, "search.md");
        await File.WriteAllTextAsync(markdown, "# Markdown\n\n命中**样本**\n\n"
            + string.Concat(Enumerable.Repeat("这里有一段用于测试原生滚动的正文。\n\n", 180)) + "命中**样本**\n");
        await Open(markdown);
        var markdownView = window.FindControl<MarkdownReaderView>("MarkdownView")!;
        var web = markdownView.GetVisualDescendants().OfType<NativeWebView>().Single();
        await CheckStandaloneSelection(web, "window.__lazycatFind.active()", "Markdown");
        await web.InvokeReadingScript("document.body.dispatchEvent(new PointerEvent('pointerdown',{pointerId:12,pointerType:'mouse',button:2,clientX:65,clientY:65,bubbles:true}));true");
        await Wait(() => reader.ContextMenu?.IsOpen == true, "Markdown right-button hold opens the reading menu");
        Start("命中样本", menuAlreadyOpen: true);
        await Wait(() => total.Text == "1/2", "Markdown finds the first rendered match");
        Program.Check(await web.InvokeReadingScript("window.__lazycatFind.range().toString()") == "命中样本",
            "Markdown finds and highlights text split across inline elements");
        if (OperatingSystem.IsWindows() && Environment.GetCommandLineArgs().Contains("--popup-z-order"))
        {
            var popupRoot = TopLevel.GetTopLevel(bar)!;
            var popupHandle = popupRoot.TryGetPlatformHandle()!.Handle;
            var ownerHandle = window.TryGetPlatformHandle()!.Handle;
            var point = bar.PointToScreen(new Avalonia.Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2));
            var coveringWindow = new Window
            {
                Width = 240, Height = 110, SystemDecorations = SystemDecorations.None,
                ShowInTaskbar = false, Position = new Avalonia.PixelPoint(point.X - 50, point.Y - 30)
            };
            try
            {
                coveringWindow.Show();
                coveringWindow.Activate();
                await Wait(() => coveringWindow.IsActive && !window.IsActive, "The independent covering window activates");
                var coveringHandle = coveringWindow.TryGetPlatformHandle()!.Handle;
                Console.WriteLine($"POPUP owned={FindPopupGetWindow(popupHandle, 4) == ownerHandle} extended=0x{FindPopupWindowStyle(popupHandle, -20):X}");
                Program.Check(FindPopupWindowFromPoint(point) == coveringHandle,
                    "A foreground window covers the search popup at their overlap");
                Program.Check(popup.IsOpen && input.Text == "命中样本" && total.Text == "1/2",
                    "Switching windows preserves the open search and its result");
                window.Activate();
                await Wait(() => window.IsActive, "The reading window returns to the foreground");
                Program.Check(FindPopupWindowFromPoint(point) == popupHandle,
                    "The search popup returns above the native reading view with its owner");
            }
            finally { coveringWindow.Close(); }
        }
        await CheckVisiblePaint(web, "Markdown");
        Program.Check(await web.InvokeReadingScript("""
            (()=>{const r=window.__lazycatFind.range(), b=r.getClientRects()[0], x=b.left+b.width/2, y=b.top+b.height/2,
              target=document.elementFromPoint(x,y);
              target.dispatchEvent(new PointerEvent('pointermove',{pointerType:'mouse',clientX:x,clientY:y,bubbles:true}));
              return getComputedStyle(target).cursor==='text'&&window.__lazycatFind.active();
            })()
            """) == "true", "Markdown uses the I-beam over text in the selected search scope");
        Program.Check(await web.InvokeReadingScript("""
            (()=>{const s=getSelection();s.removeAllRanges();s.addRange(window.__lazycatFind.range().cloneRange());
              return s.toString()==='命中样本'&&!document.dispatchEvent(new Event('paste',{cancelable:true}));})()
            """) == "true", "Markdown selection exposes the rendered text and blocks paste");
        await CheckContextCopy("命中样本");
        await web.InvokeReadingScript("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true,cancelable:true}));true");
        await Wait(() => total.Text == "2/2", "Markdown finds the next rendered match");
        Program.Check(await web.InvokeReadingScript("window.scrollY>100") == "true", "Enter from the native Markdown page scrolls to the second match");
        await CheckVisiblePaint(web, "Markdown next match");
        window.RequestedThemeVariant = ThemeVariant.Dark;
        const string darkPalette = "document.documentElement.hasAttribute('data-dark')";
        for (var attempt = 0; attempt < 25 && await web.InvokeReadingScript(darkPalette) != "true"; attempt++)
            await Task.Delay(40);
        Program.Check(await web.InvokeReadingScript(darkPalette) == "true",
            "Markdown applies the dark reading palette");
        await CheckVisiblePaint(web, "Dark Markdown");
        window.RequestedThemeVariant = ThemeVariant.Light;
        await web.InvokeReadingScript("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}));true");
        await Wait(() => !popup.IsOpen, "Escape from the native Markdown page closes search");
        Program.Check(await web.InvokeReadingScript("window.__lazycatFind.range()===null&&!document.querySelector('[data-lazycat-find-ink],[data-lazycat-find-paper]')") == "true",
            "Escape clears the Markdown range and removes its paint layer");

        await Open(Path.Combine(Program.Root, "plain.epub"));
        await Wait(() => view.Document is not null && view.Interaction.CanNavigate, "EPUB opens");
        await view.SetWideAsync(false);
        await CheckStandaloneSelection(primary(), "window.__lazycatFind.active()", "EPUB");
        Start("锚点");
        await Wait(() => total.Text == "1/2", "EPUB reports a full-book search count");
        Program.Check(view.ChapterIndex == 0 && await primary().InvokeReadingScript("window.__lazycatFind.range().toString()") == "锚点",
            "EPUB highlights the first spine occurrence on the paper");
        await CheckVisiblePaint(primary(), "EPUB single page");
        Click(next);
        await Wait(() => total.Text == "2/2", "EPUB search crosses the chapter boundary");
        Program.Check(view.ChapterIndex == 1 && await primary().InvokeReadingScript("window.__lazycatFind.range().toString()") == "锚点",
            "EPUB locates the second occurrence in the next chapter");
        await CheckVisiblePaint(primary(), "EPUB next chapter");
        Click(previous);
        await Wait(() => total.Text == "1/2", "EPUB previous match crosses back");
        await CloseFind();
        foreach (var mode in new[] { (Continuous: true, Pages: false), (Continuous: false, Pages: true) })
        {
            await (Task)typeof(EpubReaderView).GetMethod("SetReadingModeAsync", flags)!
                .Invoke(view, [mode.Continuous, mode.Pages, false, null])!;
            await view.FirstPageAsync();
            await CheckStandaloneSelection(primary(), "window.__lazycatStrip.evaluate(0,w=>w.__lazycatFind.active())",
                mode.Continuous ? "Continuous EPUB" : "Paginated scrolling EPUB");
            Start("锚点");
            await Wait(() => total.Text == "1/2", "Scrolling EPUB finds the first match");
            const string script = "window.__lazycatStrip.evaluate(0,w=>w.__lazycatFind.range()?.toString())";
            Program.Check(await primary().InvokeReadingScript(script) == "锚点",
                (mode.Continuous ? "Continuous" : "Paginated scroll") + " EPUB paints the matched text inside the mounted chapter");
            await CheckVisiblePaint(primary(), mode.Continuous ? "Continuous EPUB" : "Paginated scrolling EPUB");
            var captured = await primary().InvokeReadingScript("""
                window.__lazycatStrip.evaluate(0,w=>{
                  const range=w.__lazycatFind.range(), b=range.getClientRects()[0], x=b.left+b.width/2, y=b.top+b.height/2;
                  w.document.elementFromPoint(x,y)?.dispatchEvent(new w.PointerEvent('pointermove',{pointerType:'mouse',clientX:x,clientY:y,bubbles:true}));
                  const s=w.getSelection();s.removeAllRanges();s.addRange(range.cloneRange());
                  return w.__lazycatFind.selectedText();
                })
                """);
            Program.Check(captured == "锚点", "An EPUB iframe retains the native selection");
            await CheckContextCopy("锚点");
            await CloseFind();
        }
        Start("锚点");
        await Wait(() => total.Text == "1/2", "EPUB search reopens");
        await Open(markdown);
        Program.Check(!popup.IsOpen, "Switching from EPUB to Markdown clears the search bar");

        await Open(VerticalFixture("fixed-search", fixedOnly: true));
        await Wait(() => view.Document is not null && view.Interaction.CanNavigate, "Fixed-layout EPUB opens");
        await (Task)typeof(EpubReaderView).GetMethod("SetReadingModeAsync", flags)!
            .Invoke(view, [false, false, false, null])!;
        Start("固定版式");
        await Wait(() => total.Text == "1/1", "Fixed-layout EPUB finds the original text");
        await CheckVisiblePaint(primary(), "Scaled fixed-layout EPUB");
        var oldWidth = primary().Bounds.Width;
        window.Height += 70;
        await Wait(() => Math.Abs(primary().Bounds.Width - oldWidth) > 1 && view.Interaction.CanNavigate,
            "Fixed-layout EPUB completes native resize");
        await view.WaitForLayoutAsync();
        await CheckVisiblePaint(primary(), "Resized fixed-layout EPUB");
        await CloseFind();

        var args = Environment.GetCommandLineArgs();
        var second = Array.IndexOf(args, "--second-find-sample");
        var samples = new[] { Program.SamplePath, second >= 0 ? args[second + 1] : null };
        foreach (var sample in samples.OfType<string>())
        {
            await Open(Path.GetFullPath(sample));
            await Wait(() => view.Document is not null && view.Interaction.CanNavigate, "Kindle source opens");
            await (Task)typeof(EpubReaderView).GetMethod("SetReadingModeAsync", flags)!
                .Invoke(view, [false, false, false, null])!;
            await view.FirstPageAsync();
            await CheckStandaloneSelection(primary(), "window.__lazycatFind.active()", Path.GetExtension(sample));
            Start("的");
            await Wait(() => total.Text?.Split('/') is [var ordinal, var count] && long.TryParse(ordinal, out var first)
                && long.TryParse(count, out var size) && first > 0 && size >= first, "Kindle search resolves a match and a total");
            Program.Check(await primary().InvokeReadingScript("window.__lazycatFind.range()?.toString()") == "的",
                Path.GetExtension(sample) + " search highlights original text through the shared electronic book viewport");
            await CheckVisiblePaint(primary(), Path.GetExtension(sample));
            await CloseFind();
        }
        Program.Check(paintFailures.Count == 0, "All matching native pages visibly highlight: " + string.Join(" / ", paintFailures));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindow")]
    private static extern IntPtr FindPopupGetWindow(IntPtr window, uint command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int FindPopupWindowStyle(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "WindowFromPoint")]
    private static extern IntPtr FindPopupWindowFromPoint(Avalonia.PixelPoint point);
}
