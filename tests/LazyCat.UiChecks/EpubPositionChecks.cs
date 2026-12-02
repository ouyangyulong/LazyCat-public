using System.Text.Json;
using LazyCat.Controls;
using LazyCat.Services;
using LazyCat.Core;
internal static partial class Program
{
    private static async Task CheckEpubPositionAsync(string fixture)
    {
        var body=string.Concat(System.Linq.Enumerable.Range(0,160).Select(i=>$"<p id='p{i}'>Paragraph {i} 中文𠮷🙂 text and wrapping. "+new string('W',100)+"</p>"));
        var path=NativeEpubFixture(fixture,"positions",body,"p{font-size:18px;line-height:1.6;margin:12px 0}");
        var document=await EpubDocument.OpenAsync(path,default);
        var view=new EpubReaderView();using var host=new EpubTestHost(view);host.Window.Width=820;host.Window.Height=720;
        try
        {
            await view.OpenAsync(document,default);await EpubWait(view,"window.__lazycat.ready()");
            var capture=await EpubJs(view,"window.__lazycatPages.show(3);JSON.stringify(window.__lazycat.capture())");using var json=JsonDocument.Parse(capture!);
            var dom=json.RootElement.GetProperty("dom").GetString();for(var i=0;i<100&&view.CapturePosition()?.DomPath!=dom;i++)await Task.Delay(50);
            var position=view.CapturePosition()!;Check(position.DomPath is {Length:>0},"Native DOM node anchor captured");
            view.SetAppearance(new TextAppearanceSettings(Font:"Arial",Size:28,LineSpacing:2,PageMargin:48));await EpubWait(view,"window.__lazycat.ready()&&window.__lazycatPages.margin()===48&&getComputedStyle(document.getElementById('p50')).fontSize==='28px'");
            var anchorJson=JsonSerializer.Serialize(new{dom=position.DomPath,character=position.CharacterOffset,offset=position.Offset});
            var measure="(()=>{const p="+anchorJson+";const now=window.__lazycat.capture();return now.dom===p.dom&&now.character===p.character})()";
            await EpubWait(view,measure);Check(true,"Font and spacing keep DOM anchor on the visible page");
            host.Window.Width=620;host.Window.Height=580;await Task.Delay(150);await EpubWait(view,"window.__lazycat.ready()&&"+measure);Check(true,"Window resize keeps DOM anchor on the visible page");
            await view.NavigateAsync(1);await view.RestorePositionAsync(position);await EpubWait(view,"window.__lazycat.ready()");
            Check(view.ChapterIndex==0&&double.Parse((await EpubJs(view,"scrollX"))!,System.Globalization.CultureInfo.InvariantCulture)>100,"Restore DOM anchor across chapters");
            var state=view.CaptureState()!;await view.NavigateAsync(1);await view.RestoreStateAsync(state);
            Check(view.ChapterIndex==0&&view.Appearance==state.Appearance,"Shared reading state restores chapter and appearance");
            var first=view.NavigateAsync(1);var second=view.NavigateAsync(0);await Task.WhenAll(first,second);
            Check(view.ChapterIndex==0,"Replacement navigation rejects old result");
            var pending=view.NavigateAsync(1);view.Clear();await pending;
            Check(view.Document is null,"Clear cancels native navigation");
        }
        finally{view.Clear();}
    }
}
