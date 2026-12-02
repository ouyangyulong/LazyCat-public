using LazyCat.Services;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;

public partial class DesktopChecks
{
    private static async Task DoubleSampleChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Web)
    {
        var source=Program.SamplePath!;var hash=SHA256.HashData(File.ReadAllBytes(source));
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,[source])!;
        await view.SetWideAsync(true);
        async Task Wait(Func<Task<bool>> check,string name){for(var i=0;i<1500;i++){if(await check())return;if(view.BookPageCountError is { } error)throw new Exception(error);await Task.Delay(40);}throw new Exception("Sample double timeout: "+name);}
        await Wait(()=>Task.FromResult(view.TotalPages is >0),"total");
        var total=view.TotalPages;var sum=0;
        for(var chapter=0;chapter<view.Document!.Spine.Count;chapter++)
        {
            await view.NavigateAsync(chapter);
            await Wait(async()=>await Web().InvokeReadingScript("window.__lazycatPages.state().settled")=="true","chapter resources");
            await Web().InvokeReadingScript("window.__lazycatPages.flush();true");
            sum+=view.PageCount;
        }
        Console.WriteLine($"DOUBLE_SAMPLE chapters={view.Document.Spine.Count} initial={total} sum={sum} final={view.TotalPages}");
        Program.Check(total==sum&&view.TotalPages==sum,"Sample double-page total equals every actual chapter count");
        var chapterIndex=view.Document.Spine.Select((path,index)=>(path,index)).First(x=>x.path.EndsWith("/chapter1.xhtml")||x.path=="index_split_006.html").index;
        await view.NavigateAsync(chapterIndex);await view.JumpPageAsync(0);
        var end=view.LastVisiblePageIndex;await view.TurnAsync(1);
        Program.Check(view.PageIndex==end+1&&view.DisplayPages==2,"Sample native next displays the next two source pages");
        async Task<string?> Point()=>await Web().InvokeReadingScript("JSON.stringify((()=>{const p=window.__lazycat.capture();return {dom:p.dom,character:p.character}})())");
        var point=await Point();await view.SetWideAsync(false);await Wait(async()=>await Point()==point,"single anchor");
        await view.SetWideAsync(true);await Wait(async()=>await Point()==point,"double anchor");
        Program.Check(true,"Sample Chinese source character survives both layout switches");
        var state=view.CaptureState()!;
        await view.SetWideAsync(false);view.SetAppearance(view.Appearance with{Size=view.Appearance.Size+3});await Task.Delay(100);
        await view.RestoreStateAsync(state,default);await Wait(async()=>view.Wide&&await Point()==point,"state restore");
        Program.Check(view.Appearance==state.Appearance,"Sample session restore retains double mode, typography and DOM position");
        await Wait(()=>Task.FromResult(view.TotalPages is >0),"restored total");
        total=view.TotalPages;await view.JumpBookPageAsync(total!.Value-1);
        Program.Check(view.ChapterIndex==view.Document.Spine.Count-1&&view.LastVisibleBookPage==total,"Sample global last-page jump reaches the final visible leaf");
        Program.Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))),"Sample remains byte-for-byte unchanged");
    }
}
