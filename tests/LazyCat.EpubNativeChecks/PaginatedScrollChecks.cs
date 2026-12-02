using System.IO.Compression;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task PaginatedScrollChecks(MainWindow window, EpubReaderView view, Func<NativeWebView> web)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var apply = typeof(MainWindow).GetMethod("ApplyReadingPreferencesAsync", flags)!;
        Task SetEffect(PageTurnStyle style) => (Task)apply.Invoke(window,[new ReadingPreferences(Style: style)])!;
        Task<string?> Script(string expression) => web().InvokeReadingScript(expression);
        await SetEffect(PageTurnStyle.ContinuousScroll);
        if (Program.SamplePath is { } sample)
        {
            await ScrollNumberingSampleAsync(window, view, web, sample);
            return;
        }
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[FrameFixture()])!;
        await view.WaitForLayoutAsync();
        Program.Check(!view.Continuous && await Script("!!window.__lazycatStrip") == "true" && view.PageCount > 2,
            "EPUB scroll uses real pagination inside the chapter");
        await WaitForStripAsync(() => Task.FromResult(view.TotalPages is > 2), "scroll book index");
        await view.SetWideAsync(false);
        await WaitForStripAsync(async () => await Script("document.querySelector('iframe').parentElement.querySelector('[data-lazycat-page-number]')?.textContent==='— 01 —'") == "true","paper footer");
        Program.Check(true, "Scrolled EPUB pages use the same paper footer as direct switching");
        var prior = view.CurrentBookPage;
        const string visiblePapers = "Array.from(document.querySelectorAll('iframe')).filter(f=>f.contentDocument?.documentElement.hasAttribute('data-lazycat-visible')).map(f=>f.getBoundingClientRect()).sort((a,b)=>a.top-b.top)";
        await WaitForStripAsync(async () => await Script(visiblePapers + ".length>=2") == "true","neighbor paper");
        Program.Check(await Script($"(()=>{{const p={visiblePapers};return p[1].top-p[0].bottom===8}})()") == "true",
            "Adjacent EPUB papers have an eight-pixel gap");
        var source = web().Source;
        if (OperatingSystem.IsMacOS())
        {
            window.Activate();
            view.FocusReading();
            NativeScrollInput.ScrollMac(web(), -135, precise: true);
        }
        else view.ScrollBy(100);
        await WaitForStripAsync(async () => await Script("document.getElementById('reader-scroll').scrollTop>=100") == "true","pixel scroll");
        Program.Check(view.CurrentBookPage == prior, "Pixel scrolling within a page keeps the current page number");
        await view.TurnAsync(1);
        await WaitForStripAsync(() => Task.FromResult(view.CurrentBookPage == prior + 1),"next numbered page");
        Program.Check(web().Source == source && !view.GetVisualDescendants().OfType<PageTurnOverlay>().Single().IsVisible,
            "Scroll crosses the page boundary without new navigation or animation");
        await view.NavigateAsync(0, "p80");
        var bookmark = await view.CaptureDetailedPositionAsync();
        Program.Check(view.ChapterIndex == 0 && view.PageIndex > 1 && bookmark?.DomPath is not null,
            "EPUB TOC fragments scroll to their paper and can be bookmarked");
        await view.JumpBookPageAsync(1);
        Program.Check(view.CurrentBookPage == 2,"Global EPUB page jump positions its paper");
        Program.Check(await view.TryRestorePositionAsync(bookmark!),"EPUB bookmark restores in the page strip");
        view.SetAppearance(view.Appearance with { Size = 22 });
        await view.WaitForLayoutAsync();
        await WaitForStripAsync(() => Task.FromResult(view.TotalPages is > 2), "reflowed page index");
        Program.Check(view.ChapterIndex == 0 && view.PageIndex > 1 && !view.CanRetryPage,
            "Font reflow preserves the current EPUB reading position within the chapter");
        var last = view.PageCount - 1;
        await view.JumpPageAsync(last);
        await view.TurnAsync(1);
        await WaitForStripAsync(() => Task.FromResult(view.ChapterIndex == 1 && view.PageIndex == 0), "next chapter");
        Program.Check(web().Source == source, "The end of one chapter scrolls into the first numbered page of the next");
        await view.SetWideAsync(true);
        await WaitForStripAsync(() => Task.FromResult(view.TotalPages is > 2), "double-layout page index");
        await view.JumpBookPageAsync(0);
        await WaitForStripAsync(async () => await Script($"(()=>{{const p={visiblePapers};return p.length>=2&&p[0].top===p[1].top}})()") == "true","double page row");
        Program.Check(view.DisplayPages == 2 && await Script("document.querySelectorAll('iframe').length<=6") == "true",
            "EPUB double-page scroll retains paired sheets and a six-page viewport window");
        const string preparedPages = """
            (()=>Array.from(document.querySelectorAll('iframe'))
              .filter(f=>f.contentDocument?.documentElement.hasAttribute('data-lazycat-visible'))
              .map(f=>Number(f.title.split(' · ')[1])).sort((a,b)=>a-b).join(','))()
            """;
        await WaitForStripAsync(async () => await Script(preparedPages) == "1,2,3,4", "first two EPUB spreads");
        Program.Check(await Script("document.querySelector('main').scrollTop===0&&document.querySelectorAll('iframe').length===4") == "true",
            "The opening EPUB spread warms only the next two reflowed pages");
        await view.JumpBookPageAsync(2);
        await WaitForStripAsync(async () => await Script(preparedPages) == "1,2,3,4,5,6", "three EPUB spreads");
        Program.Check(view.ChapterIndex == 0 && view.PageIndex == 2,
            "The EPUB window contains the previous, current and next reflowed pairs within a single chapter");
        await view.JumpBookPageAsync(0);
        await CheckLiveModeAndHoldAsync(window, view, web);
        Task SetHorizontal(bool left) => (Task)apply.Invoke(window,
            [new ReadingPreferences(Style: PageTurnStyle.HorizontalScroll, HorizontalLeft: left)])!;
        await view.SetWideAsync(false);
        await view.JumpPageAsync(0);
        await SetHorizontal(false);
        await WaitForStripAsync(async () => await Script("document.querySelector('main').scrollWidth>document.querySelector('main').clientWidth") == "true",
            "horizontal EPUB strip");
        Program.Check(view.PageIndex == 0 && !view.Direction.SpineRight, "Switching EPUB to rightward scroll preserves the opening page");
        const string horizontalPapers = "Array.from(document.querySelectorAll('iframe')).map(f=>f.getBoundingClientRect()).sort((a,b)=>a.left-b.left)";
        Program.Check(await Script($"(()=>{{const p={horizontalPapers};return p.length>=2&&p[0].top===p[1].top&&p[1].left-p[0].right===8}})()") == "true",
            "EPUB arranges adjacent papers horizontally with an eight-pixel gap");
        if (OperatingSystem.IsMacOS())
        {
            window.Activate();
            view.FocusReading();
            NativeScrollInput.ScrollMac(web(), -40, precise: true);
        }
        else view.ScrollBy(40);
        await WaitForStripAsync(async () => await Script("document.querySelector('main').scrollLeft>=40") == "true","horizontal pixel scroll");
        Program.Check(view.PageIndex == 0, "Horizontal EPUB scrolling keeps the page number until the paper boundary");
        await view.TurnPhysicalAsync(1);
        await WaitForStripAsync(() => Task.FromResult(view.PageIndex == 1),"rightward EPUB navigation");
        await SetHorizontal(true);
        Program.Check(view.PageIndex == 1 && view.Direction.SpineRight, "Changing horizontal direction preserves the EPUB page");
        await view.TurnPhysicalAsync(-1);
        await WaitForStripAsync(() => Task.FromResult(view.PageIndex == 2),"leftward EPUB navigation");
        Program.Check(await Script("document.querySelector('main').scrollLeft<document.querySelector('main').scrollWidth-document.querySelector('main').clientWidth") == "true",
            "Leftward EPUB advances from the right edge of the horizontal track");
        await SetHorizontal(false);
        await view.SetVerticalAsync(true);
        await view.JumpPageAsync(0);
        await view.TurnPhysicalAsync(-1);
        await WaitForStripAsync(() => Task.FromResult(view.PageIndex == 1),"forced leftward vertical EPUB navigation");
        Program.Check(view.Direction is { SpineRight: true, IsLocked: true },
            "Vertical EPUB forces leftward navigation over the rightward preference");
        await view.SetVerticalAsync(false);
        await SetEffect(PageTurnStyle.Direct);
        await WaitForStripAsync(async () => await Script("!!window.__lazycatPages&&!window.__lazycatStrip") == "true","direct layout");
        Program.Check(view.Document is not null && !view.TurnAnimationEnabled, "Switching to direct EPUB restores native pagination");
        await SetEffect(PageTurnStyle.ContinuousScroll);
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[NavigationFixture("strip-numbering")])!;
        await view.SetWideAsync(true);
        await WaitForStripAsync(() => Task.FromResult(view.PageNumberForTarget("EPUB/Text/second.xhtml#p40") is > 1), "source page marker");
        await view.NavigateAsync(0, "p40");
        await ToggleStripNumberingAsync(window, view, web, "— Ⅺ —");

        await view.SetVerticalAsync(true);
        await view.JumpPageAsync(2);
        await WaitForStripAsync(async () => await Script("window.__lazycatStrip.state()?.page===2") == "true", "vertical numbered page");
        Program.Check(await Script("""
            Array.from(document.querySelectorAll('iframe')).some(f=>{
              const w=f.contentWindow;
              return w.__lazycatPages?.state().index===2&&w.__lazycatPages.state().vertical&&!w.scrollY&&
                parseFloat(w.document.body.style.getPropertyValue('--lazycat-strip-column-y'))<0;
            })
            """) == "true", "Vertical EPUB pagination positions the column without scrolling the embedded viewport");
        var rtl=NavigationFixture("strip-rtl");
        using (var archive=ZipFile.Open(rtl,ZipArchiveMode.Update))
        {
            var opf=archive.GetEntry("EPUB/book.opf")!;
            string markup;
            using (var reader=new StreamReader(opf.Open())) markup=reader.ReadToEnd();
            opf.Delete();
            using var writer=new StreamWriter(archive.CreateEntry("EPUB/book.opf").Open());
            writer.Write(markup.Replace("<spine toc=", "<spine page-progression-direction='rtl' toc=", StringComparison.Ordinal));
        }
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[rtl])!;
        await view.SetWideAsync(true);
        await view.JumpPageAsync(2);
        await WaitForStripAsync(async () => await Script("window.__lazycatStrip.state()?.page===2") == "true", "RTL numbered page");
        Program.Check(await Script("""
            Array.from(document.querySelectorAll('iframe')).some(f=>{
              const w=f.contentWindow,s=w.__lazycatPages?.state();
              if(!s||s.index!==2||!s.rtl||w.scrollX)return false;
              const point=w.__lazycat.position();
              return parseFloat(w.document.body.style.getPropertyValue('--lazycat-strip-column-x'))>0&&
                !!point?.dom&&w.__lazycatPages.pageForPosition(point)===s.index;
            })
            """) == "true", "RTL EPUB pagination positions the paper and resolves its DOM anchor in the same column");
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[RasterComicFixture()])!;
        await view.SetWideAsync(true);
        await WaitForStripAsync(() => Task.FromResult(view.CurrentBookPage == 1 && view.LastVisibleBookPage == 2),"fixed spread");
        await view.TurnAsync(1);
        await WaitForStripAsync(() => Task.FromResult(view.CurrentBookPage == 3 && view.LastVisibleBookPage == 4),"fixed second spread");
        Program.Check(await Script("document.querySelectorAll('iframe').length<=6") == "true",
            "Fixed-layout EPUB scroll advances by a paired source spread and keeps at most six leaves");
        await view.LastPageAsync();
        await WaitForStripAsync(() => Task.FromResult(view.LastVisibleBookPage == view.TotalPages && !view.CanTurnNext), "last fixed spread");
        Program.Check(view.LastVisibleBookPage == view.TotalPages && !view.CanTurnNext, "Last page scrolls to the end of the comic");
    }
    private static async Task CheckLiveModeAndHoldAsync(MainWindow window, EpubReaderView view, Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var footer=window.FindControl<TextBlock>("PageNumberText")!;
        var menuField=typeof(MainWindow).GetField("activeContextMenu",flags)!;
        async Task Dispatch(string type, int buttons)
        {
            var script="""
                (()=>{const frame=Array.from(document.querySelectorAll('iframe')).find(f=>{
                   const r=f.getBoundingClientRect();return r.top+80>0&&r.top+80<innerHeight&&f.contentDocument?.body;});
                const w=frame.contentWindow;
                return w.document.body.dispatchEvent(new w.PointerEvent(TYPE,{bubbles:true,cancelable:true,
                  pointerType:'mouse',pointerId:63,button:2,buttons:BUTTONS,clientX:80,clientY:80}));})()
                """.Replace("TYPE",System.Text.Json.JsonSerializer.Serialize(type)).Replace("BUTTONS",buttons.ToString());
            await web().InvokeReadingScript(script);
        }
        async Task CheckHold()
        {
            var chapter=view.ChapterIndex;
            var page=view.PageIndex;
            await Dispatch("pointerdown",2);
            await Dispatch("pointerup",0);
            Program.Check(view.ChapterIndex==chapter && view.PageIndex==page &&
                menuField.GetValue(window) is not ContextMenu {IsOpen:true},
                "A quick right click leaves the scroll viewport and chapter unchanged");
            await Dispatch("pointerdown",2);
            await WaitForStripAsync(() => Task.FromResult(menuField.GetValue(window) is ContextMenu {IsOpen:true}), "right-button hold menu");
            Program.Check(true, "The scroll frame forwards a right-button hold to the shared reading menu");
            await Dispatch("pointerup",0);
            ((ContextMenu)menuField.GetValue(window)!).Close();
        }
        await CheckHold();
        var original=view.PageNumbersIdentity;
        window.FindControl<Button>("SidebarSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForStripAsync(() => Task.FromResult(window.OwnedWindows.Any()), "live reading settings");
        var dialog=window.OwnedWindows.Single();
        var panel=dialog.GetVisualDescendants().OfType<PreviewSettingsPanel>().Single();
        panel.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="PageSettingsTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var unpaginated = panel.FindControl<RadioButton>("UnpaginatedChoice")!;
        var paginated = panel.FindControl<RadioButton>("PaginatedChoice")!;
        unpaginated.IsChecked = true;
        await WaitForStripAsync(() => Task.FromResult(view.Continuous && view.Interaction.CanNavigate && footer.Text!.Contains("章节：")), "live unpaginated EPUB");
        Program.Check(dialog.IsVisible && view.TotalPages is null, "EPUB immediately shows chapter progress while the settings window is open");
        paginated.IsChecked = true;
        await WaitForStripAsync(() => Task.FromResult(!view.Continuous && view.Interaction.CanNavigate && view.CurrentBookPage==1 && footer.Text!.Contains("1–2")), "live paginated EPUB footer");
        Program.Check(dialog.IsVisible && ReferenceEquals(original,view.PageNumbersIdentity),
            "EPUB restores the same paginated index and live double-page footer without closing settings");
        unpaginated.IsChecked = true;
        await WaitForStripAsync(() => Task.FromResult(view.Continuous && view.Interaction.CanNavigate), "unpaginated context menu view");
        dialog.Close();
        await WaitForStripAsync(() => Task.FromResult(!window.OwnedWindows.Any()), "close live settings");
        await CheckHold();
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[NavigationFixture("live-no-index")])!;
        await WaitForStripAsync(() => Task.FromResult(view.Continuous && view.Document?.Path.EndsWith("live-no-index.epub") == true), "fresh unpaginated EPUB");
        window.FindControl<Button>("SidebarSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForStripAsync(() => Task.FromResult(window.OwnedWindows.Any()), "fresh settings");
        var fresh=window.OwnedWindows.Single();
        var freshPanel=fresh.GetVisualDescendants().OfType<PreviewSettingsPanel>().Single();
        freshPanel.SelectTypography();
        freshPanel.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="PageSettingsTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var freshPaginated = freshPanel.FindControl<RadioButton>("PaginatedChoice")!;
        freshPaginated.IsChecked = true;
        freshPanel.FindControl<RadioButton>("UnpaginatedChoice")!.IsChecked = true;
        freshPaginated.IsChecked = true;
        try
        {
            await WaitForStripAsync(() => Task.FromResult(view.CurrentBookPage is > 0 && view.TotalPages is > 0 &&
                view.Interaction.CanNavigate && window.FindControl<Button>("PageJumpButton")!.IsEnabled), "new whole-book index with settings open");
        }
        catch (TimeoutException)
        {
            Console.WriteLine($"Mode={view.Continuous}, page={view.CurrentBookPage}/{view.TotalPages}, chapter={view.ChapterIndex}, local page={view.PageIndex}/{view.PageCount}, activity={view.Interaction}, footer={footer.Text}, counting={view.IsCountingBookPages}, progress={view.BookPageCountProgress}, error={view.BookPageCountError}, retry={view.CanRetryPage}, jump={window.FindControl<Button>("PageJumpButton")!.IsEnabled}");
            Console.WriteLine(await web().InvokeReadingScript("JSON.stringify({state:window.__lazycatStrip?.state?.(),viewport:[innerWidth,innerHeight]})"));
            throw;
        }
        Program.Check(fresh.IsVisible && !view.Continuous && footer.Text!.Contains("页码："),
            "Rapid changes settle on the latest mode and publish a fresh whole-book index before settings closes");
        fresh.Close();
        await WaitForStripAsync(() => Task.FromResult(!window.OwnedWindows.Any()), "close fresh settings");
    }

    private static async Task WaitForStripAsync(Func<Task<bool>> condition, string name, int attempts = 200)
    {
        for (var i = 0; i < attempts; i++)
        {
            if (await condition()) return;
            await Task.Delay(35);
        }
        throw new TimeoutException(name);
    }
    private static async Task ScrollNumberingSampleAsync(MainWindow window, EpubReaderView view, Func<NativeWebView> web, string sample)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        window.Activate();
        if (OperatingSystem.IsMacOS())
        {
            window.Position = new Avalonia.PixelPoint(0,48);
            window.Width = 3472;
            window.Height = 2096;
        }
        window.FindControl<TextReaderView>("TextView")!.SetAppearance(TextAppearanceSettingsStore.ForCurrentUser().Load());
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[sample])!;
        await view.SetWideAsync(true);
        await WaitForStripAsync(() => Task.FromResult(view.TotalPages is > 2), "sample page index", attempts: 800);
        var target = int.TryParse(Environment.GetEnvironmentVariable("LAZYCAT_SCROLL_REPRO_PAGE"),out var page) ? page : 14;
        await view.JumpBookPageAsync(target);
        if (Environment.GetEnvironmentVariable("LAZYCAT_SCROLL_PARTIAL_PROBE") == "1") view.ScrollBy(700);
        await ToggleStripNumberingAsync(window, view, web);
    }

    private static async Task ToggleStripNumberingAsync(MainWindow window, EpubReaderView view, Func<NativeWebView> web, string? expectedLabel = null)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        Task<string?> Script(string js) => web().InvokeReadingScript(js);
        const string visible = """
            (()=>{const main=document.querySelector('main'),viewport=main.getBoundingClientRect();
            return Array.from(main.querySelectorAll('iframe')).filter(f=>{
              const r=f.getBoundingClientRect();return r.top<viewport.bottom&&r.bottom>viewport.top;
            })})()
            """;
        await WaitForStripAsync(async () => await Script($"({visible}).length>=2&&({visible}).every(f=>f.contentDocument?.documentElement.hasAttribute('data-lazycat-visible'))") == "true", "both papers ready");
        const string geometry = """
            frames=>JSON.stringify([document.querySelector('main').scrollTop,frames.map(f=>{
              const w=f.contentWindow,rect=f.getBoundingClientRect();
              return [f.title,rect.x,rect.y,w.__lazycatPages.state().index,w.scrollX,w.scrollY,
                w.__lazycat.position()?.dom,w.__lazycat.position()?.character];
            })])
            """;
        window.FindControl<Button>("SidebarSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForStripAsync(() => Task.FromResult(window.OwnedWindows.Any()), "settings dialog");
        var dialog=window.OwnedWindows.Single();
        var panel=dialog.GetVisualDescendants().OfType<PreviewSettingsPanel>().Single();
        panel.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="PageSettingsTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var index=view.PageNumbersIdentity;
        var bookPage=view.CurrentBookPage;
        async Task Select(int choice)
        {
            panel.FindControl<RadioButton>(choice == 1 ? "SourceNumberingChoice" : "SequentialNumberingChoice")!.IsChecked = true;
            await WaitForStripAsync(() => Task.FromResult(view.Appearance.UseSourcePageLabels==(choice==1)), "requested numbering");
            await (Task)typeof(EpubReaderView).GetMethod("RefreshPaperNumbersAsync",flags)!.Invoke(view,null)!;
        }
        async Task Save(string name)
        {
            if (Environment.GetEnvironmentVariable("LAZYCAT_CHECK_OUTPUT") is not { } output || !OperatingSystem.IsMacOS()) return;
            Directory.CreateDirectory(output);
            using var frame=await MacWebPageSnapshot.CaptureAsync(web(),default);
            frame.Value.Image.Save(Path.Combine(output,name+".png"));
        }
        await Select(0);
        var before=await Script($"window.__testNumberingFrames={visible};({geometry})(window.__testNumberingFrames)");
        await Save("decimal");
        await Select(1);
        if (expectedLabel is not null)
            Program.Check((await Script("Array.from(document.querySelectorAll('[data-lazycat-page-number]'),n=>n.textContent).join('|')"))?.Contains(expectedLabel)==true,
                "The settings switch updates the outer strip footer to the original Roman label");
        Program.Check(await Script(visible + ".every(f=>f.contentWindow.scrollX===0&&f.contentWindow.scrollY===0&&!f.contentDocument.querySelector('[data-lazycat-page-number]'))") == "true",
            "Visible chapters stay at their native origin and contain no reader footer");
        await Save("source");
        await Select(0);
        await Save("decimal-again");
        dialog.Close();
        await WaitForStripAsync(() => Task.FromResult(!window.OwnedWindows.Any() && view.Interaction.CanNavigate), "settings closes");
        Program.Check(before==await Script($"({geometry})({visible})") &&
            await Script($"{visible}.every((f,i)=>f===window.__testNumberingFrames[i])")=="true" &&
            ReferenceEquals(index,view.PageNumbersIdentity) && view.CurrentBookPage==bookPage,
            "Switching both ways keeps the same EPUB frames, page index and pixel scroll position");
    }
}
