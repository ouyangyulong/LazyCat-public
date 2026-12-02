using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckTextBookmarks(string fixture,string? realBook)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var context=string.Concat(Enumerable.Repeat("A😀e\u0301👩‍🚀𠮷",10));
        Check(StringInfo.ParseCombiningCharacters(context).Length==50,"Bookmark character counts use complete text elements including joined emoji and accents");
        var prefix="书籍开头\r\n"+context;var source=prefix+"锚"+context+"\r\n书籍末尾终";
        foreach(var encoding in new Encoding[]{new UTF8Encoding(false),new UTF8Encoding(true),Encoding.Unicode,Encoding.BigEndianUnicode,
            new UTF32Encoding(false,true),new UTF32Encoding(true,true),Encoding.GetEncoding("gb18030")})
        {
            var file=Path.Combine(fixture,$"anchor-{encoding.WebName}-{encoding.GetPreamble().Length}.txt");File.WriteAllText(file,source,encoding);
            var opening=TextDocument.OpenAsync(file,"auto",default);Pump(opening);using var doc=opening.Result;
            var capture=doc.CaptureBookmarkAsync(doc.PreambleBytes+encoding.GetByteCount(prefix));Pump(capture);var anchor=capture.Result!;
            Check(anchor.Before==context&&anchor.Character=="锚"&&anchor.After==context,
                "Captures exact original text, fifty complete characters each side: "+encoding.WebName);
            var emoji=doc.CaptureBookmarkAsync(doc.PreambleBytes+encoding.GetByteCount("书籍开头\r\nA😀e\u0301"));Pump(emoji);
            Check(emoji.Result is {Character:"👩‍🚀"},"The locked first character retains its complete joined emoji: "+encoding.WebName);
            var resolve=doc.ResolveBookmarkAsync(anchor);Pump(resolve);
            Check(resolve.Result.Position==anchor.Position&&!resolve.Result.Searched,"Unchanged source verifies the saved byte location without a full search: "+encoding.WebName);
            var first=doc.CaptureBookmarkAsync(doc.PreambleBytes);Pump(first);
            Check(first.Result is {Before:""}&&first.Result.Percent==0&&StringInfo.ParseCombiningCharacters(first.Result.After).Length==50,
                "LazyCat-start context is clipped and progress excludes its encoding preamble: "+encoding.WebName);
            var last=doc.CaptureBookmarkAsync(doc.Length-encoding.GetByteCount("终"));Pump(last);
            Check(last.Result is {Character:"终",After:""}&&StringInfo.ParseCombiningCharacters(last.Result.Before).Length==50,
                "LazyCat-end context is clipped without padding or invalid text: "+encoding.WebName);
        }
        var changing=Path.Combine(fixture,"changing.txt");File.WriteAllText(changing,source,new UTF8Encoding(false));
        TextBookmarkAnchor saved;
        var start=TextDocument.OpenAsync(changing,"auto",default);Pump(start);
        using(var doc=start.Result){var capture=doc.CaptureBookmarkAsync(Encoding.UTF8.GetByteCount(prefix));Pump(capture);saved=capture.Result!;}
        const string inserted="新增前言😀\r\n";File.WriteAllText(changing,inserted+source,new UTF8Encoding(false));
        var changed=TextDocument.OpenAsync(changing,"auto",default);Pump(changed);
        using(var doc=changed.Result)
        {
            var find=doc.ResolveBookmarkAsync(saved);Pump(find);
            Check(find.Result.Searched&&find.Result.Position==saved.Position+Encoding.UTF8.GetByteCount(inserted),"Unique context relocates the original anchor after text is inserted before it");
            using var cancel=new CancellationTokenSource();cancel.Cancel();
            var canceled=doc.ResolveBookmarkAsync(saved,cancel.Token);
            try{Pump(canceled);throw new Exception("Ignored bookmark cancellation");}catch(OperationCanceledException){Check(true,"Bookmark context search honors cancellation");}
        }
        File.WriteAllText(changing,source,Encoding.Unicode);
        var recoded=TextDocument.OpenAsync(changing,"auto",default);Pump(recoded);
        using(var doc=recoded.Result)
        {
            var found=doc.ResolveBookmarkAsync(saved);Pump(found);
            Check(found.Result.Position==doc.PreambleBytes+Encoding.Unicode.GetByteCount(prefix)&&found.Result.Searched,
                "Context relocation also works after a real file encoding change");
        }
        File.WriteAllText(changing,source.Replace("锚","改",StringComparison.Ordinal),new UTF8Encoding(false));
        var missing=TextDocument.OpenAsync(changing,"auto",default);Pump(missing);
        using(var doc=missing.Result){var find=doc.ResolveBookmarkAsync(saved);Pump(find);Check(find.Result.Position is null&&!find.Result.Ambiguous,"Changed anchor text reports no match instead of guessing a page");}
        var repeated=Path.Combine(fixture,"repeated.txt");File.WriteAllText(repeated,new string('汉',5000),new UTF8Encoding(false));
        var repeatOpen=TextDocument.OpenAsync(repeated,"auto",default);Pump(repeatOpen);TextBookmarkAnchor repeatAnchor;
        using(var doc=repeatOpen.Result)
        {
            var capture=doc.CaptureBookmarkAsync(3000);Pump(capture);repeatAnchor=capture.Result!;
            var find=doc.ResolveBookmarkAsync(repeatAnchor);Pump(find);
            Check(find.Result.Position==3000&&!find.Result.Searched,"Repeated passages keep the exact saved occurrence when the source is unchanged");
        }
        File.AppendAllText(repeated,"changed");var repeatChanged=TextDocument.OpenAsync(repeated,"auto",default);Pump(repeatChanged);
        using(var doc=repeatChanged.Result){var find=doc.ResolveBookmarkAsync(repeatAnchor);Pump(find);Check(find.Result.Ambiguous&&find.Result.Position is null,"Changed sources with multiple full-context matches never silently choose the first one");}
        var empty=Path.Combine(fixture,"empty.txt");File.WriteAllText(empty,"");var emptyOpen=TextDocument.OpenAsync(empty,"auto",default);Pump(emptyOpen);
        using(var doc=emptyOpen.Result){var capture=doc.CaptureBookmarkAsync(0);Pump(capture);Check(capture.Result is null,"Empty TXT has no bookmarkable character");}

        var storePath=Path.Combine(fixture,"store.json");var store=new TextBookmarksStore(storePath);
        var add=store.AddAsync(changing,saved);Pump(add);var firstId=add.Result.Bookmark.Id;
        var duplicate=store.AddAsync(changing,saved);Pump(duplicate);
        Check(add.Result.Added&&!duplicate.Result.Added&&duplicate.Result.Bookmark.Id==firstId,"Adding the same source position selects the existing bookmark");
        var rename=store.RenameAsync(changing,firstId,"自定义书签😀");Pump(rename);
        var reloaded=new TextBookmarksStore(storePath).ReadAsync(changing);Pump(reloaded);
        Check(reloaded.Result.Single() is {Name:"自定义书签😀"} bookmark&&bookmark.Anchor==saved,"Renamed bookmarks persist with their exact context and anchor");
        var other=Path.Combine(fixture,"other.txt");var parallel=Task.WhenAll(new TextBookmarksStore(storePath).AddAsync(other,saved),new TextBookmarksStore(storePath).AddAsync(changing,saved with{Position=saved.Position+3}));Pump(parallel);
        var books=Task.WhenAll(store.ReadAsync(other),store.ReadAsync(changing));Pump(books);
        Check(books.Result[0].Count==1&&books.Result[1].Count==2,"Independent store instances retain concurrent writes and isolate books");
        var moved=Path.Combine(fixture,"moved.txt");Pump(store.ApplyPathChangeAsync(changing,moved,false));
        var moveResult=Task.WhenAll(store.ReadAsync(changing),store.ReadAsync(moved));Pump(moveResult);
        Check(moveResult.Result[0].Count==0&&moveResult.Result[1].Count==2,"Application path changes migrate bookmark metadata without touching a book");
        Pump(store.ApplyPathChangeAsync(moved,null,false));var retained=store.ReadAsync(moved);Pump(retained);
        Check(retained.Result.Count==2,"Deleting the source book does not silently delete its bookmark metadata");
        Pump(store.DeleteAsync(moved,firstId));var afterDelete=new TextBookmarksStore(storePath).ReadAsync(moved);Pump(afterDelete);
        Check(afterDelete.Result.Count==1&&afterDelete.Result[0].Id!=firstId,"Deleting a bookmark persists independently of the original text");
        var corrupt=Path.Combine(fixture,"corrupt.json");File.WriteAllText(corrupt,"{broken");var corruptBytes=File.ReadAllBytes(corrupt);
        var refusal=new TextBookmarksStore(corrupt).AddAsync(other,saved);
        try{Pump(refusal);throw new Exception("Corrupt store was overwritten");}catch(System.Text.Json.JsonException){Check(File.ReadAllBytes(corrupt).SequenceEqual(corruptBytes),"Unreadable bookmark data is not overwritten with an empty store");}
        var sourceHash=SHA256.HashData(File.ReadAllBytes(changing));var unsafeStore=new TextBookmarksStore(changing).AddAsync(changing,saved);
        try{Pump(unsafeStore);throw new Exception("Source configured as bookmark storage");}
        catch(InvalidOperationException)when(unsafeStore.IsFaulted)
        {Check(SHA256.HashData(File.ReadAllBytes(changing)).SequenceEqual(sourceHash),"Misconfigured bookmark storage refuses to overwrite the original text");}
        CheckTextBookmarksUi(fixture);
        if(realBook is not null)
        {
            byte[] Hash(){using var input=File.OpenRead(realBook);return SHA256.HashData(input);}
            var original=Hash();var real=TextDocument.OpenAsync(realBook,"auto",default);Pump(real);
            using(var doc=real.Result)
            {
                var capture=doc.CaptureBookmarkAsync(doc.PositionAt(63.25));Pump(capture,30000);var anchor=capture.Result!;
                var find=doc.ResolveBookmarkAsync(anchor);Pump(find,30000);
                Check(find.Result.Position==anchor.Position&&!find.Result.Searched&&doc.IndexedBytes<65536,
                    "Real large TXT bookmark capture and return stay bounded without full-file indexing");
            }
            Check(Hash().SequenceEqual(original),"User's real TXT remains byte-for-byte unchanged after bookmark operations");
        }
    }

    private static void CheckTextBookmarksUi(string fixture)
    {
        var file=Path.Combine(fixture,"ui.txt");var text=string.Concat(Enumerable.Range(0,2500).Select(i=>$"第{i:D5}段：文字定位 中文 English 😀e\u0301，书签在改字体后仍指向同一处。\r\n"));
        File.WriteAllText(file,text,new UTF8Encoding(false));var hash=SHA256.HashData(File.ReadAllBytes(file));
        var persistence=new TextBookmarksStore(Path.Combine(fixture,"ui-bookmarks.json"));
        var window=new MainWindow(new RecentFilesStore(Path.Combine(fixture,"ui-recent.json")),textBookmarks:persistence,locationProvider:()=>[])
            {ShowInTaskbar=false,Opacity=0,Position=new PixelPoint(-20000,-20000),Width=1700,Height=1000};
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        object? Call(string name,params object?[] args)=>typeof(MainWindow).GetMethod(name,flags)!.Invoke(window,args);
        var panel=(TextBookmarksPanel)typeof(MainWindow).GetField("textBookmarksPanel",flags)!.GetValue(window)!;
        var view=window.FindControl<TextReaderView>("TextView")!;
        var add=window.FindControl<Button>("TextBookmarkButton")!;
        var glyph=window.FindControl<Avalonia.Controls.Shapes.Path>("TextBookmarkGlyph")!;
        bool Marked()=>glyph.Fill is ISolidColorBrush brush&&brush.Color==Colors.Crimson;
        void Ready()
        {
            try{WaitUntil(()=>(add.IsEnabled&&!view.Surface.IsLoading&&!view.IsTurning&&view.Surface.TotalPages is not null)||view.Surface.PageCountError is not null,60000);}
            catch(TimeoutException){throw new Exception($"Bookmark ready timeout: button={add.IsEnabled}, loading={view.Surface.IsLoading}, turning={view.IsTurning}, total={view.Surface.TotalPages}, progress={view.Surface.PageCountProgress}, stage={typeof(TextReadingSurface).GetProperty("PageCountStage",flags)!.GetValue(view.Surface)}, document={view.Document?.SourcePath}");}
            if(view.Surface.PageCountError is { } error)throw new Exception("Bookmark readiness failed: "+error);
        }
        bool Visible(long p)=>view.Surface.PageRanges is { } r&&r.LeftStart<=p&&p<r.RightEnd;
        TextBookmark[] Items()=>panel.List.Items.Cast<TextBookmark>().ToArray();
        void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void JumpRow(TextBookmark target)
        {
            panel.List.ScrollIntoView(Items().Single(b=>b.Id==target.Id));Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            var row=(ListBoxItem)panel.List.ContainerFromItem(Items().Single(b=>b.Id==target.Id))!;
            var point=row.TranslatePoint(new Point(10,10),window)!.Value;
            var pointer=new Avalonia.Input.Pointer(777,PointerType.Mouse,true);
            row.RaiseEvent(new PointerPressedEventArgs(row,pointer,window,point,0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1));
            // The container consumes native releases; exercise that route instead
            // of dispatching an unhandled release directly to the template label.
            row.RaiseEvent(new PointerReleasedEventArgs(row,pointer,window,point,1,
                new PointerPointProperties(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left){Handled=true});
            Ready();
        }
        ContextMenu OpenMenu(TextBookmark target)
        {
            panel.List.ScrollIntoView(Items().Single(b=>b.Id==target.Id));Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            var row=(ListBoxItem)panel.List.ContainerFromItem(Items().Single(b=>b.Id==target.Id))!;
            var point=row.TranslatePoint(new Point(10,10),window)!.Value;
            var pointer=new Avalonia.Input.Pointer(778,PointerType.Mouse,true);
            row.RaiseEvent(new PointerPressedEventArgs(row,pointer,window,point,0,
                new PointerPointProperties(RawInputModifiers.RightMouseButton,PointerUpdateKind.RightButtonPressed),KeyModifiers.None,1));
            row.RaiseEvent(new PointerReleasedEventArgs(row,pointer,window,point,1,
                new PointerPointProperties(RawInputModifiers.None,PointerUpdateKind.RightButtonReleased),KeyModifiers.None,MouseButton.Right){Handled=true});
            var menu=panel.List.ContextMenu!;
            Check(menu.IsOpen&&menu.Items.Cast<MenuItem>().Select(i=>i.Header as string).SequenceEqual(new[]{"重命名","删除"}),
                "A right click opens exactly Rename and Delete even when the row consumed release");
            return menu;
        }
        void MenuCommand(TextBookmark target,string title)
        {
            var menu=OpenMenu(target);menu.Items.Cast<MenuItem>().Single(i=>i.Header as string==title).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));menu.Close();
        }
        try
        {
            window.Show();Pump((Task)Call("OpenFilePath",file)!,30000);window.FindControl<TabControl>("SidebarTabs")!.SelectedIndex=2;Ready();
            Check(add.IsVisible&&!Marked()&&!panel.GetVisualDescendants().OfType<Button>().Any()
                &&!panel.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Text?.Contains("打开 TXT")==true||t.Name=="TextBookmarksNotice"),
                "The empty sidebar has no buttons or guidance and the reading icon starts neutral");
            var firstPosition=view.Surface.Position;var clicks=0;add.Click+=(_,_)=>clicks++;Click(add);
            try{WaitUntil(()=>Items().Length==1&&add.IsEnabled,30000);}
            catch(TimeoutException){throw new Exception($"Add timeout: clicks={clicks}, busy={typeof(MainWindow).GetField("bookmarksBusy",flags)!.GetValue(window)}, loaded={typeof(MainWindow).GetField("bookmarksLoaded",flags)!.GetValue(window)}, enabled={add.IsEnabled}, count={Items().Length}, status={window.FindControl<TextBlock>("StatusText")!.Text}");}
            var first=Items().Single();
            Check(first.Anchor.Position==firstPosition&&first.Anchor.Before==""&&StringInfo.ParseCombiningCharacters(first.Anchor.After).Length==50,
                "The reading-area bookmark icon locks the current page's first original character and fifty following characters");
            Check(Marked(),"The reading icon becomes red only after the bookmark is saved");
            Click(add);WaitUntil(()=>Items().Length==0&&add.IsEnabled);
            Check(!Marked(),"Clicking the red reading-area icon removes its current bookmark and resets it");
            Click(add);WaitUntil(()=>Items().Length==1&&add.IsEnabled);first=Items().Single();
            MenuCommand(first,"删除");WaitUntil(()=>Items().Length==0&&add.IsEnabled);
            Check(!Marked(),"Context-menu deletion also resets the reading icon to neutral");
            Click(add);WaitUntil(()=>Items().Length==1&&add.IsEnabled);first=Items().Single();
            Pump(view.JumpAsync(40));Ready();Check(!Marked(),"Leaving a bookmarked page resets the reading icon despite sidebar selection");var secondPosition=view.Surface.Position;Click(add);WaitUntil(()=>Items().Length==2&&add.IsEnabled);
            var second=Items().Single(b=>b.Id!=first.Id);Check(second.Anchor.Position==secondPosition&&StringInfo.ParseCombiningCharacters(second.Anchor.Before).Length==50,
                "A later page stores fifty original characters on both sides");
            MenuCommand(second,"重命名");
            Check(panel.RenameInput.IsKeyboardFocusWithin&&!panel.GetVisualDescendants().OfType<Button>().Any(),"Rename opens a focused text input with Enter/Escape and no sidebar buttons");
            panel.RenameInput.Text="我自己的书签";
            panel.RenameInput.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Enter});
            WaitUntil(()=>Items().Any(b=>b.Id==second.Id&&b.Name=="我自己的书签")&&add.IsEnabled);second=Items().Single(b=>b.Id==second.Id);
            Check(second.Name=="我自己的书签","Context-menu renaming commits through Enter without sidebar buttons");
            MenuCommand(second,"重命名");panel.RenameInput.Text="  ";panel.RenameInput.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Enter});
            Check(Items().Single(b=>b.Id==second.Id).Name=="我自己的书签","An empty bookmark name leaves the old name intact");
            panel.RenameInput.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Escape});
            panel.List.Focus();var position=view.Surface.Position;
            panel.List.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Home});Pump(Task.Delay(20));
            Check(view.Surface.Position==position,"Bookmark-list navigation keys do not turn or jump the TXT reader");
            panel.List.SelectedItem=second;panel.List.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.F2});
            panel.RenameInput.Text="不保存的名称";panel.RenameInput.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Escape});
            Check(Items().Single(b=>b.Id==second.Id).Name=="我自己的书签","Escape cancels a bookmark rename without changing persisted text");
            view.SetAppearance(new(){Size=30,LetterSpacing=1,LineSpacing=2});view.SetWide(true);Layout(window,window.ClientSize.Width,window.ClientSize.Height);Ready();
            Check(Marked(),"The current page keeps its red bookmark indicator through layout changes");
            Pump(view.JumpAsync(85));Ready();JumpRow(second);
            Check(Visible(second.Anchor.Position),
                "Clicking a bookmark after font, spacing and double-page changes returns to the locked source character");
            Check(Marked(),"Jumping to a bookmark turns the reading icon red after reflow");
            Pump(view.JumpAsync(85));Ready();JumpRow(second);
            Check(Visible(second.Anchor.Position),"A single repeated click on the already selected bookmark jumps again");
            Check(view.Surface.IsKeyboardFocusWithin,$"Bookmark navigation returns focus to the reader (focus={window.FocusManager?.GetFocusedElement()?.GetType().Name})");
            var keyboardStart=view.Surface.Position;
            view.Surface.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Right});
            WaitUntil(()=>!view.Surface.IsLoading&&!view.IsTurning&&view.Surface.Position>keyboardStart,30000);
            Check(true,"The first keyboard arrow after clicking a bookmark turns the page without a mouse click");
            JumpRow(second);
            var pendingJump=(Task)Call("JumpTextBookmarkAsync",second)!;
            var blockedDelete=new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Delete};window.RaiseEvent(blockedDelete);Pump(pendingJump);Ready();
            Check(blockedDelete.Handled&&File.Exists(file)&&Items().Length==2,"Delete during pending bookmark work is consumed instead of recycling the source book");
            window.RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark;Pump(Task.Delay(30));
            using(var dark=new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1)))
            {window.Opacity=1;dark.Render(window);dark.Save(Path.Combine(fixture,"bookmarks-dark.png"));window.Opacity=0;}
            window.RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Light;Pump(Task.Delay(30));
            using(var image=new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1)))
            {window.Opacity=1;image.Render(window);image.Save(Path.Combine(fixture,"bookmarks-sidebar.png"));window.Opacity=0;}
            var beforeMenu=view.Surface.Position;
            MenuCommand(first,"删除");WaitUntil(()=>Items().Length==1&&add.IsEnabled);
            Check(Items()[0].Id==second.Id&&File.Exists(file)&&view.Surface.Position==beforeMenu,"Right-click Delete targets its row, preserves the source and does not jump");
            Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            Check(panel.List.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.Name=="TextBookmarkTitle"&&t.Text=="1、我自己的书签"),
                "Deleting an earlier bookmark renumbers the remaining visible title");
            var positionBeforeReopen = view.Surface.Position;
            Call("ShowFolderView");Pump((Task)Call("OpenFilePath",file)!,30000);Ready();
            Check(Items() is [{Name:"我自己的书签"}],"Reopening a TXT reloads renamed bookmarks from disk");
            Check(view.Surface.Position == positionBeforeReopen && Visible(second.Anchor.Position) && Marked(),
                $"Reopening a TXT in this session restores its bookmarked page (previous byte {positionBeforeReopen}, current byte {view.Surface.Position}, bookmark byte {second.Anchor.Position})");
            Pump(view.JumpAsync(0));Ready();
            Check(view.Surface.Position == view.Document!.PreambleBytes && !Marked(),
                "Going to the unbookmarked first page clears the reading icon");
            JumpRow(Items().Single());
            Check(Visible(second.Anchor.Position)&&Marked(),"The first single click after reopening jumps and colours the icon red");
            Check(SHA256.HashData(File.ReadAllBytes(file)).SequenceEqual(hash),"Add, click, rename and delete leave original TXT bytes unchanged");
            var shifted="新增前言\r\n"+text;Call("ShowFolderView");File.WriteAllText(file,shifted,new UTF8Encoding(false));
            Pump((Task)Call("OpenFilePath",file)!,30000);Ready();var previous=Items().Single();JumpRow(previous);
            Check(Visible(previous.Anchor.Position+Encoding.UTF8.GetByteCount("新增前言\r\n")),"The real sidebar recovers a bookmark after a unique source shift");
            var current=persistence.ReadAsync(file);Pump(current);Check(current.Result.Single().Anchor.Position==previous.Anchor.Position+Encoding.UTF8.GetByteCount("新增前言\r\n"),"Recovered bookmark offsets are saved for the next fast return");
            Check(Items().Single().Anchor.Position==current.Result.Single().Anchor.Position,"A recovered sidebar item immediately uses its refreshed source anchor");
            var moved=Path.Combine(fixture,"ui-moved.txt");var beforeMove=SHA256.HashData(File.ReadAllBytes(file));
            Func<List<FileChange>,CancellationToken,Task> move=(changes,token)=>
            {token.ThrowIfCancellationRequested();File.Move(file,moved);changes.Add(new(file,moved,false));return Task.CompletedTask;};
            var operation=(Task<bool>)Call("RunFileChangesAsync",move,file)!;Pump(operation,30000);Ready();file=moved;
            Check(operation.Result&&view.Document?.SourcePath==moved&&Items() is [{Name:"我自己的书签"}]
                &&SHA256.HashData(File.ReadAllBytes(moved)).SequenceEqual(beforeMove),
                "The application's file-change pipeline moves bookmark metadata and restores the renamed TXT without changing its bytes");
            var late=(Task)Call("JumpTextBookmarkAsync",Items().Single())!;Call("ShowFolderView");Pump(late);
            Check(!add.IsVisible&&!add.IsEnabled&&Items().Length==0&&view.Document is null,"Leaving TXT cancels pending bookmark work and clears the list without republishing it");
        }
        finally{window.Close();}
        var reload=new TextBookmarksStore(Path.Combine(fixture,"ui-bookmarks.json")).ReadAsync(file);Pump(reload);
        Check(reload.Result is [{Name:"我自己的书签"}],"A fresh store after window close retains the bookmark name and anchor");
    }
}
