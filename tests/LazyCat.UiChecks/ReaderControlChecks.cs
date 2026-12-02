using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

internal static partial class Program
{
    private sealed class DelayedDirectorySource(string delayed) : IContentSource
    {
        private readonly LocalContentSource local=new();
        public TaskCompletionSource<bool> Entered {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CanHandle(ContentLocation location)=>location.IsLocal;
        public async Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location,CancellationToken token,bool directoriesOnly=false)
        {
            if(!directoriesOnly&&location.FilePath==delayed){Entered.TrySetResult(true);await Release.Task.WaitAsync(token);}
            return await local.ListAsync(location,token,directoriesOnly);
        }
        public Task<Stream> OpenReadAsync(ContentLocation location,CancellationToken token)=>local.OpenReadAsync(location,token);
        public ContentLocation? GetParent(ContentLocation location)=>local.GetParent(location);
    }
    private static void CheckReaderControls(string fixture)
    {
        var a=Directory.CreateDirectory(Path.Combine(fixture,"a")).FullName;
        var b=Directory.CreateDirectory(Path.Combine(fixture,"b")).FullName;
        var book=Path.Combine(a,"book.txt");File.WriteAllText(book,string.Concat(Enumerable.Repeat("中文正文与标点，保持定位。\n",400)));
        File.WriteAllText(Path.Combine(b,"other.txt"),"另一个目录");
        var source=new DelayedDirectorySource(b);
        var settings=Path.Combine(fixture,"settings");Directory.CreateDirectory(settings);
        var window=new MainWindow(new RecentFilesStore(Path.Combine(settings,"recent.json")),
            contentSources:new ContentSources(source),locationProvider:()=>[],
            sortSettings:new SortSettingsStore(Path.Combine(settings,"sort.json")),
            thumbnailSettings:new ThumbnailSettingsStore(Path.Combine(settings,"thumb.json")),
            themeSettings:new ThemeSettingsStore(Path.Combine(settings,"theme.json")),
            playbackSettings:new PlaybackSettingsStore(Path.Combine(settings,"play.json")))
            {ShowInTaskbar=false,Opacity=0,Position=new PixelPoint(-20000,-20000)};
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        object? Call(string name,params object?[] args)=>typeof(MainWindow).GetMethods(flags).Single(m=>m.Name==name&&m.GetParameters().Length==args.Length).Invoke(window,args);
        try
        {
            window.Show();Layout(window,1400,1000);Pump((Task)Call("OpenFilePath",book)!,30000);
            var reader=window.FindControl<TextReaderView>("TextView")!;
            WaitUntil(()=>reader.Interaction.CanNavigate&&!reader.Surface.IsLoading,30000);
            Check(window.FindControl<Button>("TextDirectionButton") is null,
                "TXT omits the writing-direction button from the navigation bar");
            Call("ShowFileContextMenu",window.FindControl<Grid>("ReaderArea"),Call("CurrentOperationTarget"));
            var readerMenu=(ContextMenu)typeof(MainWindow).GetField("activeContextMenu",flags)!.GetValue(window)!;
            Check(!readerMenu.Items.OfType<MenuItem>().Any(item => item.Header?.ToString()?.StartsWith("文本方向：") == true),
                "TXT omits writing direction from the reader menu");
            readerMenu.Close();
            var layoutButton=window.FindControl<Button>("PageLayoutButton")!;
            Pump(System.Threading.Tasks.Task.Delay(200));Layout(window,1400,1000);
            var tree=window.FindControl<VirtualFolderTree>("FolderTree")!;
            var nav=window.FindControl<Grid>("NavigationBar")!;
            var sidebarEntries = new[] { "SidebarFilesButton", "SidebarContentsButton", "SidebarBookmarksButton", "SidebarPropertiesButton", "SidebarThemeButton", "SidebarSettingsButton", "SidebarExpandButton", "SidebarPinButton", "PropertiesPinButton" }
                .Select(name => window.FindControl<Button>(name)!).ToArray();
            foreach(var theme in new[]{Avalonia.Styling.ThemeVariant.Light,Avalonia.Styling.ThemeVariant.Dark})
            {
            window.RequestedThemeVariant=theme;Pump(System.Threading.Tasks.Task.Delay(50));Call("UpdateMenuState");Layout(window,1400,1000);
            var beforeNav=Pixels(nav);var beforeTree=Pixels(tree);
            var fixedButtons=new[]{"FirstPageButton","LastPageButton","TextBookmarkButton"}
                .Select(name=>window.FindControl<Button>(name)!).Where(button=>button.IsVisible).ToDictionary(button=>button,Pixels);
            var pending=new System.Threading.Tasks.TaskCompletionSource<bool>();
            var turnField=typeof(TextReaderView).GetField("textTurnCompletion",flags)!;
            turnField.SetValue(reader,pending);
            try
            {
                Call("UpdateMenuState");Layout(window,1400,1000);
                Check(tree.IsEnabled&&!tree.IsHitTestVisible&&layoutButton.IsEnabled&&!layoutButton.IsHitTestVisible,
                    "Reading lock blocks input while retaining normal enabled visuals");
                Check(beforeNav.SequenceEqual(Pixels(nav))&&beforeTree.SequenceEqual(Pixels(tree)),
                    "Navigation buttons and folder tree retain identical pixels during the turn lock");
                Check(fixedButtons.All(pair=>pair.Value.SequenceEqual(Pixels(pair.Key))),
                    "Footer and appearance buttons also retain their original pixels, including unavailable first-page state");
                var tabs = window.FindControl<TabControl>("SidebarTabs")!;
                var selectedTab = tabs.SelectedIndex;
                var expanded = window.FindControl<Grid>("SidebarHost")!.IsVisible;
                var properties = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
                var propertiesVisible = properties.IsVisible;
                foreach (var entry in sidebarEntries) entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(sidebarEntries.All(entry => entry.IsEnabled && !entry.IsHitTestVisible)
                    && tabs.SelectedIndex == selectedTab && window.FindControl<Grid>("SidebarHost")!.IsVisible == expanded
                    && properties.IsVisible == propertiesVisible,
                    "The permanent rail rejects pointer and keyboard/programmatic layout changes throughout the turn lock");
            }
            finally{turnField.SetValue(reader,null);pending.TrySetResult(true);Call("UpdateMenuState");}
            }
            var opening=(Task<bool>)Call("OpenDirectory",ContentLocation.Local(b),null,false,null,true,true)!;
            Pump(source.Entered.Task);
            reader.BeginAppearanceEdit();
            source.Release.TrySetResult(true);Pump(opening,30000);
            Check(opening.Result&&!reader.IsVisible&&reader.Document is null&&window.FindControl<FileGrid>("FileList")!.IsVisible,
                "Accepted folder-tree navigation commits the directory even if reader formatting starts during listing");
            Check(window.FindControl<VirtualFolderTree>("FolderTree")!.IsEnabled,
                "Directory navigation releases the previous reader lock");
            foreach(var path in new[]{a,b,a})
                tree.SelectedItem=new FolderNode(Path.GetFileName(path),ContentLocation.Local(path),new ContentSources(source),default);
            WaitUntil(()=>typeof(MainWindow).GetField("currentDirectory",flags)!.GetValue(window) is ContentLocation current
                &&current.Matches(ContentLocation.Local(a))&&tree.SelectedItem is FolderNode node&&node.Location.Matches(current),30000);
            Check(window.FindControl<FileGrid>("FileList")!.IsVisible&&tree.IsHitTestVisible,
                "Rapid real folder-tree selections converge on the final directory and remain interactive");
        }
        finally{source.Release.TrySetResult(true);readerCleanup();window.Close();Pump(System.Threading.Tasks.Task.Delay(100));}
        void readerCleanup()=>window.FindControl<TextReaderView>("TextView")?.EndAppearanceEdit();
        static byte[] Pixels(Control control)
        {
            using var image=new RenderTargetBitmap(PixelSize.FromSize(control.Bounds.Size,1));image.Render(control);
            var bytes=new byte[image.PixelSize.Width*image.PixelSize.Height*4];var handle=GCHandle.Alloc(bytes,GCHandleType.Pinned);
            try{image.CopyPixels(new PixelRect(image.PixelSize),handle.AddrOfPinnedObject(),bytes.Length,image.PixelSize.Width*4);return bytes;}
            finally{handle.Free();}
        }
    }
}
