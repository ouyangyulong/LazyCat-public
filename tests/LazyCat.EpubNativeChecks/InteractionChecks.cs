using LazyCat.Services;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;

public partial class DesktopChecks
{
    private static async Task InteractionChecks(MainWindow window,EpubReaderView epub,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        object? Call(string method,params object?[] args)=>typeof(MainWindow).GetMethod(method,flags)!.Invoke(window,args);
        async Task Wait(Func<bool> done,string name){for(var i=0;i<4000;i++){if(done())return;await Task.Delay(5);}throw new Exception("Interaction timeout: "+name);}
        var book=Program.Fixture("interaction");var other=Program.Fixture("interaction-other");
        await (Task)Call("OpenFilePath",book)!;await epub.SetWideAsync(false);await epub.JumpPageAsync(0);
        await Wait(()=>epub.TotalPages is >1&&!epub.Interaction.Formatting,"initial EPUB");
        Program.Check(await web().InvokeReadingScript("'中文\\n\\\"ready\\\"'")=="中文\n\"ready\"",
            "Native script values preserve Unicode, newlines and embedded quotes across engines");
        Program.Check(await web().InvokeReadingScript("JSON.stringify({label:'05',ready:true})")=="{\"label\":\"05\",\"ready\":true}",
            "Native script values decode only the engine envelope, retaining serialized page state");
        // WK preserves the SDK's literal null string. WebView2's JSON envelope
        // exposes actual null; a string containing "null" must stay a string.
        var nativeNull=await web().InvokeReadingScript("null");
        Program.Check(await web().InvokeReadingScript("true")=="true"&&await web().InvokeReadingScript("42")=="42"
            &&nativeNull==(OperatingSystem.IsMacOS()?"null":null)
            &&await web().InvokeReadingScript("'null'")=="null",
            "Native script booleans, numbers, null and literal text preserve their platform contract");
        var tree=window.FindControl<TreeView>("DocumentContentsTree")!;
        var row=((IEnumerable<MainWindow.DocumentContentsItem>)tree.ItemsSource!).First();
        var originalAppearance=epub.Appearance;var document=epub.Document;
        var turn=epub.TurnFromPointerAsync(1);
        Program.Check(epub.Interaction.Turning,"EPUB locks conflicts as soon as a relative command is accepted");
        epub.SetAppearance(originalAppearance with{Size=30});await epub.SetWideAsync(true);
        Call("NavigateToContentsItem",row);Call("PageLayoutClick",null,new RoutedEventArgs());Call("TextAppearanceClick",null,new RoutedEventArgs());
        Call("ShowFolderView");await (Task)Call("OpenFilePath",other)!;
        Program.Check(epub.Appearance==originalAppearance&&!epub.Wide&&ReferenceEquals(epub.Document,document)&&window.IsVisible,
            "Turning rejects appearance, layout, TOC and source switching");
        Program.Check(!window.FindControl<Button>("SidebarSettingsButton")!.IsHitTestVisible&&!window.FindControl<Button>("PageLayoutButton")!.IsHitTestVisible&&!tree.IsHitTestVisible&&window.FindControl<MenuItem>("ExitMenu")!.IsEnabled,
            "Conflicting EPUB controls reject pointer input while Exit stays available");
        await Task.WhenAll(turn,epub.TurnFromPointerAsync(1));
        Program.Check(epub.PageIndex==2&&epub.ChapterIndex==0&&!epub.Interaction.Turning,
            "Repeated relative clicks remain accepted; rejected commands are not replayed");
        Program.Check(window.FindControl<Button>("SidebarSettingsButton")!.IsEnabled&&window.FindControl<Button>("SidebarSettingsButton")!.IsHitTestVisible&&tree.IsEnabled&&tree.IsHitTestVisible&&window.FindControl<MenuItem>("ExitMenu")!.IsEnabled,
            "Idle EPUB automatically restores conflicting controls");
        await web().InvokeReadingScript("window.__interactionReady=window.__lazycatPages.ready;window.__interactionRelease=false;window.__lazycatPages.ready=()=>window.__interactionRelease&&window.__interactionReady();true");
        Call("TextAppearanceClick",null,new RoutedEventArgs());
        var popup=TypographyWindow(window);
        epub.SetAppearance(epub.Appearance with{Size=24});popup.Close();
        await Task.Delay(70);
        Program.Check(epub.Interaction.Formatting,"Closing appearance UI retains the lock while visible-page reflow is pending");
        var position=epub.PageIndex;var chapter=epub.ChapterIndex;
        await epub.TurnAsync(1);await epub.NavigateAsync(1);Call("NavigateToContentsItem",row);
        await web().InvokeReadingScript("document.body.dispatchEvent(new KeyboardEvent('keydown',{bubbles:true,cancelable:true,key:'PageDown'}));document.body.dispatchEvent(new KeyboardEvent('keydown',{bubbles:true,cancelable:true,key:'Escape'}));true");
        await (Task)Call("OpenFilePath",other)!;window.Close();await Task.Delay(40);
        Program.Check(ReferenceEquals(epub.Document,document)&&epub.ChapterIndex==chapter&&window.IsVisible&&!epub.Interaction.Turning,
            "Appearance reflow rejects API/native-key turns, TOC, source switching and exit");
        await web().InvokeReadingScript("window.__interactionRelease=true;window.__lazycatPages.ready=window.__interactionReady;true");
        await Wait(()=>!epub.Interaction.Formatting,"EPUB reflow release");
        var settled=epub.PageIndex;await Task.Delay(150);
        Program.Check(epub.PageIndex==settled&&epub.ChapterIndex==chapter,"Rejected font-edit commands never run later after unlocking");
        await epub.TurnAsync(1);Program.Check(epub.PageIndex>settled,"A fresh page command works after reflow completes");
        var notices=new List<string>();void Notice(string message)=>notices.Add(message);epub.Notice+=Notice;
        await web().InvokeReadingScript("window.__lazycatPages.ready=()=>false;true");
        epub.SetAppearance(epub.Appearance with{Size=25});
        await Wait(()=>!epub.Interaction.Formatting,"failed EPUB reflow releases lock");
        epub.Notice-=Notice;
        Program.Check(epub.Interaction.CanLeave&&epub.CanRetryPage&&notices.Count==0,"A visible-page readiness timeout silently offers retry and releases the interaction lock");
        await web().InvokeReadingScript("window.__lazycatPages.ready=window.__interactionReady;true");
        epub.SetAppearance(epub.Appearance with{Size=24});await Wait(()=>!epub.Interaction.Formatting,"recovery after timeout");

        var textPath=Path.Combine(Program.Root,"interaction.txt");
        File.WriteAllText(textPath,string.Concat(Enumerable.Range(0,3000).Select(i=>$"第 {i} 段，阅读操作互斥与正文分页检查。Testing continuous reading.\n")));
        await (Task)Call("OpenFilePath",textPath)!;
        var text=window.FindControl<TextReaderView>("TextView")!;
        await Wait(()=>text.Surface.TotalPages is >5&&!text.Surface.IsLoading&&!text.Interaction.Formatting,"initial TXT");
        await text.JumpToPageAsync(1);var textDocument=text.Document;var style=text.Surface.Appearance;
        var moving=text.TurnAsync(1);
        Program.Check(text.Interaction.Turning,"TXT locks before preparation and snapshot generation");
        text.SetAppearance(style with{Size=32});text.SetWide(!text.Wide);await text.JumpToPageAsync(8);
        Call("ShowFolderView");await (Task)Call("OpenFilePath",other)!;
        Program.Check(ReferenceEquals(text.Document,textDocument)&&text.Surface.Appearance==style&&window.IsVisible,
            "TXT turns reject reformatting, absolute jumps and source switching");
        await Task.WhenAll(moving,text.TurnAsync(1));
        Program.Check(text.Surface.CurrentPage==3&&!text.Interaction.Turning,"TXT preserves accepted continuous turns without replaying the rejected jump");
        Call("TextAppearanceClick",null,new RoutedEventArgs());
        popup=TypographyWindow(window);
        text.SetAppearance(text.Surface.Appearance with{Size=23});
        await text.TurnAsync(1);await text.JumpToPageAsync(9);Call("ShowFolderView");window.Close();
        Program.Check(text.Interaction.Formatting&&ReferenceEquals(text.Document,textDocument)&&window.IsVisible&&!text.Interaction.Turning,
            "TXT appearance editing rejects page navigation and exit while accepting the edit");
        Program.Check(!window.FindControl<Button>("PageJumpButton")!.IsHitTestVisible&&!window.FindControl<MenuItem>("NextPageMenu")!.IsEnabled,
            "TXT font editing blocks numeric pointer input and relative navigation commands");
        popup.Close();await Wait(()=>!text.Interaction.Formatting&&!text.Surface.IsLoading,"TXT reflow release");
        await Wait(()=>text.Surface.TotalPages is >5,"TXT new count");
        await text.JumpToPageAsync(1);await text.TurnAsync(1);
        Program.Check(text.Surface.CurrentPage==2&&text.Surface.Appearance.Size==23,"TXT restores fresh navigation after visible typography settles");
        Call("ShowFolderView");Program.Check(text.Document is null,"Leaving is allowed after foreground work finishes");

        var textCloseWindow=new MainWindow(new LazyCat.Core.RecentFilesStore(Path.Combine(Program.Root,"text-close.json")));
        textCloseWindow.Show();
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(textCloseWindow,[textPath])!;
        var closingText=textCloseWindow.FindControl<TextReaderView>("TextView")!;
        await Wait(()=>closingText.Surface.TotalPages is >5&&!closingText.Interaction.Formatting,"TXT close fixture");
        var textTurn=closingText.TurnAsync(1);
        Program.Check(closingText.Interaction.Turning,"TXT close fixture has pending foreground work");
        textCloseWindow.Close();
        await textTurn.WaitAsync(TimeSpan.FromSeconds(3));
        Program.Check(!textCloseWindow.IsVisible&&closingText.Document is null&&!closingText.Interaction.Turning,
            "Closing a window during a TXT turn cancels the turn and closes the reader");

        var epubCloseWindow=new MainWindow(new LazyCat.Core.RecentFilesStore(Path.Combine(Program.Root,"epub-close.json")));
        epubCloseWindow.Show();
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(epubCloseWindow,[book])!;
        var closingEpub=epubCloseWindow.FindControl<EpubReaderView>("EpubView")!;
        await closingEpub.SetWideAsync(false);await closingEpub.JumpPageAsync(0);
        closingEpub.TurnAnimationEnabled=false;
        var closingWeb=closingEpub.GetVisualDescendants().OfType<NativeWebView>().Single(view=>view.Name=="EpubPrimary");
        await closingWeb.InvokeReadingScript("window.__lazycatPages.ready=()=>false;true");
        var blocked=closingEpub.TurnAsync(1);
        await Wait(()=>closingEpub.PageIndex==1&&closingEpub.Interaction.Turning,"EPUB waiting on native page readiness");
        epubCloseWindow.FindControl<MenuItem>("ExitMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await blocked.WaitAsync(TimeSpan.FromSeconds(3));
        Program.Check(!epubCloseWindow.IsVisible&&closingEpub.Document is null&&!closingEpub.Interaction.Turning,
            "Exit closes EPUB while its native page is still unready and cancels the turn");
    }
}
