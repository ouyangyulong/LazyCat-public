using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Services;
using LazyCat.Core;
using System.IO.Compression;

public partial class DesktopChecks
{
    private static async Task CompatibilityDesktopChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var path=CompatibilityChecks.Fixture("desktop-compatibility");
        using(var archive=ZipFile.Open(path,ZipArchiveMode.Update))
        {
            var entry=archive.GetEntry("EPUB/book.opf")!;string opf;
            using(var reader=new StreamReader(entry.Open()))opf=reader.ReadToEnd();entry.Delete();
            using(var writer=new StreamWriter(archive.CreateEntry("EPUB/book.opf").Open()))writer.Write(opf.Replace("</manifest>","<item id='nav' href='nav.xhtml' media-type='application/xhtml+xml' properties='nav'/></manifest>"));
            using var nav=new StreamWriter(archive.CreateEntry("EPUB/nav.xhtml").Open());
            nav.Write("<html xmlns:epub='http://www.idpf.org/2007/ops'><body><nav epub:type='toc'><ol><li><a href='book.opf#epubcfi(/6/2[foreign]!/4/6/1:10)'>CFI target</a></li></ol></nav></body></html>");
        }
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,[path])!;
        async Task Wait(Func<bool> predicate){for(var i=0;i<150;i++){if(predicate())return;await Task.Delay(100);}throw new Exception("Compatibility desktop wait expired");}
        await Wait(()=>view.CanBookmark&&!view.IsCountingBookPages);
        Program.Check(view.Document?.Spine.Count==2,"Desktop opens fallback and auxiliary spine");
        var cfiTarget=view.Document!.Chapters[0].Target;
        await Wait(()=>view.PageNumberForTarget(cfiTarget) is >0||view.BookPageCountError is not null);
        Program.Check(view.PageNumberForTarget(cfiTarget) is >0&&view.StatusForTarget(cfiTarget)==ReadingTargetStatus.None,"CFI contents targets share native reference-page measurement");
        await view.NavigateTargetAsync(cfiTarget);
        Program.Check(view.CapturePosition()?.CharacterOffset==10,"CFI contents link navigates to its textual offset");
        await view.JumpPageAsync(2);await Task.Delay(150);
        var position=view.CapturePosition()!;
        Program.Check(position.Cfi is not null&&position.After is {Length:>0},"Native capture exports source CFI and migration context");
        await view.LastPageAsync();
        Program.Check(await view.TryRestorePositionAsync(position with{DomPath=null}),"Native CFI resolves and restores textual point");
        Program.Check(view.CapturePosition()?.DomPath==position.DomPath&&view.CapturePosition()?.CharacterOffset==position.CharacterOffset,"CFI roundtrip preserves source text offset");
        await view.NavigateTargetAsync("EPUB/aux.xhtml#note");
        Program.Check(view.ChapterIndex==1&&await web().InvokeReadingScript("document.getElementById('note').textContent") is {Length:>0},"Non-linear auxiliary link renders its actual content");
        var bad=view.Document!.CreateCfi("EPUB/chapter.xhtml","/4/999/1:0")!;
        Program.Check(!await view.TryRestorePositionAsync(new("EPUB/chapter.xhtml",0,0,Cfi:bad))&&view.ChapterIndex==1,"Invalid cross-chapter CFI preserves original reading location");
        await view.NavigateTargetAsync("EPUB/foreign.bin#unique");
        Program.Check(view.ChapterIndex==0,"Foreign-resource link resolves to fallback chapter");
        await view.SetVerticalAsync(true);await view.JumpPageAsync(2);await Task.Delay(100);
        Program.Check(view.CapturePosition()?.Cfi is not null,"CFI capture remains available in vertical reading");
        await view.SetVerticalAsync(false);
        Program.Check(window.FindControl<MenuItem>("EpubRenditionsMenu") is null && view.Document?.PackagePath=="EPUB/book.opf",
            "The reader opens the default package and omits the version menu");
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        var positions=(ReadingPositionHistory<EpubReadingPosition>)typeof(MainWindow).GetField("epubSessionPositions",flags)!.GetValue(window)!;
        positions.Remember(path,SourceVersion.Capture(path),new("EPUB/alternate.xhtml",0,0,PackagePath:"EPUB/alternate.opf"));
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;
        await Wait(()=>view.CanBookmark);
        Program.Check(view.Document?.PackagePath=="EPUB/book.opf"&&view.CapturePosition()?.ChapterPath=="EPUB/chapter.xhtml",
            "A previously saved alternate reading position never replaces the default package");
        var revised=await EpubDocument.OpenAsync(CompatibilityChecks.Fixture("desktop-revised",renamed:true),default);
        var old=new EpubReadingPosition("EPUB/chapter.xhtml",0,0,Before:"",After:CompatibilityChecks.Quote,PublicationId:revised.Identifier,PackagePath:revised.PackagePath);
        var migrated=await revised.MigrateBookmarkAsync(old,default);
        await view.OpenAsync(revised,default);
        Program.Check(migrated is not null&&await view.TryRestorePositionAsync(migrated),"Migrated CFI resolves in revised native document");
        Program.Check(view.CapturePosition()?.DomPath is not null,"Migration supplies measurable DOM bookmark location");
        var store=(EpubBookmarksStore)typeof(MainWindow).GetField("epubBookmarks",flags)!.GetValue(window)!;
        var added=await store.AddAsync(revised.Path,new(old,new(true,1,DateTime.UnixEpoch),"Personal bookmark"));
        await (Task)typeof(MainWindow).GetMethod("LoadEpubBookmarksAsync",flags)!.Invoke(window,null)!;
        var panel=(ReadingBookmarksPanel<EpubBookmark>)typeof(MainWindow).GetField("epubBookmarksPanel",flags)!.GetValue(window)!;
        var jump=(Action<EpubBookmark>)typeof(ReadingBookmarksPanel<EpubBookmark>).GetField("JumpRequested",flags)!.GetValue(panel)!;
        jump(added.Bookmark);
        await Wait(()=>panel.Items.Any(b=>b.Id==added.Bookmark.Id&&b.Anchor.Source.Length==revised.SourceLength));
        var saved=(await store.ReadAsync(revised.Path)).Single(b=>b.Id==added.Bookmark.Id);
        Program.Check(saved.Name=="Personal bookmark"&&saved.Anchor.Position.DomPath is not null&&saved.Anchor.Position.Cfi is not null,"Bookmark-panel jump migrates and saves only after native resolution");
        var mixedPath=CompatibilityChecks.Fixture("mixed-static");
        using(var archive=ZipFile.Open(mixedPath,ZipArchiveMode.Update))
        {
            archive.GetEntry("EPUB/chapter.xhtml")!.Delete();
            using var writer=new StreamWriter(archive.CreateEntry("EPUB/chapter.xhtml").Open());
            writer.Write("<html xmlns='http://www.w3.org/1999/xhtml'><head/><body><p><ruby>漢字<rt>かんじ</rt></ruby></p><math xmlns='http://www.w3.org/1998/Math/MathML'><mfrac><mi>a</mi><mi>b</mi></mfrac></math><table><tbody>"
                +string.Concat(Enumerable.Range(0,100).Select(i=>$"<tr id='row{i}'><td>第{i}行</td><td>Mixed native table content.</td></tr>"))+"</tbody></table></body></html>");
        }
        await view.OpenAsync(await EpubDocument.OpenAsync(mixedPath,default),default);
        Program.Check(await web().InvokeReadingScript("document.querySelectorAll('ruby rt').length===1&&document.querySelectorAll('math mfrac').length===1&&document.querySelectorAll('tr').length===100")=="true","Static ruby, MathML and table structures survive source annotation");
        await view.NavigateTargetAsync("EPUB/chapter.xhtml#row99");
        Program.Check(view.PageCount>1&&view.PageIndex>0&&await web().InvokeReadingScript("(()=>{const r=document.getElementById('row99').getBoundingClientRect();return r.right>0&&r.left<innerWidth})()")=="true","Long native table remains paginated and its last-row anchor navigates");
        typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        Program.Check(view.Document is null,"Compatibility views close through existing owner");

        Task Open(string file) => (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [file])!;
        TextBlock? FailureHint() => window.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text =>
            text.Text?.StartsWith("无法打开 EPUB。", StringComparison.Ordinal) == true
            && text.GetVisualAncestors().OfType<OverlayLayer>().Any());

        var unreadableChapter = CompatibilityChecks.Fixture("desktop-unreadable-chapter");
        using (var archive = ZipFile.Open(unreadableChapter, ZipArchiveMode.Update))
        {
            archive.GetEntry("EPUB/chapter.xhtml")!.Delete();
            using var chapter = archive.CreateEntry("EPUB/chapter.xhtml", CompressionLevel.Optimal).Open();
            var block = new byte[1024 * 1024];
            for (var i = 0; i < 33; i++) chapter.Write(block);
        }
        using (var parsed = await EpubDocument.OpenAsync(unreadableChapter, default))
            Program.Check(parsed.PackagePath == "EPUB/book.opf", "Unreadable first chapter still has a usable default manifest");
        await Open(unreadableChapter);
        Program.Check(view.Document?.PackagePath == "EPUB/alternate.opf" && view.CanBookmark
            && await web().InvokeReadingScript("document.body.textContent.includes('Alternate rendition content.')") == "true"
            && FailureHint() is null, "Failed initial WebView rendering opens the alternate without showing an error");

        var broken = CompatibilityChecks.Fixture("desktop-broken-versions", cycle: true);
        using (var archive = ZipFile.Open(broken, ZipArchiveMode.Update))
            archive.GetEntry("EPUB/alternate.xhtml")!.Delete();
        await Open(broken);
        await Wait(() => FailureHint()?.Bounds.Height > 0);
        Program.Check(view.Document is null && FailureHint() is not null, "All unreadable versions show one floating reading error");
        var bubble = (Border)FailureHint()!.GetVisualParent()!;
        var topLeft = bubble.TranslatePoint(default, window)!.Value;
        var bottomRight = bubble.TranslatePoint(new Point(bubble.Bounds.Width, bubble.Bounds.Height), window)!.Value;
        var clientSize = window.ClientSize;
        Program.Check(topLeft.X >= 0 && topLeft.Y >= 0 && bottomRight.X <= clientSize.Width
            && Math.Abs((topLeft.X + bottomRight.X) / 2 - clientSize.Width / 2) <= 1
            && Math.Abs(clientSize.Height - bottomRight.Y - 16) <= 1,
            $"The EPUB error is fully visible at the bottom center ({topLeft} to {bottomRight}, client {clientSize})");
        typeof(MainWindow).GetMethod("ShowFolderView", flags)!.Invoke(window, null);
        Program.Check(FailureHint() is null, "Leaving the failed EPUB dismisses its error");
    }
}
