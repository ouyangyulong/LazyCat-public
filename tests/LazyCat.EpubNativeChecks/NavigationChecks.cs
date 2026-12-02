using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static string NavigationFixture(string name,bool old=false)
    {
        var path=Program.Fixture(name,epub2:old);
        using var zip=ZipFile.Open(path,ZipArchiveMode.Update);
        void Replace(string entry,string text){zip.GetEntry(entry)?.Delete();using var writer=new StreamWriter(zip.CreateEntry(entry).Open(),new UTF8Encoding(false));writer.Write(text);}
        if(old)
        {
            Replace("EPUB/toc.ncx","<ncx><navMap><navPoint><navLabel><text>序章</text></navLabel><content src='Text/second.xhtml#p0'/></navPoint></navMap><pageList><pageTarget value='9'><navLabel><text>Ⅸ</text></navLabel><content src='Text/second.xhtml#p0'/></pageTarget></pageList></ncx>");
        }
        else Replace("EPUB/nav.xhtml","""
            <html xmlns:epub='http://www.idpf.org/2007/ops'><body>
            <nav epub:type='toc'><ol>
              <li><a href='Text/second.xhtml#p0'>译者序</a></li>
              <li><a href='Text/second.xhtml#p40'>前言</a></li>
              <li><a href='Text/second.xhtml#p44'>前言小节</a></li>
              <li><a href='Text/第一章.xhtml#p0'>第一章</a></li>
              <li><a href='Text/第一章.xhtml#p80'>第二节</a></li>
              <li><a href='Text/second.xhtml#missing'>无效目标</a></li>
            </ol></nav>
            <nav epub:type='landmarks'><ol>
              <li><a epub:type='frontmatter' href='Text/second.xhtml#p0'>前置部分</a></li>
              <li><a epub:type='bodymatter' href='Text/第一章.xhtml#p0'>正文起点</a></li>
            </ol></nav>
            <nav epub:type='page-list' hidden='hidden'><ol>
              <li><a href='Text/second.xhtml#p0'>ix</a></li>
              <li><a href='Text/second.xhtml#p40'>Ⅺ</a></li>
              <li><a href='Text/第一章.xhtml#p0'>1</a></li>
              <li><a href='Text/第一章.xhtml#p80'>12</a></li>
            </ol></nav>
            </body></html>
            """);
        return path;
    }
    private static async Task NavigationChecks(MainWindow window,EpubReaderView view)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var old=await EpubDocument.OpenAsync(NavigationFixture("navigation-old",true),default);
        Program.Check(old.PageList.Count==1&&old.PageList[0].SourcePageLabel=="Ⅸ"&&old.Chapters[0].Title=="序章","EPUB 2 NCX page labels preserve authored Roman characters");
        var path=NavigationFixture("navigation");
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;
        await view.SetWideAsync(false);
        async Task Wait(Func<bool> done){for(var i=0;i<1800;i++){if(done())return;await Task.Delay(15);}throw new Exception($"Navigation labels timeout: {view.BookPageCountError} count={view.TotalPages} counting={view.IsCountingBookPages} slots={view.DisplayPages} width={view.Bounds.Width} identity={view.PageNumbersIdentity} target={view.PageNumberForTarget("EPUB/Text/第一章.xhtml#p80")}");}
        var tree=window.FindControl<TreeView>("DocumentContentsTree")!;
        var rows=((IEnumerable<MainWindow.DocumentContentsItem>)tree.ItemsSource!).ToArray();
        var nav=view.Document!;
        await Wait(()=>view.TotalPages is >1&&!view.IsCountingBookPages&&rows[2].PageNumber=="Ⅺ");
        Program.Check(rows[0].PageNumber=="ix"&&rows[1].PageNumber=="Ⅺ"&&rows[2].PageNumber=="Ⅺ"&&rows[3].PageNumber=="1","TOC shows exact and preceding DOM source-page boundaries, preserving Roman and Arabic labels");
        Program.Check(rows[5].PageNumber=="","A missing fragment never inherits a source page label");
        Program.Check(nav.Landmarks.Count==2&&rows.All(r=>r.Title!="结构导航")&&rows[^1].Title=="原书页码"&&rows[^1].Children.Select(r=>r.Title).SequenceEqual(new[]{"ix","Ⅺ","1","12"})&&rows[^1].Children.All(r=>int.TryParse(r.PageNumber,out _)),"Landmarks remain internally available without a sidebar group; the complete authored page list retains dynamic reading-page mappings");
        var target="EPUB/Text/第一章.xhtml#p80";var before=view.PageNumberForTarget(target);var count=view.TotalPages;
        view.SetAppearance(view.Appearance with{Size=28});
        await Wait(()=>view.TotalPages is >1&&!view.IsCountingBookPages&&view.PageNumberForTarget(target) is { } page&&page!=before);
        Program.Check(rows[4].PageNumber=="12"&&view.TotalPages!=count,"Reflow changes reading page numbers while original labels remain stable");
        await view.NavigateTargetAsync("EPUB/Text/second.xhtml#p40");
        Program.Check(view.DisplayPageNumbers.First==view.PageNumberForTarget("EPUB/Text/second.xhtml#p40")&&view.DisplayPageNumbers.First is >1,"Bottom page bar keeps continuous Arabic reading order in the Roman-numbered front matter");
        await Wait(() => rows[1].IsCurrentChapter);
        Program.Check(rows.Count(row => row.IsCurrentChapter) == 1 && window.FindControl<TextBox>("PageJumpInput")!.Watermark == "阅读页码",
            "Paged reading marks the current chapter and labels the reading-page input");
        await view.WaitForLayoutAsync();
        typeof(MainWindow).GetMethod("SidebarSettingsClick",flags)!.Invoke(window,[null,new RoutedEventArgs()]);
        await Wait(()=>window.OwnedWindows.Any());
        var settings=window.OwnedWindows.Single();
        var panel=(PreviewSettingsPanel)((ScrollViewer)settings.Content!).Content!;
        panel.FindControl<StackPanel>("SettingsNavigation")!.Children.OfType<Button>()
            .Single(button=>button.Name=="PageSettingsTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        panel.FindControl<RadioButton>("SourceNumberingChoice")!.IsChecked = true;
        var footer=window.FindControl<TextBlock>("PageNumberText")!;
        await Wait(()=>footer.Text!.Contains("原书 Ⅺ"));
        Program.Check(footer.Text!.Contains("原书 Ⅺ")&&footer.Text.Contains("阅读页码"),"Source numbering displays the original Roman label alongside the jump number");
        var web=view.GetVisualDescendants().OfType<NativeWebView>().Single(control=>control.Name=="EpubPrimary");
        string? paperLabel=null;
        for(var attempt=0;attempt<100&&paperLabel!="— Ⅺ —";attempt++)
        {
            paperLabel=await web.InvokeReadingScript("document.querySelector('[data-lazycat-page-number]')?.textContent");
            if(paperLabel!="— Ⅺ —")await Task.Delay(15);
        }
        Program.Check(paperLabel=="— Ⅺ —","The visible EPUB paper uses the authored label");
        panel.FindControl<RadioButton>("DirectTurnChoice")!.IsChecked = true;
        await Wait(()=>!view.TurnAnimationEnabled);
        Program.Check(!view.TurnAnimationEnabled,"Selecting Direct in the settings disables the active native reader's animation");
        panel.FindControl<RadioButton>("LeftTurnChoice")!.IsChecked = true;
        await Wait(()=>view.Direction.SpineRight && view.Interaction.CanNavigate);
        Program.Check(await web.InvokeReadingScript("getComputedStyle(document.body).direction") == "ltr",
            "A leftward EPUB turn preference leaves the original horizontal text direction intact");
        settings.Close();
        await Wait(()=>!window.OwnedWindows.Any()&&view.Interaction.CanNavigate);
        var previous=view.DisplayPageNumbers.First;
        var captures=LazyCat.Core.ContentWorkScheduler.Shared.Snapshot().Single(lane=>lane.Lane=="native-preview").Started;
        await view.TurnAsync(1);
        Program.Check(view.DisplayPageNumbers.First==previous+1
            &&LazyCat.Core.ContentWorkScheduler.Shared.Snapshot().Single(lane=>lane.Lane=="native-preview").Started==captures
            &&!view.GetVisualDescendants().OfType<PageTurnOverlay>().Single().IsVisible,
            "Direct EPUB turn advances the page with no native snapshot or overlay");
        Program.Check(!footer.Text!.Contains("原书")&&footer.Text.StartsWith("页码"),"A page without an authored marker uses its reading number");
        var bookTurnNotice=window.FindControl<TextBlock>("LazyCatTurnNotice")!;
        previous=view.DisplayPageNumbers.First;
        var pageInput=window.FindControl<TextBox>("PageJumpInput")!;
        var key=new KeyEventArgs { Key=view.RightToLeft?Key.Left:Key.Right };
        typeof(MainWindow).GetMethod("HandleEpubKey",flags)!.Invoke(window,[key]);
        Program.Check(key.Handled&&pageInput.Text==(previous+1).ToString(),"An accepted keyboard turn immediately advances the requested EPUB page");
        var pointer=view.TurnFromPointerAsync(1);
        Program.Check(pageInput.Text==(previous+2).ToString(),"A pointer turn immediately advances the same requested EPUB page");
        var repeated=Task.WhenAll(pointer,view.TurnAsync(1));
        Program.Check(pageInput.Text==(previous+3).ToString()&&footer.Text!.Contains($"页码：{previous+3} /"),
            "The EPUB footer tracks the latest accepted input before the current canvas finishes loading");
        Program.Check(bookTurnNotice.IsEffectivelyVisible,"A native EPUB turn queue shows the footer notice while the book remains visible");
        await repeated;
        await Wait(()=>!bookTurnNotice.IsVisible);
        Program.Check(view.DisplayPageNumbers.First==previous+3
            &&LazyCat.Core.ContentWorkScheduler.Shared.Snapshot().Single(lane=>lane.Lane=="native-preview").Started==captures,
            "Completing the EPUB queue clears its notice and advances all inputs without snapshots");
        await view.NavigateTargetAsync(nav.Landmarks[1].Target);
        Program.Check(view.ChapterIndex==1&&view.PageIndex==0,"Structural navigation uses the existing guarded chapter/fragment command");
        window.Width=860;await Task.Delay(150);
        await (Task)typeof(EpubReaderView).GetField("layoutTransition",flags)!.GetValue(view)!;
        await Wait(()=>view.TotalPages is >1&&!view.IsCountingBookPages);
        var oldIdentity=view.PageNumbersIdentity;
        var oldKey=typeof(EpubReaderView).GetProperty("LayoutKey",flags)!.GetValue(view);
        await view.SetWideAsync(true);
        var newKey=typeof(EpubReaderView).GetProperty("LayoutKey",flags)!.GetValue(view);
        Console.WriteLine($"NAV layout old={oldKey} new={newKey} sameIndex={ReferenceEquals(oldIdentity,view.PageNumbersIdentity)}");
        await Wait(()=>view.PageNumbersIdentity is not null&&(!Equals(oldKey,newKey)?!ReferenceEquals(oldIdentity,view.PageNumbersIdentity):true)&&!view.IsCountingBookPages&&view.PageNumberForTarget(target) is not null);
        Program.Check(rows[0].PageNumber=="ix"&&rows[4].PageNumber=="12","Single/double page switching preserves source labels and valid reading-page mappings");
        Program.Check(view.DisplayPageNumbers.Last>view.DisplayPageNumbers.First,"The EPUB fixture shows a complete two-page spread");
        var wantedSpread=view.DisplayPageNumbers.Last!.Value+1;
        var directSpread=view.TurnFromPointerAsync(1);
        Program.Check(pageInput.Text==wantedSpread.ToString(),"A direct EPUB double-page input advances past both visible pages immediately");
        await directSpread;
        Program.Check(view.DisplayPageNumbers.First==wantedSpread,"The prepared double-page spread matches the requested page number");
        if(Environment.GetEnvironmentVariable("LAZYCAT_CHECK_OUTPUT") is { } output)
        {
            Directory.CreateDirectory(output);window.FindControl<TabControl>("SidebarTabs")!.SelectedIndex=1;await Task.Delay(150);
            using var image=new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1));image.Render(window);image.Save(Path.Combine(output,"epub-source-navigation.png"));
        }
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        await Wait(()=>LazyCat.Core.ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-reference-measure")==0);
        Program.Check(LazyCat.Core.ResourceBudget.Shared.Snapshot().GetValueOrDefault("epub-page-index")==0,"Closing releases source-label and dynamic-page index reservations");
    }
}
