using LazyCat.Controls;
using LazyCat.Services;
using LazyCat.Core;
internal static partial class Program
{
    private static async Task CheckEpubFontScopeAsync(string fixture)
    {
        var path=NativeEpubFixture(fixture,"scope","<h1 id='title'>Cover</h1><p id='text'>Cover text</p>","h1{font-size:32px}p{font-size:18px}","<p id='body'>Normal body</p><section class='cover'><p id='protected'>Protected cover</p></section><nav epub:type='toc' xmlns:epub='http://www.idpf.org/2007/ops'><p id='toc'>Contents</p></nav>",true);
        var document=await EpubDocument.OpenAsync(path,default);
        var view=new EpubReaderView();using var host=new EpubTestHost(view);
        try
        {
            await view.OpenAsync(document,default);
            Check(await EpubJs(view,"document.body.getAttribute('data-lazycat-role')")=="cover","Existing EPUB guide marks cover");
            var size=await EpubJs(view,"getComputedStyle(document.getElementById('text')).fontSize");
            view.SetAppearance(new TextAppearanceSettings(Font:"Arial",Size:30));await Task.Delay(100);
            Check(await EpubJs(view,"getComputedStyle(document.getElementById('title')).fontSize")=="32px"&&await EpubJs(view,"getComputedStyle(document.getElementById('text')).fontSize")==size,"Cover ignores body font settings");
            await view.NavigateAsync(1);
            await EpubWait(view,"parseFloat(getComputedStyle(document.getElementById('body')).fontSize)>20");
            Check((await EpubJs(view,"getComputedStyle(document.getElementById('body')).fontFamily"))!.Contains("Arial"),"Body uses reader font");
            Check(await EpubJs(view,"getComputedStyle(document.getElementById('protected')).fontSize")=="16px","Cover subtree preserves authored metrics");
            Check(float.Parse((await EpubJs(view,"parseFloat(getComputedStyle(document.getElementById('toc')).fontSize).toString()"))!,System.Globalization.CultureInfo.InvariantCulture)>20,"Contents follows reader size");
            view.SetAppearance(new TextAppearanceSettings(),false);await EpubWait(view,"getComputedStyle(document.getElementById('body')).fontSize==='16px'");
            Check(true,"Reset restores original body CSS");
        }
        finally{view.Clear();}
    }
}
