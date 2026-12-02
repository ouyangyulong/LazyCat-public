using Avalonia;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task DoubleChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        async Task Wait(Func<Task<bool>> done,string name){for(var i=0;i<400;i++){if(await done())return;await Task.Delay(40);}throw new Exception("Double timeout: "+name);}
        async Task Open(string path)
        {
            await view.WaitForLayoutAsync();
            await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;
            Program.Check(view.Document?.Path==path,"Double-page fixture opens after foreground layout completes: "+Path.GetFileName(path));
        }
        async Task<string?> Js(string script)=>await Web().InvokeReadingScript(script);
        async Task<string?> Anchor()=>await Js("JSON.stringify((()=>{const p=window.__lazycat.capture();return {dom:p.dom,character:p.character}})())");
        string Fixture(string name,string meta="",string spine="",string first="",string second="")
        {
            var path=Program.Fixture(name);
            using var zip=ZipFile.Open(path,ZipArchiveMode.Update);var entry=zip.GetEntry("EPUB/book.opf")!;
            string text;using(var reader=new StreamReader(entry.Open()))text=reader.ReadToEnd();entry.Delete();
            text=text.Replace("<metadata>","<metadata>"+meta).Replace("<spine toc='nav'>","<spine toc='nav' "+spine+">")
                .Replace("<itemref idref='two'/>","<itemref idref='two' "+first+"/>").Replace("<itemref idref='one'/>","<itemref idref='one' "+second+"/>");
            using var writer=new StreamWriter(zip.CreateEntry("EPUB/book.opf").Open());writer.Write(text);return path;
        }
        await Open(Path.Combine(Program.Root,"plain.epub"));await view.SetWideAsync(false);
        await Wait(async()=>await Js("window.__lazycatPages.state().settled")=="true","settled");
        using var singleState=JsonDocument.Parse((await Js("JSON.stringify(window.__lazycatPages.flush())"))!);
        var button=window.FindControl<Button>("PageLayoutButton")!;
        Program.Check(button.IsEnabled,"EPUB exposes the existing shared double-page command");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait(async()=>view.Wide&&view.LastVisiblePageIndex==1&&await Js("window.__lazycatPages.state().slots")=="1","double mode");
        using var doubleState=JsonDocument.Parse((await Js("JSON.stringify(window.__lazycatPages.state())"))!);
        if(singleState.RootElement.GetProperty("leaf").GetDouble()==doubleState.RootElement.GetProperty("leaf").GetDouble()&&singleState.RootElement.GetProperty("height").GetInt32()==doubleState.RootElement.GetProperty("height").GetInt32())
            Program.Check(singleState.RootElement.GetProperty("count").GetInt32()==view.PageCount,"Identical leaf geometry keeps the logical page count unchanged across modes");
        Program.Check(view.DisplayPages==2&&view.LastVisiblePageIndex==1,"Double layout displays two consecutive logical pages");
        var peer=view.GetVisualDescendants().OfType<NativeWebView>().Single(x=>x.Name=="EpubSecondary");
        Program.Check(await Js("innerWidth<innerHeight")=="true"&&await peer.InvokeReadingScript("innerWidth<innerHeight&&!!window.__lazycatPages&&window.__lazycatPages.state().index===1")=="true","Each physical leaf has its own portrait DOM viewport");
        if(OperatingSystem.IsMacOS()||OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory("work/epub-portrait-leaves-2026-11-03");
            using var frame=await (Task<LazyCat.Core.ResourceLease<WebPageSnapshot>>)typeof(EpubReaderView).GetMethod("CaptureLeavesAsync",flags)!.Invoke(view,[default(CancellationToken)])!;
            frame.Value.Image.Save("work/epub-portrait-leaves-2026-11-03/double.png");
        }
        var animated=view.TurnAsync(1);var overlay=view.GetVisualDescendants().OfType<PageTurnOverlay>().Single();
        if(view.TurnAnimationEnabled)
        {
        await Wait(()=>Task.FromResult(overlay.IsVisible&&overlay.Progress>.1&&overlay.Progress<.9),"double animation");
        Program.Check(overlay.CurrentRight is { } rightSurface&&rightSurface.Image is not null&&overlay.CurrentLeft.Image is not null&&overlay.IncomingTwoLeaves
            &&(!OperatingSystem.IsWindows()||!ReferenceEquals(rightSurface.Image,overlay.CurrentLeft.Image)),
            "Double animation borrows both native leaf frames without a Windows composite copy");
        }
        else Program.Check(!overlay.IsVisible,"Disabled animation keeps native navigation free of overlays");
        await animated;Program.Check(view.PageIndex==2&&view.LastVisiblePageIndex==3,"One next input advances one complete spread");
        await view.TurnAsync(-1);Program.Check(view.PageIndex==0,"One previous input restores the preceding spread");
        async Task Click(int button)
        {
            await Js($"for(const type of ['pointerdown','pointerup'])document.body.dispatchEvent(new PointerEvent(type,{{bubbles:true,cancelable:true,pointerType:'mouse',pointerId:7,button:{button},clientX:innerWidth/2,clientY:innerHeight/2}}));true");
        }
        await Click(0);await Wait(()=>Task.FromResult(!view.IsTurning&&view.PageIndex==2),"double left click");
        await Click(2);await Wait(()=>Task.FromResult(!view.IsTurning&&view.PageIndex==0),"double right click");
        Program.Check(true,"Shared left and right mouse commands navigate whole spreads");
        await Wait(()=>Task.FromResult(view.TotalPages is >0),"whole-book count");
        Program.Check(window.FindControl<TextBlock>("PageNumberText")!.Text==$"页码：1–2 / {view.TotalPages}","Footer counts individual pages and displays the visible range");
        await view.JumpBookPageAsync(5);Program.Check(view.PageIndex<=5&&view.LastVisiblePageIndex>=5,"Global numeric jump lands on the spread containing the requested page");
        await view.JumpPageAsync(6);var anchor=await Anchor();
        await view.SetWideAsync(false);Console.WriteLine("ANCHOR single expected="+anchor+" actual="+await Anchor());await Wait(async()=>await Anchor()==anchor,"single anchor");
        Program.Check(true,"Double-to-single preserves the first source character");
        await view.SetWideAsync(true);await Wait(async()=>await Anchor()==anchor,"double anchor");
        Program.Check(true,"Single-to-double preserves the first source character");
        var settings=view.Appearance;view.SetAppearance(settings with{Size=settings.Size+2});
        await Wait(async()=>await Js("getComputedStyle(document.getElementById('p0')).fontSize")==((int)settings.Size+2)+"px","font applied");
        await Wait(async()=>await Anchor()==anchor,"font anchor");
        Program.Check(true,"Double-page typography changes preserve the source character");
        var area=view.GetVisualDescendants().OfType<Grid>().Single(x=>x.Name=="EpubPaperArea");var oldHeight=await Js("innerHeight");
        area.MaxHeight=area.Bounds.Height-100;
        await Wait(async()=>await Js("innerHeight")!=oldHeight,"viewport changed");await Task.Delay(120);
        await Wait(async()=>await Anchor()==anchor,"resize anchor");Program.Check(true,"Double-page reader resize preserves the source character");
        area.MaxHeight=double.PositiveInfinity;await Wait(async()=>await Js("innerHeight")==oldHeight,"viewport restored");
        await Wait(async()=>await Anchor()==anchor,"restored resize anchor");
        await view.WaitForLayoutAsync();
        await view.JumpPageAsync(view.PageCount-1);Program.Check(view.LastVisiblePageIndex==view.PageCount-1,"Last spread contains the final real page");
        await view.TurnAsync(1);Program.Check(view.ChapterIndex==1&&view.PageIndex==1,"Chapter end advances past the next chapter page already shown on the second leaf");
        await view.TurnAsync(-1);Program.Check(view.ChapterIndex==0&&view.LastVisiblePageIndex==view.PageCount-1,"Backward chapter crossing restores its final spread");
        view.TurnAnimationEnabled=false;await view.JumpPageAsync(0);await view.TurnAsync(1);
        Program.Check(view.PageIndex==2&&!view.IsTurning,"Disabling animation preserves double-page navigation");view.TurnAnimationEnabled=OperatingSystem.IsMacOS()||OperatingSystem.IsWindows();
        await view.FirstPageAsync();var modeChange=view.SetWideAsync(false);var queuedTurn=view.TurnAsync(1);
        await Task.WhenAll(modeChange,queuedTurn);
        Program.Check(view.DisplayPages==1&&view.PageIndex==0,"Input during a layout switch is rejected without replaying after reflow");
        await view.TurnAsync(1);Program.Check(view.PageIndex==1,"Fresh input after a layout switch uses the new geometry once");
        var right=Fixture("side-right",first:"properties='page-spread-right'");await Open(right);await view.SetWideAsync(true);
        await Wait(()=>Task.FromResult(view.DisplayPages==2&&view.GetVisualDescendants().OfType<NativeWebView>().Count()==1),"right side");
        Program.Check(Web().TranslatePoint(default,view.GetVisualDescendants().OfType<Grid>().Single(x=>x.Name=="EpubPaper"))!.Value.X>0,"Authored right start positions the portrait DOM in the right slot");
        Program.Check(view.PageIndex==0&&view.LastVisiblePageIndex==0,"Authored right start leaves a blank left slot without counting it as a source page");
        await view.TurnAsync(1);Program.Check(view.PageIndex==1&&view.LastVisiblePageIndex==2,"A right-start chapter continues with its next two real pages");
        var noSpread=Fixture("no-spread",meta:"<meta property='rendition:spread'>none</meta>");await Open(noSpread);await view.SetWideAsync(true);
        Program.Check(view.DisplayPages==1&&!view.CanUseDouble&&!button.IsEnabled,"Authored spread-none keeps a single page and disables pairing");
        var local=Fixture("local-spread",second:"properties='rendition:spread-none'");await Open(local);await view.SetWideAsync(true);await view.NavigateAsync(1);
        Program.Check(view.DisplayPages==1,"Spine-level spread override takes precedence");await view.NavigateAsync(0);Program.Check(view.DisplayPages==2,"Leaving an overridden chapter restores the selected double mode");
        await Wait(()=>Task.FromResult(view.TotalPages is >0),"mixed-width whole-book count");
        var total=view.TotalPages;var firstCount=view.PageCount;await view.NavigateAsync(1);
        await Wait(async()=>await Js("window.__lazycatPages.state().settled")=="true","override resources");
        Program.Check(view.TotalPages==total&&total==firstCount+view.PageCount,"Whole-book totals use each chapter's actual single or double geometry");
        var rtl=Fixture("rtl",spine:"page-progression-direction='rtl'");await Open(rtl);await view.SetWideAsync(true);
        await Wait(async()=>await Js("window.__lazycatPages.state().rtl")=="true","RTL");
        Program.Check(view.Document!.RightToLeft,"EPUB package page progression is retained");
        Program.Check(Grid.GetColumn(Web())==0&&await Js("getComputedStyle(document.querySelector('p')).direction==='ltr'")=="true",
            "The default rightward preference places the first leaf on the left and preserves authored paragraph direction");
        await view.TurnPhysicalAsync(1);
        Program.Check(view.PageIndex==2&&await Js("scrollX<0")=="true","Right advances despite the publication's RTL progression while its columns still flow in source order");
        await view.TurnPhysicalAsync(-1);Program.Check(view.PageIndex==0,"Left returns to the previous spread");

        var positioned = Fixture("rtl-positioned", spine:"page-progression-direction='rtl'",
            first:"properties='page-spread-right'", second:"properties='page-spread-left'");
        await Open(positioned);await view.SetWideAsync(true);
        window.FindControl<Button>("SidebarSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var directionDialog = window.OwnedWindows.Single();
        var panel = directionDialog.GetVisualDescendants().OfType<PreviewSettingsPanel>().Single();
        panel.GetVisualDescendants().OfType<Button>().Single(item=>item.Name=="PageSettingsTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var leftChoice = panel.FindControl<RadioButton>("LeftTurnChoice")!;
        var rightChoice = panel.FindControl<RadioButton>("RightTurnChoice")!;
        Program.Check(panel.FindControl<Panel>("PageSettingsDirection")!.Children.OfType<RadioButton>().Count()==2
            && leftChoice.IsEffectivelyEnabled && rightChoice is { IsEffectivelyEnabled: true, IsChecked: true },
            "A book with authored page sides exposes exactly the two user-controlled directions and defaults to Right");
        leftChoice.IsChecked = true;
        await Wait(()=>Task.FromResult(view.Direction.SpineRight&&view.Interaction.CanNavigate),"left choice");
        rightChoice.IsChecked = true;
        await Wait(()=>Task.FromResult(!view.Direction.SpineRight&&view.Interaction.CanNavigate),"right choice");
        Program.Check(Grid.GetColumn(Web())==2 && view.PageIndex==0,"Direction changes preserve the authored right slot and current paper");
        directionDialog.Close();
        await Wait(()=>Task.FromResult(view.KeyboardInputAllowed?.Invoke()==true&&view.Interaction.CanNavigate),"close direction settings");
        var nextPaper = view.LastVisiblePageIndex + 1;
        var key = new KeyEventArgs { Key = Key.Right };
        typeof(MainWindow).GetMethod("HandleEpubKey",flags)!.Invoke(window,[key]);
        Program.Check(key.Handled,"Right Arrow advances an explicitly positioned book using the user's direction");
        await Wait(()=>Task.FromResult(view.PageIndex==nextPaper&&!view.IsTurning),"override right key");
        await Click(2);
        await Wait(()=>Task.FromResult(view.PageIndex==0&&!view.IsTurning),"override right click");
        await Click(0);
        await Wait(()=>Task.FromResult(view.PageIndex==nextPaper&&!view.IsTurning),"override left click");
        Program.Check(true,"Mouse buttons follow the same direction as the keyboard");

        var apply = typeof(MainWindow).GetMethod("ApplyReadingPreferencesAsync",flags)!;
        await (Task)apply.Invoke(window,[new LazyCat.Core.ReadingPreferences(Style:LazyCat.Core.PageTurnStyle.HorizontalScroll,HorizontalLeft:false)])!;
        await view.JumpPageAsync(0);
        await view.TurnPhysicalAsync(1);
        await Wait(()=>Task.FromResult(view.PageIndex>0),"override horizontal strip");
        Program.Check(await Js("document.querySelector('main').scrollLeft>0")=="true",
            "The horizontal strip advances rightward while keeping the book's authored page slots");
        await (Task)apply.Invoke(window,[new LazyCat.Core.ReadingPreferences()])!;

        var landscape=Fixture("landscape",meta:"<meta property='rendition:spread'>landscape</meta>");await Open(landscape);await view.SetWideAsync(true);
        var readingArea=view.GetVisualDescendants().OfType<Grid>().Single(x=>x.Name=="EpubPaperArea");
        readingArea.MaxWidth=300;
        await Wait(async()=>view.DisplayPages==1&&await Js("window.__lazycatPages.state().slots")=="1","portrait restriction");
        Program.Check(true,"Landscape-only spread declaration falls back to one page in a portrait reader");
        readingArea.MaxWidth=double.PositiveInfinity;
        await Wait(async()=>view.DisplayPages==2&&await Js("window.__lazycatPages.state().slots")=="1","landscape restored");
        Program.Check(true,"Widening the reader reapplies the selected spread policy");
        var odd=Fixture("odd");
        using(var zip=ZipFile.Open(odd,ZipArchiveMode.Update))
        {
            var entry=zip.GetEntry("EPUB/Text/second.xhtml")!;entry.Delete();
            using var writer=new StreamWriter(zip.CreateEntry("EPUB/Text/second.xhtml").Open());
            writer.Write("<html xmlns='http://www.w3.org/1999/xhtml'><head><style>p{height:calc(100vh - 48px);margin:0;break-after:column}p:last-child{break-after:auto}</style></head><body><p>第一页</p><p>第二页</p><p>第三页</p></body></html>");
        }
        await Open(odd);await view.SetWideAsync(true);
        Program.Check(view.PageCount==3,"Three source pages do not acquire a counted padding page");
        await view.TurnAsync(1);Program.Check(view.PageIndex==2&&view.LastVisiblePageIndex==2,"An odd final spread displays only its final real page");
        await view.TurnAsync(-1);Program.Check(view.PageIndex==0&&view.LastVisiblePageIndex==1,"Odd final spread returns without losing or repeating a logical page");
        var fixedBook=Fixture("fixed",meta:"<meta property='rendition:layout'>pre-paginated</meta>");await Open(fixedBook);await view.SetWideAsync(true);
        Program.Check(view.Document!.PresentationAt(0).Layout==EpubLayout.PrePaginated&&view.DisplayPages==2&&view.CanUseDouble,"Fixed-layout books reuse the ordinary EPUB double-page route");
        view.Clear();await Task.Delay(100);
        Program.Check(LazyCat.Core.ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,"Leaving double mode releases all bounded animation snapshots");
    }
}
