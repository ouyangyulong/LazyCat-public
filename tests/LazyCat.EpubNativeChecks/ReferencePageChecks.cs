using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task ReferencePageChecks(MainWindow window,EpubReaderView view)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        async Task Wait(Func<bool> done)
        {for(var i=0;i<3000;i++){if(done())return;await Task.Delay(10);}throw new Exception("Reference page timeout: "+view.BookPageCountError);}
        var path=Program.Fixture("reference-pages");
        using(var zip=ZipFile.Open(path,ZipArchiveMode.Update))
        {
            zip.GetEntry("EPUB/nav.xhtml")!.Delete();using var writer=new StreamWriter(zip.CreateEntry("EPUB/nav.xhtml").Open(),new UTF8Encoding(false));
            writer.Write("<html xmlns:epub='http://www.idpf.org/2007/ops'><body><nav epub:type='toc'><ol>"
                +"<li><a href='Text/second.xhtml'>封面</a></li><li><span>分组 Ⅸ</span><ol>"
                +"<li><a href='Text/second.xhtml#p0'>序言 ix</a></li><li><a href='Text/second.xhtml#p40'>正文 1</a></li>"
                +"<li><a href='Text/second.xhtml#target'>末节 Ⅳ</a></li><li><a href='Text/second.xhtml#missing'>无效片段</a></li>"
                +"</ol></li></ol></nav></body></html>");
        }
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;
        await view.SetWideAsync(false);
        await Wait(()=>view.TotalPages is >1&&!view.IsCountingBookPages);
        var roots=((IEnumerable<MainWindow.DocumentContentsItem>)window.FindControl<TreeView>("DocumentContentsTree")!.ItemsSource!).ToArray();
        var children=roots[1].Children;
        await Wait(()=>int.TryParse(children[1].PageNumber,out _));
        Program.Check(roots[0].PageNumber=="1"&&roots[1].Title=="分组 Ⅸ"&&roots[1].PageNumber==""&&children[0].Title=="序言 ix",
            "EPUB contents preserve front matter, grouping and Roman text while numbering reading order from cover");
        if(Environment.GetEnvironmentVariable("LAZYCAT_CHECK_OUTPUT") is { } output)
        {
            window.FindControl<TabControl>("SidebarTabs")!.SelectedIndex=1;await Task.Delay(200);
            Directory.CreateDirectory(output);using var image=new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1));image.Render(window);image.Save(Path.Combine(output,"epub-contents-pages.png"));
        }
        var first=int.Parse(children[0].PageNumber);var middle=int.Parse(children[1].PageNumber);var tail=int.Parse(children[2].PageNumber);
        Program.Check(first<middle&&middle<tail&&children[3].PageNumber=="","Fragments within one spine document receive their own measured pages; missing targets stay blank");
        await view.NavigateTargetAsync("EPUB/Text/second.xhtml#p40");
        Program.Check(view.CurrentBookPage==middle,"A contents page badge agrees with its actual fragment jump");
        var oldNodes=roots;view.SetAppearance(view.Appearance with{Size=30});
        await Wait(()=>view.TotalPages is >1&&!view.IsCountingBookPages&&int.TryParse(children[1].PageNumber,out _));
        Program.Check(ReferenceEquals(oldNodes[0],((IEnumerable<MainWindow.DocumentContentsItem>)window.FindControl<TreeView>("DocumentContentsTree")!.ItemsSource!).First())
            &&int.Parse(children[2].PageNumber)>tail,"Reflow updates page badges without rebuilding or renaming the contents tree");
        await view.FirstPageAsync();await Wait(()=>view.TotalPages is >1&&!view.IsCountingBookPages);
        var table=view.PageNumbersIdentity;await view.SetWideAsync(true);await Wait(()=>!view.IsCountingBookPages&&view.TotalPages is >1);
        Program.Check(ReferenceEquals(table,view.PageNumbersIdentity),"EPUB pairing reuses the same table when its measured leaf geometry is unchanged");
        await view.SetWideAsync(false);
        // Use the supported range: Windows now clamps the former 8-point input to 20.
        // A large initial layout still creates distinct anchors that must merge on reflow.
        view.SetAppearance(view.Appearance with{Size=TextAppearanceSettings.MaximumFontSize});
        await Wait(()=>view.TotalPages is >1&&!view.IsCountingBookPages&&view.Interaction.CanNavigate);
        var button=window.FindControl<Button>("TextBookmarkButton")!;
        var panel=(ReadingBookmarksPanel<EpubBookmark>)typeof(MainWindow).GetField("epubBookmarksPanel",flags)!.GetValue(window)!;
        await view.JumpPageAsync(3);await Wait(()=>button.IsEnabled);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait(()=>panel.Items.Count==1&&button.IsEnabled);
        var original=panel.Items.Single();
        var savedPath=Path.Combine(Program.Root,"persisted-epub-bookmarks.json");var persisted=new EpubBookmarksStore(savedPath);
        await persisted.AddAsync(path,original.Anchor);var saved=await new EpubBookmarksStore(savedPath).ReadAsync(path);
        Program.Check(saved.Count==1&&saved[0].Anchor==original.Anchor,"A fresh EPUB store restores the serialized DOM anchor and source version");
        File.WriteAllText(savedPath,"{broken");var rejected=false;
        try{await persisted.RenameAsync(path,saved[0].Id,"新名称");}catch(System.Text.Json.JsonException){rejected=true;}
        Program.Check(rejected&&File.ReadAllText(savedPath)=="{broken","Malformed shared bookmark storage is reported without overwriting the original records");
        await view.JumpPageAsync(4);await Wait(()=>button.IsEnabled);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait(()=>panel.Items.Count==2&&button.IsEnabled);
        Program.Check(panel.Items.Select(b=>b.Id).Distinct().Count()==2&&panel.Items[0].Anchor.Position.DomPath is not null,
            "EPUB bookmarks persist independent typed DOM anchors through the shared store and list");
        await view.JumpPageAsync(20);view.SetAppearance(view.Appearance with{Size=TextAppearanceSettings.MinimumFontSize});
        await Wait(()=>view.TotalPages is >1&&!view.IsCountingBookPages&&panel.Items.All(b=>panel.PageNumber(b) is not null));
        Program.Check(panel.Items[0].Anchor==original.Anchor&&panel.Items[0].Name==original.Name,"Bookmark re-pagination preserves its source anchor and name");
        Console.WriteLine("Bookmark reflow pages="+string.Join(",",panel.Items.Select(b=>$"{panel.PageNumber(b)}:{b.Anchor.Position.DomPath}/{b.Anchor.Position.CharacterOffset}")));
        var same=panel.Items.GroupBy(b=>panel.PageNumber(b)).FirstOrDefault(g=>g.Count()>1);
        Program.Check(same is not null,"Two distinct saved anchors can reflow onto one reading page");
        await view.RestorePositionAsync(original.Anchor.Position);await Wait(()=>button.IsEnabled&&panel.Items.Select(b=>panel.PageNumber(b)).Distinct().Count()==1);
        if(Environment.GetEnvironmentVariable("LAZYCAT_CHECK_OUTPUT") is { } bookmarksOutput)
        {
            window.FindControl<TabControl>("SidebarTabs")!.SelectedIndex=2;await Task.Delay(150);
            using var image=new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1));image.Render(window);image.Save(Path.Combine(bookmarksOutput,"epub-same-page-bookmarks.png"));
        }
        var count=panel.Items.Count;button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(250);
        Program.Check(panel.Items.Count==count,"A multiple-bookmark page never deletes an arbitrary bookmark through the top button");
        var sourceBytes=File.ReadAllBytes(path);
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;
        await Wait(()=>panel.Items.Count==2&&button.IsEnabled);
        Program.Check(panel.Items[0].Id==original.Id&&File.ReadAllBytes(path).SequenceEqual(sourceBytes),"Reopening restores saved EPUB bookmarks without editing the publication");
        panel.List.SelectedItem=panel.Items.First(b=>b.Id==original.Id);
        panel.List.ContextMenu!.Items.Cast<MenuItem>().Single(i=>i.Header as string=="删除").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Wait(()=>panel.Items.Count==1&&button.IsEnabled);
        Program.Check(panel.Items[0].Id!=original.Id,"The shared context command deletes only the selected bookmark ID");
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        await Wait(()=>ContentWorkScheduler.Shared.Snapshot().All(l=>l.Active==0&&l.Waiting==0));
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-page-index")==0,"Closing releases dynamic page tables and reference maps");
    }
}
