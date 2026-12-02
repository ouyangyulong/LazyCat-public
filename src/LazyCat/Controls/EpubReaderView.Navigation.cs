using System.Text.Json;
using Avalonia.Controls;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    public string? SourcePageLabelForTarget(string target)=>Document?.ExactSourcePageLabel(target)??bookPageIndex?.SourceLabelForTarget(target);
    private static async Task<(string Key,int Page,string? Label)[]> MeasureNavigationAsync(NativeWebView web,EpubDocument document,int chapter,PageReference[] requests,CancellationToken token,bool scrollPages=false)
    {
        var pages=document.SourcePagesAt(chapter)
            .Select(p=>new{fragment=Fragment(p.Target),label=p.SourcePageLabel}).ToArray();
        var measured=new List<(string,int,string?)>();
        // Source labels follow DOM boundaries, not the current screen page. Multiple
        // original page markers can share one reflowed page without losing identity.
        foreach(var batch in requests.Chunk(128))
        {
            token.ThrowIfCancellationRequested();
            var input=JsonSerializer.Serialize(new{pages,requests=batch.Select(r=>new{fragment=r.Fragment,point=r.Point is null?null:new{dom=r.Point.DomPath,character=r.Point.CharacterOffset},
                cfi=CfiParameters(document,r.Fragment is null?r.Point?.DomPath is null?r.Point?.Cfi:null:EpubDocument.CfiFragment(r.Fragment))})});
            var measure=("(view=>{const pages=view.__lazycatPages,cfi=view.__lazycatCfi,s="+input+
                ";const label=pages.sourcePageLookup(s.pages);return s.requests.map(r=>{const point=r.cfi?cfi.resolve(r.cfi):null;"+
                "return {page:r.cfi?(point?pages.pageForPosition(point):null):r.fragment!==null?pages.pageForTarget(r.fragment):r.point?pages.pageForPosition(r.point):0,label:r.cfi||r.point?null:label(r.fragment)}})})");
            var expression=scrollPages?$"window.__lazycatStrip.evaluate({chapter},{measure})":measure+"(window)";
            var output=await web.InvokeReadingScript("JSON.stringify("+expression+")",token);
            token.ThrowIfCancellationRequested();
            if(string.IsNullOrEmpty(output)||output=="null")throw new IOException("章节已离开阅读视口。");
            using var json=JsonDocument.Parse(output);var values=json.RootElement.EnumerateArray().ToArray();
            for(var i=0;i<batch.Length;i++)
                if(values[i].GetProperty("page") is {ValueKind:JsonValueKind.Number} number&&number.TryGetInt32(out var page))measured.Add((batch[i].Key,page,values[i].GetProperty("label").GetString()));
        }
        return measured.ToArray();
    }
    private static string? Fragment(string target)=>target.Contains('#')?target[target.IndexOf('#')..]:null;
}
