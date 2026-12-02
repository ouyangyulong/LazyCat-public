using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task ImageBoundaryChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        var source=Program.SamplePath??throw new ArgumentException("--image-boundaries requires --sample");
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[source])!;
        await view.SetWideAsync(false);view.TurnAnimationEnabled=false;
        if(Environment.GetCommandLineArgs().Contains("--turn-sequence"))
        {
            await view.NavigateAsync(2);await view.WaitForLayoutAsync();
            var seen=new List<int>();
            for(var step=0;step<20;step++)
            {
                var json=await web().InvokeReadingScript("JSON.stringify({page:window.__lazycatPages.state().index,images:Array.from(document.images).map((e,i)=>({i,r:e.getBoundingClientRect()})).filter(x=>x.r.left<innerWidth-24&&x.r.right>24&&x.r.top<innerHeight-24&&x.r.bottom>24).map(x=>x.i)})");
                using var state=JsonDocument.Parse(json!);
                var visible=state.RootElement.GetProperty("images").EnumerateArray().Select(x=>x.GetInt32()).ToArray();
                Console.WriteLine("TURN step="+step+" chapter="+view.ChapterIndex+" "+json);
                if(visible.Length>0){var current=visible[0];if(seen.Count>0)Program.Check(current>=seen[^1]&&current<=seen[^1]+1,"Forward turn does not skip a source image");seen.Add(current);}
                var before=state.RootElement.GetProperty("page").GetInt32();
                await web().InvokeReadingScript("for(const i of document.images)i.dispatchEvent(new Event('load'));true");
                await Task.Delay(60);await view.WaitForLayoutAsync();
                Program.Check(await web().InvokeReadingScript("window.__lazycatPages.state().index.toString()") == before.ToString(),"Late image load does not move the displayed page");
                await view.TurnAsync(1);await view.WaitForLayoutAsync();
            }
            Program.Check(seen.Distinct().Count()>=10,"Consecutive turns advance through distinct source images");
            var previous=int.MaxValue;
            for(var step=0;step<19;step++)
            {
                await view.TurnAsync(-1);await view.WaitForLayoutAsync();
                var json=await web().InvokeReadingScript("JSON.stringify(Array.from(document.images).map((e,i)=>({i,r:e.getBoundingClientRect()})).filter(x=>x.r.left<innerWidth-24&&x.r.right>24&&x.r.top<innerHeight-24&&x.r.bottom>24).map(x=>x.i))");
                var visible=JsonSerializer.Deserialize<int[]>(json!)!;
                Program.Check(visible.Length==1&&(previous==int.MaxValue||visible[0]==previous-1),"Reverse turn visits the preceding source image");
                previous=visible[0];
            }
            view.Clear();return;
        }
        var document=view.Document!;var bad=0;var checkedChapters=0;
        for(var i=0;i<document.Spine.Count;i++)
        {
            using var data=await document.ReadWebResourceAsync(document.Spine[i],default);
            var markup=Encoding.UTF8.GetString(data.Value);
            if(!markup.Contains("<img",StringComparison.OrdinalIgnoreCase)&&!markup.Contains("<svg",StringComparison.OrdinalIgnoreCase))continue;
            await view.NavigateAsync(i);await view.WaitForLayoutAsync();
            var json=await web().InvokeReadingScript("JSON.stringify(Array.from(document.querySelectorAll('img,svg')).filter(e=>!e.parentElement.closest('svg')).map(e=>{const r=e.getBoundingClientRect(),x=r.left+scrollX;return {src:e.getAttribute('src'),left:((x%innerWidth)+innerWidth)%innerWidth,width:r.width,height:r.height,viewport:innerWidth,page:window.__lazycatPages.pageFor(e),standalone:window.__lazycatImages.standalone,fixed:window.__lazycatImages.fixed}}))");
            using var values=JsonDocument.Parse(json!);checkedChapters++;
            foreach(var image in values.RootElement.EnumerateArray())
            {
                var left=image.GetProperty("left").GetDouble();var width=image.GetProperty("width").GetDouble();var viewport=image.GetProperty("viewport").GetDouble();
                if(!image.GetProperty("fixed").GetBoolean()&&left+width>viewport+1)
                {bad++;Console.WriteLine("IMAGE OVERFLOW chapter="+i+" resource="+document.Spine[i]+" "+image);}
            }
        }
        Program.Check(bad==0,"Actual publication images stay within their native page columns (chapters="+checkedChapters+", overflow="+bad+")");
        view.Clear();
    }
}
