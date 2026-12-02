using System.Reflection;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task PublicModuleChecks(MainWindow window,EpubReaderView view)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        Task Open(string path)=>(Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[path])!;
        void Close()=>typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
        async Task Wait(Func<bool> done)
        {for(var i=0;i<1000;i++){if(done())return;await Task.Delay(10);}throw new Exception("Public module timeout");}
        var source=Program.Fixture("public-modules");await Open(source);
        Program.Check(view.NavigationStatus.Phase==ReadingLoadPhase.Ready,"EPUB chapter preparation publishes shared ready status");
        var nodes=((IEnumerable<MainWindow.DocumentContentsItem>)window.FindControl<TreeView>("DocumentContentsTree")!.ItemsSource!).ToArray();
        Program.Check(nodes.Length==2&&nodes.All(n=>n.Target is ReadingDestination.Resource)&&nodes.All(n=>n.PageIndex is null),
            "EPUB contents use common resource targets without artificial PDF page destinations");
        await view.SetWideAsync(false);await view.JumpPageAsync(3);
        await Wait(()=>view.PageIndex==3);
        var position=view.CapturePosition();Close();await Open(source);
        Program.Check(view.PageIndex==3&&view.CapturePosition()?.DomPath==position?.DomPath,
            "Bounded session history restores the typed EPUB position through the main opening path");
        Close();
        var moved=Path.Combine(Program.Root,"moved-public-modules.epub");File.Move(source,moved);
        typeof(MainWindow).GetMethod("RewriteNavigationHistory",flags)!.Invoke(window,[new FileChange(source,moved,false)]);
        await Open(moved);
        Program.Check(view.PageIndex==3,"Renaming a source rewrites session history keys and retains its unchanged content position");
        Close();File.SetLastWriteTimeUtc(moved,File.GetLastWriteTimeUtc(moved).AddSeconds(2));await Open(moved);
        Program.Check(view.PageIndex==0,"A changed source version discards the old session position before restoring");
        var paper=view.GetType().GetField("pageSurface",flags)!.GetValue(view) as Grid;
        Program.Check(paper is not null&&paper.Bounds.Width>0&&paper.Bounds.Height>0,"EPUB native paper remains attached after session restoration and source invalidation");
        Close();var broken=Path.Combine(Program.Root,"broken-public-modules.epub");File.WriteAllText(broken,"invalid epub");await Open(broken);
        Program.Check(view.Document is null&&!view.IsVisible,"A failed document open closes its reading activity without republishing old content");
        await Open(moved);Program.Check(view.Document?.Path==moved&&view.NavigationStatus.Phase is ReadingLoadPhase.Ready or ReadingLoadPhase.Idle,
            "Opening a valid book after failure clears stale load state and permits reading again");
        Close();await Wait(()=>ContentWorkScheduler.Shared.Snapshot().All(x=>x.Active==0&&x.Waiting==0));
        Program.Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("reading-contents")==0,"Closing EPUB releases its common contents model budget");
        Program.Check(ContentWorkScheduler.Shared.Snapshot().All(x=>x.Active==0&&x.Waiting==0),
            "Closing shared reading activities drains their scheduled work");
    }
}
