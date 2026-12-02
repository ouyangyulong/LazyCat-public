using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task FocusHandoffChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var failures=new List<string>();
        void Probe(bool ok,string name)
        {
            Console.WriteLine($"FOCUS_CHECK {ok} {name} (active={window.IsActive}, focus={window.FocusManager?.GetFocusedElement()?.GetType().Name}, reader={view.IsKeyboardFocusWithin})");
            if(ok)Program.Check(true,name);else failures.Add(name);
        }
        async Task Wait(Func<bool> done){for(var i=0;i<2000;i++){if(done())return;await Task.Delay(10);}throw new TimeoutException("Focus handoff");}
        async Task Settle(){await view.WaitForLayoutAsync();await Wait(()=>view.CanBookmark&&view.TotalPages is >0&&view.Interaction.CanNavigate&&!view.IsCountingBookPages);await Task.Delay(100);}
        async Task ActivateForInput()
        {
            if (!window.IsActive) window.Activate();
            await Wait(() => window.IsActive);
        }
        async Task<bool> NativeFocused()
        {
            await ActivateForInput();
            for (var attempt = 0; attempt < 20; attempt++)
            {
                foreach (var leaf in view.GetVisualDescendants().OfType<NativeWebView>())
                    if (!MacWebPageSnapshot.IsContentHidden(leaf)
                        && await leaf.InvokeReadingScript("document.hasFocus()") == "true") return true;
                await Task.Delay(25);
            }
            return false;
        }
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[Program.Fixture("focus-handoff")])!;
        window.Activate();
        await Settle();
        var area=window.FindControl<Grid>("ReaderArea")!;
        ContextMenu OpenReadingMenu()
        {
            typeof(MainWindow).GetMethod("ShowFileContextMenu",flags)!.Invoke(window,
                [area,typeof(MainWindow).GetMethod("CurrentOperationTarget",flags)!.Invoke(window,null)]);
            return (ContextMenu)typeof(MainWindow).GetField("activeContextMenu",flags)!.GetValue(window)!;
        }
        void ChangeDirection()
        {
            var text = window.FindControl<TextReaderView>("TextView")!;
            var vertical = text.IsVisible ? text.Surface.Appearance.Vertical : view.Appearance.Vertical;
            OpenTypography(window);
            var popup = TypographyWindow(window);
            var panel = (PreviewSettingsPanel)((ScrollViewer)popup.Content!).Content!;
            var tab = panel.FindControl<StackPanel>("SettingsNavigation")!.Children.OfType<Button>()
                .Single(item => item.Name == "PageSettingsTab");
            tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.FindControl<RadioButton>(vertical ? "HorizontalWritingChoice" : "VerticalWritingChoice")!.IsChecked = true;
            popup.Close();
        }
        await ActivateForInput();
        Probe(await NativeFocused(),"Opening and background counting preserve the visible native reader focus");
        var layout=window.FindControl<Button>("PageLayoutButton")!;
        if (!view.Wide)
        {
            layout.Focus();layout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
        }
        OpenReadingMenu().Close();await Settle();
        var dom=await web().InvokeReadingScript("document.hasFocus()");
        Probe(view.IsFocused||web().IsFocused||dom=="true","Closing the reading menu returns focus to the reader without a rescue click");
        var peer=view.GetVisualDescendants().OfType<NativeWebView>().Single(v=>v.Name=="EpubSecondary");
        Probe(await peer.InvokeReadingScript("typeof window.__lazycatCfi")=="object","The companion leaf receives the same CFI bridge as the primary reader");
        for(var repeat=0;repeat<3;repeat++)
        {
            await ActivateForInput();
            ChangeDirection();await Settle();
            Probe(await NativeFocused(),"Repeated writing-mode changes restore actual native focus: "+repeat);
        }
        layout.Focus();layout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
        Probe(await NativeFocused(),"Page layout changes use the same completed-layout focus handoff");
        OpenReadingMenu().Close();await Settle();
        Probe(await NativeFocused(),"Canceling a reading menu also restores native focus without an extra click");
        var appearance=window.FindControl<Button>("SidebarSettingsButton")!;
        appearance.Focus();OpenTypography(window);await Task.Delay(50);
        var popup=TypographyWindow(window);
        TypographyEditor(popup).FindControl<NumericUpDown>("SizeChoice")!.Value=24;
        popup.Close();await Settle();
        Probe(await NativeFocused(),"Appearance completion waits for visible reflow before returning native focus");
        await view.JumpPageAsync(2);view.TurnAnimationEnabled=true;
        await view.TurnAsync(1);await Settle();
        Probe(await NativeFocused(),"Finishing a native page animation restores the reading focus owner");
        await ActivateForInput();
        if (!view.Wide)
        {
            layout.Focus();layout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
        }
        peer=view.GetVisualDescendants().OfType<NativeWebView>().Single(v=>v.Name=="EpubSecondary");
        peer.Focus();await Task.Delay(50);
        await peer.InvokeReadingScript("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'PageDown',bubbles:true,cancelable:true}));true");
        await Wait(()=>!view.IsTurning);await Settle();
        Probe(await NativeFocused(),"Keyboard navigation from the companion leaf keeps focus after handoff");
        var contents=window.FindControl<TreeView>("DocumentContentsTree")!;
        var row=((IEnumerable<MainWindow.DocumentContentsItem>)contents.ItemsSource!).First();
        await ActivateForInput();
        contents.Focus();typeof(MainWindow).GetMethod("NavigateToContentsItem",flags)!.Invoke(window,[row]);await Settle();
        Probe(await NativeFocused(),"Contents navigation returns the completed reading target to native focus");
        var bookmarkButton=window.FindControl<Button>("TextBookmarkButton")!;
        await Wait(()=>bookmarkButton.IsEnabled);
        await ActivateForInput();
        Probe(bookmarkButton.Focus(),"The EPUB bookmark action accepts keyboard focus");
        bookmarkButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var bookmarks=(ReadingBookmarksPanel<EpubBookmark>)typeof(MainWindow).GetField("epubBookmarksPanel",flags)!.GetValue(window)!;
        await Wait(()=>bookmarks.Items.Count>0&&bookmarkButton.IsEnabled);
        await Settle();
        Probe(await NativeFocused(),"Adding a bookmark returns keyboard focus to the native EPUB reader");
        var saved=bookmarks.Items.First();await view.JumpPageAsync(3);await Settle();
        window.FindControl<TabControl>("SidebarTabs")!.SelectedIndex=2;await Task.Delay(50);
        await ActivateForInput();
        bookmarks.List.SelectedItem=saved;bookmarks.List.Focus();
        bookmarks.List.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Key=Key.Enter});
        await Wait(()=>!(bool)typeof(MainWindow).GetField("epubBookmarksBusy",flags)!.GetValue(window)!);await Settle();
        Probe(await NativeFocused(),"Bookmark navigation rejoins the shared completed-command focus handoff");
        ChangeDirection();
        var search=window.FindControl<TextBox>("SearchInput")!;search.Focus();await Settle();
        Probe(search.IsFocused,"An explicit user focus move during reflow is never stolen back");
        var textFile=Path.Combine(Program.Root,"focus-text.txt");
        await File.WriteAllTextAsync(textFile,string.Concat(Enumerable.Repeat("纵排与焦点交接。共享会话等待可见排版完成。\n",300)));
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[textFile])!;
        var text=window.FindControl<TextReaderView>("TextView")!;
        await Wait(()=>text.Interaction.CanNavigate&&!text.Surface.IsLoading);
        ChangeDirection();
        await text.WaitForLayoutAsync();await Wait(()=>text.Interaction.CanNavigate&&!text.Surface.IsLoading);await Task.Delay(100);
        Probe(text.Surface.IsFocused,"TXT direction changes use the same session layout wait and focus restoration");
        text.Clear();view.Clear();
        Program.Check(failures.Count==0,"Shared focus and view initialization: "+string.Join("; ",failures));
    }
}
