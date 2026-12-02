using System.Text.Json;
using LazyCat.Services;
using Avalonia.Controls;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    public async Task<EpubReadingPosition?> CaptureDetailedPositionAsync(CancellationToken token=default)
    {
        if(!CanBookmark||Document is not { } doc||engine is not { } lease)return null;
        if (Scrolls) return await ReadStripPositionAsync(lease.Value,ChapterIndex,token);
        var web=lease.Value;var version=generation;var path=doc.Spine[ChapterIndex];
        var json=await web.InvokeReadingScript("JSON.stringify(window.__lazycat.capture())");
        token.ThrowIfCancellationRequested();
        if(!ReferenceEquals(Document,doc)||engine?.Value!=web||version!=generation||string.IsNullOrEmpty(json)||json=="null")return null;
        using var data=JsonDocument.Parse(json);return ReadPositionDetails(data.RootElement,path,doc);
    }
    private static EpubReadingPosition ReadPositionDetails(JsonElement root,string path,EpubDocument doc)=>
        new(path,0,root.GetProperty("character").GetInt32(),root.GetProperty("offset").GetDouble(),root.GetProperty("dom").GetString(),
            doc.CreateCfi(path,root.TryGetProperty("cfi",out var cfi)?cfi.GetString():null),
            root.TryGetProperty("before",out var before)?before.GetString():null,root.TryGetProperty("after",out var after)?after.GetString():null,
            doc.Identifier,doc.PackagePath);
    private const string CfiScript="""
    (()=>{
      if(window.__lazycatCfi)return true;
      const body=document.body||document.documentElement;
      const path=n=>{let p=[];while(n&&n!==body){const parent=n.parentNode;if(!parent)return null;const i=Array.prototype.indexOf.call(parent.childNodes,n);p.push(window.__lazycatAnchor?window.__lazycatAnchor.index(parent,i):i);n=parent}return n===body?p.reverse().join('/'):null};
      const groups=e=>{try{return JSON.parse(e.getAttribute('data-lazycat-cfi-text')||'[]')}catch{return []}};
      const textNodes=e=>Array.from(e.childNodes).filter(n=>n.nodeType===3);
      const textStep=n=>{for(let prior=n.previousSibling;prior;prior=prior.previousSibling)if(prior.nodeType===1&&prior.hasAttribute('data-lazycat-cfi')){const path=prior.getAttribute('data-lazycat-cfi').split('/');return Number(path[path.length-1])+1;}return 1;};
      const capture=(node,character)=>{
        if(!node)return {};
        const e=node.nodeType===3?node.parentElement:node,base=e.getAttribute('data-lazycat-cfi');
        if(base===null)return {};
        if(node.nodeType!==3)return {cfi:base};
        // Recover split anchor text without serializing the temporary marker.
        const logical=window.__lazycatAnchor?window.__lazycatAnchor.logical(node,character):{node,character};node=logical.node;character=logical.character;
        let text=window.__lazycatWriting?window.__lazycatWriting.original(node):node.data;
        const next=node.nextSibling;if(text.length===node.data.length&&next&&next.nodeType===1&&next.hasAttribute('data-lazycat-reading-boundary')&&next.nextSibling&&next.nextSibling.nodeType===3)text+=next.nextSibling.data;
        let matches=groups(e).filter(g=>g.text===text||g.text.length===text.length&&g.text.replace(/\s/g,' ')===text.replace(/\s/g,' '));if(matches.length>1)matches=matches.filter(g=>g.step===textStep(node));if(matches.length!==1)return {};
        const g=matches[0],at=Math.max(0,Math.min(character,text.length));
        return {cfi:base+'/'+g.step+':'+at,before:g.text.slice(Math.max(0,at-48),at),after:g.text.slice(at,at+96)};
      };
      const resolve=p=>{
        if(!p||!Array.isArray(p.steps))return null;
        const steps=p.steps.slice(),last=steps[steps.length-1],text=last%2===1;if(text)steps.pop();
        const elements=Array.from(document.querySelectorAll('[data-lazycat-cfi]'));let key='',authored='',e=document.documentElement;
        for(const step of steps){authored+='/'+step;key+='/'+step;e=elements.find(n=>n.getAttribute('data-lazycat-cfi')===key);const id=p.assertions&&p.assertions[authored];if(id&&(!e||e.id!==id)){const matches=elements.filter(n=>n.id===id);if(matches.length!==1)return null;e=matches[0];key=e.getAttribute('data-lazycat-cfi');}if(!e)return null;}
        if(!text){const dom=path(e);return dom===null?null:{dom,character:0,offset:0};}
        const source=groups(e).find(g=>g.step===last);if(!source)return null;
        if(p.before!==null&&p.before!==undefined){const needle=p.before+(p.after||'');if(!needle)return null;const at=source.text.indexOf(needle);if(at<0||source.text.indexOf(needle,at+1)>=0)return null;p.character=at+p.before.length;}
        if(p.character>source.text.length)return null;
        let candidates=textNodes(e).filter(n=>(window.__lazycatWriting?window.__lazycatWriting.original(n):n.data)===source.text);if(candidates.length>1)candidates=candidates.filter(n=>textStep(n)===last);if(candidates.length!==1)return null;
        const dom=path(candidates[0]);return dom===null?null:{dom,character:p.character,offset:0};
      };
      window.__lazycatCfi={capture,resolve};return true;
    })()
    """;
    private async Task<EpubReadingPosition?> ResolveVisibleCfiAsync(EpubReadingPosition position,CancellationToken token)
    {
        if(Document?.ResolveCfi(position.Cfi??"") is not { } target||engine is null)return null;
        var steps=target.Location.LocalPath[1..].Split('/').Select(int.Parse).ToArray();
        await engine.Value.InvokeReadingScript("window.__lazycatAnchor.clear();true");
        var json=await engine.Value.InvokeReadingScript("JSON.stringify(window.__lazycatCfi.resolve("+JsonSerializer.Serialize(new{steps,character=target.Location.CharacterOffset,assertions=target.Location.Assertions,before=target.Location.Before,after=target.Location.After})+"))");
        token.ThrowIfCancellationRequested();
        if(string.IsNullOrEmpty(json)||json=="null")return null;
        using var data=JsonDocument.Parse(json);
        return position with{DomPath=data.RootElement.GetProperty("dom").GetString(),CharacterOffset=data.RootElement.GetProperty("character").GetInt32()};
    }
    public Task NavigateCfiAsync(string cfi,CancellationToken token=default)=>Document?.ResolveCfi(cfi) is { } target
        ?RestorePositionAsync(new(target.Chapter,0,target.Location.CharacterOffset,Cfi:cfi),token):Task.CompletedTask;
    private static object? CfiParameters(EpubDocument document,string? cfi)=>cfi is not null&&document.ResolveCfi(cfi) is { } target
        ?new{steps=target.Location.LocalPath[1..].Split('/').Select(int.Parse).ToArray(),character=target.Location.CharacterOffset,
            assertions=target.Location.Assertions,before=target.Location.Before,after=target.Location.After}:null;
}
