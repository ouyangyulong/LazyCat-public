using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckTextPageNumbers(string fixture,string? realBook)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var pressurePath=Path.Combine(fixture,"pressure-small.txt");File.WriteAllText(pressurePath,"当前书籍的短文本页码。",new UTF8Encoding(false));
        var pressureOpen=TextDocument.OpenAsync(pressurePath,"utf-8",default);Pump(pressureOpen);
        using(var pressureDocument=pressureOpen.Result)
        {
            ResourceBudget.Shared.UpdatePressure(100,100,0);
            try
            {
                Check(ResourceBudget.Shared.UnderPressure,"The page-number regression explicitly starts under background pressure");
                var count=TextPageIndex.BuildAsync(pressureDocument,new TextPageLayout(320,400,18,28,"系统默认",0),null,default);Pump(count);
                using var pages=count.Result;Check(pages.Count==1,"Required reader page counting completes for a small file under background pressure");
            }
            finally{ResourceBudget.Shared.UpdatePressure(0,100,0);}
        }
        var settingsPath=Path.Combine(fixture,"appearance.json");var settings=new TextAppearanceSettingsStore(settingsPath);
        var appearance=new TextAppearanceSettings("系统默认",24,1.2m,1.9m);
        Pump(settings.SaveAsync(appearance));
        Check(new TextAppearanceSettingsStore(settingsPath).Load()==appearance,"TXT typography survives a fresh settings store");
        File.WriteAllText(settingsPath,"{broken");Check(settings.Load()==new TextAppearanceSettings(),"Malformed typography preferences recover usable defaults");
        Pump(settings.SaveAsync(appearance));

        var legacyAnchor=new TextBookmarkAnchor(300,1000,1,65001,"","旧","版默认标题正文文字");
        var legacyTitle=legacyAnchor.Character+legacyAnchor.After;
        var legacyBook=Path.GetFullPath(Path.Combine(fixture,"legacy.txt"));
        var legacyStorePath=Path.Combine(fixture,"legacy-bookmarks.json");
        var old=new TextBookmark(Guid.NewGuid(),legacyTitle,legacyAnchor,DateTimeOffset.UtcNow);
        var custom=old with{Id=Guid.NewGuid(),Name="我改的标题"};
        var explicitCustom=old with{Id=Guid.NewGuid(),CustomName=true};
        File.WriteAllText(legacyStorePath,System.Text.Json.JsonSerializer.Serialize(new Dictionary<string,TextBookmark[]>{{legacyBook,[old,custom,explicitCustom]}}));
        var beforeMigration=File.ReadAllText(legacyStorePath);var legacyStore=new TextBookmarksStore(legacyStorePath);
        var upgrade=legacyStore.ReadAsync(legacyBook);Pump(upgrade);
        Check(upgrade.Result[0].Name=="30%"&&upgrade.Result[0].CustomName==false,"Legacy automatically generated text titles display the saved percentage");
        Check(upgrade.Result[1].Name=="我改的标题"&&upgrade.Result[2].Name==legacyTitle,"Legacy custom titles and explicitly renamed automatic-looking titles remain intact");
        Check(File.ReadAllText(legacyStorePath)==beforeMigration,"Reading legacy bookmarks does not rewrite their storage file");
        Pump(legacyStore.RenameAsync(legacyBook,old.Id,"新名称"));var renamed=legacyStore.ReadAsync(legacyBook);Pump(renamed);
        Check(renamed.Result[0] is {Name:"新名称",CustomName:true},"Later saves persist the upgraded default and custom-name distinction");
        var view=new TextReaderView{TurnAnimationEnabled=false};
        using(var host=new TestWindow(view))
        {
            Layout(host.Window,1100,820);view.SetAppearance(new(Size:22,LetterSpacing:.4m,LineSpacing:1.7m));
            var sample=string.Concat(Enumerable.Range(0,160).Select(i=>$"第{i:D4}行：English 中文 😀e\u0301 👩‍🚀 𠮷，换行与  空白。\r\n\r\n"));
            foreach(var encoding in new Encoding[]{new UTF8Encoding(false),new UTF8Encoding(true),Encoding.Unicode,Encoding.BigEndianUnicode,
                new UTF32Encoding(false,true),new UTF32Encoding(true,true),Encoding.GetEncoding("gb18030")})
            {
                var path=Path.Combine(fixture,$"table-{encoding.WebName}-{encoding.GetPreamble().Length}.txt");File.WriteAllText(path,sample,encoding);
                var opening=TextDocument.OpenAsync(path,"auto",default);Pump(opening);
                Pump(view.OpenAsync(opening.Result,false,0,default));Pump(Task.Delay(30));WaitUntil(()=>!view.Surface.IsLoading);
                var starts=new List<long>();var combined=new StringBuilder();
                while(true)
                {
                    starts.Add(view.Surface.Position);combined.Append(view.Surface.LeftPageText);
                    if(!view.Surface.CanTurnNext)break;
                    Pump(view.Surface.TurnPagesAsync(1));
                }
                var spec=(TextPageLayout)typeof(TextReadingSurface).GetProperty("PageSpec",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(view.Surface)!;
                var counting=Task.Run(()=>TextPageIndex.BuildAsync(view.Document!,spec,null,default));Pump(counting,60000);
                using var table=counting.Result;
                Check(combined.ToString()==sample&&table.Count==starts.Count&&starts.Select((p,i)=>table.Start(i)==p).All(b=>b),
                    "Global page boundaries exactly match sequential visible pages: "+encoding.WebName+"/BOM="+encoding.GetPreamble().Length);
                Check(starts.Select((p,i)=>table.PageAt(p)==i).All(b=>b)&&table.PageAt(view.Document!.Length)==table.Count-1,
                    "Page lookup uses source boundaries including EOF: "+encoding.WebName);
                Check(table.RetainedBytes<=Math.Max(2048,table.Count*16L+16),"Page table retains only budgeted byte offsets: "+encoding.WebName);
                using var cancel=new CancellationTokenSource();cancel.Cancel();
                var cancelled=Task.Run(()=>TextPageIndex.BuildAsync(view.Document!,spec,null,cancel.Token));
                try{Pump(cancelled);throw new Exception("Ignored page-count cancellation");}
                catch(OperationCanceledException){Check(true,"Full pagination honors cancellation: "+encoding.WebName);}
            }
            view.Clear();
        }
        CheckTextPageNumbersUi(fixture,settings);
        CheckTextPaperPageNumbers(fixture);
        CheckUnifiedTextPages(fixture);
        CheckPageCountUnexpectedCancellation(fixture);
        if(realBook is not null)
        {
            var hash=SHA256.HashData(File.ReadAllBytes(realBook));var reading=new TextReaderView{TurnAnimationEnabled=false};
            using var host=new TestWindow(reading);Layout(host.Window,1280,805);reading.Surface.EnablePageNumbers();
            var open=TextDocument.OpenAsync(realBook,"auto",default);Pump(open);
            var watch=Stopwatch.StartNew();Pump(reading.OpenAsync(open.Result,false,0,default));
            Check(reading.Surface.PageRanges is not null,"A real large TXT shows its first page before whole-book counting completes");
            var ticks=0;var maxGap=0L;var last=watch.ElapsedMilliseconds;
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>{var now=watch.ElapsedMilliseconds;maxGap=Math.Max(maxGap,now-last);last=now;ticks++;};timer.Start();
            try{WaitUntil(()=>reading.Surface.TotalPages is not null||reading.Surface.PageCountError is not null,600000);}
            finally{timer.Stop();}
            Check(reading.Surface.TotalPages is >100&&reading.Surface.PageCountError is null&&ticks>0,"Real large TXT completes an exact page table while UI jobs continue");
            Console.WriteLine($"Real TXT count: pages={reading.Surface.TotalPages}, ms={watch.ElapsedMilliseconds}, tableBytes={reading.Surface.PageIndexBytes}, UI ticks={ticks}, max gap ms={maxGap}");
            var target=reading.Surface.TotalPages!.Value/2;Pump(reading.JumpToPageAsync(target));
            Check(reading.Surface.CurrentPage==target,"Real large TXT jumps to an exact numbered page");
            reading.SetAppearance(new(Size:30));Pump(Task.Delay(280));reading.Clear();
            WaitUntil(()=>ResourceBudget.Shared.Snapshot().GetValueOrDefault("text-page-measure")==0,30000);
            Check(reading.Surface.TotalPages is null&&reading.Surface.PageIndexBytes==0,"Leaving a large TXT cancels re-pagination and releases its table");
            Check(SHA256.HashData(File.ReadAllBytes(realBook)).SequenceEqual(hash),"Whole-book counting and page jumps preserve the user's original TXT bytes");
        }
        WaitUntil(()=>ResourceBudget.Shared.Snapshot().GetValueOrDefault("text-page-index")==0&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("text-page-measure")==0,30000);
        Check(true,"Pagination work and tables release their shared resource reservations");
    }
    private static void CheckPageCountUnexpectedCancellation(string fixture)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var file=Path.Combine(fixture,"cancelled-count.txt");File.WriteAllText(file,string.Concat(Enumerable.Repeat("分页取消测试 中文 English\r\n",80)));
        var view=new TextReaderView{TurnAnimationEnabled=false};using var host=new TestWindow(view);Layout(host.Window,1100,820);
        var opening=TextDocument.OpenAsync(file,"auto",default);Pump(opening);Pump(view.OpenAsync(opening.Result,false,0,default));
        var surface=view.Surface;var pending=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        typeof(TextReadingSurface).GetField("isLoading",flags)!.SetValue(surface,true);
        typeof(TextReadingSurface).GetField("turnTask",flags)!.SetValue(surface,pending.Task);
        surface.EnablePageNumbers();
        WaitUntil(()=>(string?)typeof(TextReadingSurface).GetProperty("PageCountStage",flags)!.GetValue(surface)=="waiting-visible-page",30000);
        pending.SetCanceled();WaitUntil(()=>surface.PageCountError is not null);
        Check(surface.PageCountError!.Contains("重试")&&surface.TotalPages is null,"Unexpected cancellation reports recovery guidance instead of leaving page counting indefinitely pending");
        typeof(TextReadingSurface).GetField("isLoading",flags)!.SetValue(surface,false);
        typeof(TextReadingSurface).GetField("turnTask",flags)!.SetValue(surface,null);
        view.SetAppearance(surface.Appearance with{Size=surface.Appearance.Size+1});
        WaitUntil(()=>surface.TotalPages is not null||surface.PageCountError is not null,30000);
        Check(surface.TotalPages is >0&&surface.PageCountError is null,"Changing typography restarts a failed count and clears its previous error");
        view.Clear();
    }
    private static void CheckTextPageNumbersUi(string fixture,TextAppearanceSettingsStore settings)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var file=Path.Combine(fixture,"numbered.txt");var other=Path.Combine(fixture,"other.txt");
        var text=string.Concat(Enumerable.Range(0,1600).Select(i=>$"第{i:D5}段：中文 English 文字和间隔，原文定位不会因字号改变而丢失。\r\n"));
        File.WriteAllText(file,text,new UTF8Encoding(false));File.WriteAllText(other,"另一本文档\r\n"+text,new UTF8Encoding(false));
        var hash=SHA256.HashData(File.ReadAllBytes(file));
        var store=new TextBookmarksStore(Path.Combine(fixture,"numbered-bookmarks.json"));
        MainWindow Create()=>new(new RecentFilesStore(Path.Combine(fixture,"recent.json")),locationProvider:()=>[],textBookmarks:store,textAppearanceSettings:settings)
            {ShowInTaskbar=false,Opacity=0,Position=new PixelPoint(-20000,-20000),Width=1700,Height=1000};
        var window=Create();var view=window.FindControl<TextReaderView>("TextView")!;
        var panel=(TextBookmarksPanel)typeof(MainWindow).GetField("textBookmarksPanel",flags)!.GetValue(window)!;
        object? Call(string name,params object?[] args)=>typeof(MainWindow).GetMethod(name,flags)!.Invoke(window,args);
        void Ready()
        {
            try{WaitUntil(()=>(view.Surface.TotalPages is not null&&!view.Surface.IsLoading&&!view.IsTurning)||view.Surface.PageCountError is not null,60000);}
            catch(TimeoutException){throw new Exception($"Page timeout: stage={typeof(TextReadingSurface).GetProperty("PageCountStage",flags)!.GetValue(view.Surface)}, total={view.Surface.TotalPages}, loading={view.Surface.IsLoading}, turn={view.IsTurning}, progress={view.Surface.PageCountProgress}, error={view.Surface.PageCountError}, gate={((SemaphoreSlim)typeof(TextReadingSurface).GetField("pageCounterGate",flags|BindingFlags.Static)!.GetValue(null)!).CurrentCount}, index={typeof(TextReadingSurface).GetField("pageIndex",flags)!.GetValue(view.Surface)}, key={typeof(TextReadingSurface).GetField("pageIndexGeometry",flags)!.GetValue(view.Surface)}, geometry={typeof(TextReadingSurface).GetProperty("CurrentPageGeometry",flags)!.GetValue(view.Surface)}, status={window.FindControl<TextBlock>("StatusText")!.Text}");}
            if(view.Surface.PageCountError is { } error)throw new Exception("Page counting failed: "+error);
        }
        string? Badge()=>panel.List.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t=>t.Name=="TextBookmarkPageNumber")?.Text;
        void Snapshot(string name)
        {
            using var image=new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1));
            window.Opacity=1;image.Render(window);image.Save(Path.Combine(fixture,name));window.Opacity=0;
        }
        void Mouse(MouseButton button,bool hold=false,bool drag=false,Control? source=null)
        {
            source??=view.Surface;var pointer=new Avalonia.Input.Pointer(779,PointerType.Mouse,true);
            var point=view.Surface.TranslatePoint(new Point(70,70),window)!.Value;
            var buttons=button==MouseButton.Right?RawInputModifiers.RightMouseButton:RawInputModifiers.LeftMouseButton;
            source.RaiseEvent(new PointerPressedEventArgs(source,pointer,window,point,0,
                new PointerPointProperties(buttons,button==MouseButton.Right?PointerUpdateKind.RightButtonPressed:PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1));
            if(drag)source.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,source,pointer,window,point+new Vector(30,0),1,
                new PointerPointProperties(buttons,PointerUpdateKind.Other),KeyModifiers.None));
            if(hold)
            {
                Pump(Task.Delay(300));var ring=window.FindControl<ReadingHoldIndicator>("ReadingHoldProgress")!;
                Check(ring.Width==20&&ring.Height==20&&(drag?!ring.IsVisible:ring.IsVisible&&ring.Progress is >0 and <1),"TXT right hold displays a progressive ring; dragging cancels it");
                if(!drag)Snapshot("txt-hold-ring.png");
                Pump(Task.Delay(400));
            }
            source.RaiseEvent(new PointerReleasedEventArgs(source,pointer,window,point,2,
                new PointerPointProperties(RawInputModifiers.None,button==MouseButton.Right?PointerUpdateKind.RightButtonReleased:PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,button){Handled=true});
            if(!hold&&!drag&&ReferenceEquals(source,view.Surface))
            {
                var overlay=view.GetVisualDescendants().OfType<PageTurnOverlay>().Single();
                WaitUntil(()=>view.IsTurning&&overlay.ContentReady);
                Check(overlay.TurnsLeft==(button==MouseButton.Left)&&overlay.CurrentLeft.Image is not null&&overlay.IncomingLeft is not null,
                    $"TXT {button} short click prepares both frames through the shared animation");
                var layer=(Control)typeof(TextReaderView).GetField("textTurnLayer",flags)!.GetValue(view)!;
                byte[] Frame(double phase)
                {
                    overlay.Progress=phase;using var image=new RenderTargetBitmap(PixelSize.FromSize(layer.Bounds.Size,1));image.Render(layer);
                    using var stream=new MemoryStream();image.Save(stream);return SHA256.HashData(stream.ToArray());
                }
                Check(!Frame(.25).SequenceEqual(Frame(.75)),$"TXT {button} animation actually changes rendered pixels between its two halves");
            }
            pointer.Capture(null);
            Ready();
        }
        var finalAppearance=new TextAppearanceSettings(Font:"Arial",Size:27,LetterSpacing:1.8m,LineSpacing:2m);
        try
        {
            window.Show();Pump((Task)Call("OpenFilePath",file)!,30000);Ready();
            Check(view.Surface.Appearance==settings.Load(),"The production reader starts with the shared saved TXT typography");
            var height=view.Surface.Bounds.Height;var totalBeforeStatus=view.Surface.TotalPages;
            var status=window.FindControl<TextBlock>("StatusText")!;var oldStatus=status.Text;status.Text=new string('长',300);
            Layout(window,window.ClientSize.Width,window.ClientSize.Height);Pump(Task.Delay(350));
            Check(view.Surface.Bounds.Height==height&&view.Surface.TotalPages==totalBeforeStatus,"Long reader status messages cannot resize paper or restart completed counting");status.Text=oldStatus;
            window.FindControl<TabControl>("SidebarTabs")!.SelectedIndex=2;Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            WaitUntil(()=>window.FindControl<Button>("TextBookmarkButton")!.IsEnabled);
            var reader=window.FindControl<Grid>("ReaderArea")!;
            Pump(view.JumpToPageAsync(3));Ready();var mousePage=view.Surface.CurrentPage;
            panel.List.Focus();Mouse(MouseButton.Left);Check(view.Surface.IsKeyboardFocusWithin&&view.Surface.CurrentPage==mousePage+(view.Wide?2:1),"TXT left click turns forward through the shared page animation");
            Mouse(MouseButton.Right);Check(view.Surface.CurrentPage==mousePage&&reader.ContextMenu?.IsOpen!=true,"TXT short right click turns back without a context menu");
            Mouse(MouseButton.Right,true);Check(view.Surface.CurrentPage==mousePage&&reader.ContextMenu?.IsOpen==true
                &&!window.FindControl<ReadingHoldIndicator>("ReadingHoldProgress")!.IsVisible,"TXT right hold opens its book menu and releasing does not turn the page");
            reader.ContextMenu!.Close();reader.ContextMenu=null;
            Mouse(MouseButton.Right,true,true);Check(view.Surface.CurrentPage==mousePage&&reader.ContextMenu?.IsOpen!=true,"TXT dragging cancels both a held context menu and page turn");
            Mouse(MouseButton.Left,source:window.FindControl<Button>("TextBookmarkButton")!);
            Check(view.Surface.CurrentPage==mousePage,"Reading-area toolbar buttons do not trigger TXT page turns");
            Pump(view.JumpToPageAsync(67));Ready();var total=view.Surface.TotalPages!.Value;
            Check(view.Surface.CurrentPage==67&&window.FindControl<TextBlock>("PageNumberText")!.Text!.Contains(" / "+total)
                &&window.FindControl<TextBox>("PageJumpInput")! is {Width:44,Watermark:"页码",Text:"67"},"The original footer shows numbered pages, total and a numeric jump input");
            window.FindControl<Button>("TextBookmarkButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(()=>panel.Items.Count==1&&window.FindControl<Button>("TextBookmarkButton")!.IsEnabled);
            Layout(window,window.ClientSize.Width,window.ClientSize.Height);var bookmark=panel.Items.Single();
            Check(bookmark.Name==bookmark.Anchor.SuggestedName()&&bookmark.Name.EndsWith('%')&&Badge()=="67"
                &&panel.List.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text=="1、"+bookmark.Name),"A new bookmark shows its ordinal, percentage title and grey physical page number");
            Snapshot("percentage-title-page67.png");
            Check(panel.List.GetVisualDescendants().OfType<Control>().All(c=>ToolTip.GetTip(c) is null)
                &&ToolTip.GetTip(window.FindControl<Button>("TextBookmarkButton")!) is null,"Bookmarks and the bookmark icon have no hover tooltip");
            var originalAnchor=bookmark.Anchor;
            view.SetAppearance(finalAppearance);
            Check(view.Surface.TotalPages is null&&window.FindControl<TextBlock>("PageNumberText")!.Text!.Contains("计算中")&&Badge()=="…",
                "Typography changes immediately invalidate both footer totals and bookmark page badges");
            Ready();Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            var updated=view.Surface.PageNumberAt(originalAnchor.Position);
            Check(view.Surface.TotalPages>total&&updated!=67&&Badge()==updated?.ToString()&&panel.Items.Single().Anchor==originalAnchor,
                "New typography recalculates bookmark pages and total without changing the original anchor");
            Snapshot("percentage-title-reflowed.png");
            var jump=window.FindControl<TextBox>("PageJumpInput")!;jump.Text="3";Call("JumpPageClick",null,new RoutedEventArgs());
            WaitUntil(()=>!view.Surface.IsLoading&&view.Surface.CurrentPage==3);
            Check(true,"The restored page-number input jumps to its numbered page");
            jump.Text="999999999";Call("JumpPageClick",null,new RoutedEventArgs());
            Check(window.FindControl<TextBlock>("PageJumpError")!.IsVisible,"Page-number input rejects values beyond the newly computed total");
            var oldPage=updated;view.Height=520;Layout(window,window.ClientSize.Width,window.ClientSize.Height);Ready();
            Check(view.Surface.PageNumberAt(originalAnchor.Position)!=oldPage&&Badge()==view.Surface.PageNumberAt(originalAnchor.Position)?.ToString(),
                "Resizing the reading area updates bookmark page badges automatically");
            view.Height=double.NaN;Layout(window,window.ClientSize.Width,window.ClientSize.Height);Ready();
            Check(view.Surface.PageNumberAt(originalAnchor.Position)==oldPage,"Restoring identical paper geometry reproduces the original page number");
            Pump((Task)typeof(MainWindow).GetMethod("JumpTextBookmarkAsync",flags)!.Invoke(window,[bookmark])!);Ready();
            var visible=view.Surface.PageRanges!.Value;
            Check(visible.LeftStart<=originalAnchor.Position&&originalAnchor.Position<visible.RightEnd,"A bookmark opens its canonical page even when its character is inside that page");
            for(var i=0;i<10;i++)view.SetAppearance(finalAppearance with{Size=20+i});
            view.SetAppearance(finalAppearance);Ready();
            Check(Badge()==view.Surface.PageNumberAt(originalAnchor.Position)?.ToString(),"Rapid successive settings publish only the final layout's page numbers");
            Pump(view.JumpToPageAsync(1));Ready();var first=view.Surface.PageRanges!.Value;
            Pump(view.TurnAsync(1));Ready();var next=view.Surface.PageRanges!.Value;
            Check(next.LeftStart==(view.Wide?first.RightEnd:first.LeftEnd),"Numbered turns keep source text continuous across visible spreads");
            Pump(view.TurnAsync(-1));Ready();Check(view.Surface.PageRanges==first,"Numbered backward turns return to exactly the same page boundaries");
            Call("PageLayoutClick",null,new RoutedEventArgs());Ready();
            Pump(view.JumpToPageAsync(68));Ready();
            Check(view.Wide&&view.Surface.CurrentPage==67&&view.Surface.LastVisiblePage==68
                &&window.FindControl<TextBlock>("PageNumberText")!.Text!.Contains("67–68 / "),"Double-page jumps show the canonical pair and both physical page numbers");
            Mouse(MouseButton.Left);Check(view.Surface.CurrentPage==69,"TXT double-page left click advances one complete pair");
            Mouse(MouseButton.Right);Check(view.Surface.CurrentPage==67,"TXT double-page right click returns one complete pair");
            var end=view.Surface.TotalPages!.Value;Pump(view.JumpToPageAsync(end));Ready();
            Check(view.Surface.LastVisiblePage==end&&!view.Surface.CanTurnNext,"The final numbered spread ends at the true final page");
            var tail=view.Surface.PageRanges;Pump(view.JumpAsync(100));Ready();
            Check(view.Surface.PageRanges==tail,"End navigation and numbered jumps share exactly the same final spread");
            Call("PageLayoutClick",null,new RoutedEventArgs());Ready();
            Pump((Task)Call("RenameTextBookmarkAsync",bookmark,"保留我的名称")!);Ready();
            view.SetAppearance(finalAppearance with{Size=28});Ready();
            Check(panel.Items.Single().Name=="保留我的名称","Re-pagination preserves names explicitly supplied by the reader");
            view.SetAppearance(finalAppearance);Ready();
            using(var image=new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1)))
            {window.Opacity=1;image.Render(window);image.Save(Path.Combine(fixture,"numbered-footer-bookmarks.png"));window.Opacity=0;}
            Pump((Task)Call("OpenFilePath",other)!,30000);Ready();
            Check(view.Surface.Appearance==finalAppearance&&panel.Items.Count==0,"A different TXT uses the same typography with its own page table and bookmarks");
            Check(SHA256.HashData(File.ReadAllBytes(file)).SequenceEqual(hash),"Global preferences, counting and bookmark updates do not edit the source book");
        }
        finally{window.Close();}
        // Closing immediately after changing a value must flush the final preference.
        var reopened=Create();var reopenedView=reopened.FindControl<TextReaderView>("TextView")!;
        try
        {
            reopened.Show();
            Check(reopenedView.Surface.Appearance==finalAppearance,"A new reader window restores the shared TXT settings");
            reopenedView.SetAppearance(finalAppearance with{Size=31});
        }
        finally{reopened.Close();}
        Check(new TextAppearanceSettingsStore(Path.Combine(fixture,"appearance.json")).Load().Size==31,"Closing without a debounce delay still saves the final typography");
    }
}
