using LazyCat.Controls;
using LazyCat.Services;
using LazyCat.Core;
internal static partial class Program
{
    private static async Task CheckEpubCssAsync(string fixture)
    {
        var path=NativeEpubFixture(fixture,"css","<div id='grid'><p id='a'>A<span>Mixed</span></p><p id='b'>B</p></div><p class='hidden'>Hidden</p>","#grid{display:grid;grid-template-columns:1fr 1fr}p{font-size:20px;color:purple}#a{color:rgb(12,34,56)!important;text-indent:2em;line-height:1.8}#a>span{font-size:150%}.hidden{display:none}#b::before{content:'Before'}@media print{body{display:none}}");
        var document=await EpubDocument.OpenAsync(path,default);
        var view=new EpubReaderView();using var host=new EpubTestHost(view);
        try
        {
            await view.OpenAsync(document,default);
            Check(await EpubJs(view,"getComputedStyle(document.getElementById('grid')).display")=="grid","Official engine handles CSS Grid");
            Check(await EpubJs(view,"getComputedStyle(document.getElementById('a')).color")=="rgb(12, 34, 56)","Native CSS cascade and important");
            Check(await EpubJs(view,"getComputedStyle(document.querySelector('#a>span')).fontSize")=="30px","Native relative inline size");
            Check(await EpubJs(view,"getComputedStyle(document.querySelector('.hidden')).display")=="none","Native hidden content");
            Check(await EpubJs(view,"getComputedStyle(document.getElementById('b'),'::before').content")=="\"Before\"","Native pseudo element");
            Check(await EpubJs(view,"getComputedStyle(document.body).display")!="none","Print-only rules do not hide screen");
            view.SetAppearance(new TextAppearanceSettings(Size:27,LineSpacing:2,LetterSpacing:1));
            await EpubWait(view,"getComputedStyle(document.getElementById('a')).fontSize==='30px'");
            Check(await EpubJs(view,"getComputedStyle(document.querySelector('#a>span')).fontSize")=="45px","Body setting scales source inline hierarchy");
            Check(await EpubJs(view,"getComputedStyle(document.getElementById('a')).letterSpacing")=="1px","Shared appearance letter spacing");
            view.SetAppearance(new TextAppearanceSettings(),false);await EpubWait(view,"getComputedStyle(document.getElementById('a')).fontSize==='20px'");
            Check(await EpubJs(view,"getComputedStyle(document.getElementById('a')).lineHeight")=="36px","Reset restores authored line spacing");
        }
        finally{view.Clear();}
    }
}
