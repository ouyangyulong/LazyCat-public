using Avalonia;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    // Native producers stay platform-specific. Tests may exercise this ownership
    // policy with WK snapshots; production enables it only for Windows.
    private bool usePreparedTurnFrames=OperatingSystem.IsWindows();
    private ResourceLease<WebPageTurnFrame>? retainedTurnFrame;
    private TurnFrameIdentity? retainedTurnIdentity;
    private long turnFrameCaptures,turnFrameCacheHits,turnFrameInvalidations;
    private sealed record TurnFrameIdentity(EpubDocument Document,int Generation,int PeerGeneration,
        string Layout,LeafLocation First,LeafLocation? Second,Size Size,double Scale,string? Footer,string Pixels);
    private int RetainedTurnPages => retainedTurnFrame is null ? 0 : retainedTurnIdentity?.Second is null ? 1 : 2;
    private TurnFrameIdentity? FrameIdentity(string pixels)=>Document is { } document
        ?new(document,generation,peerGeneration,LayoutKey,FirstLeaf,secondLeaf,pageSurface.Bounds.Size,Avalonia.Controls.TopLevel.GetTopLevel(this)?.RenderScaling??1,paperNumberIdentity,pixels):null;

    private void ClearRetainedTurnFrame()
    {
        var old=retainedTurnFrame;retainedTurnFrame=null;retainedTurnIdentity=null;old?.Dispose();
    }
    public void TrimTurnFrames()
    {
        var underPressure=ResourceBudget.Shared.UnderPressure;
        if(underPressure&&fixedTurnLayout is not null)ClearFixedTurnFrames();
        if(flowTurnLayout is { } flow&&(underPressure||CurrentFlowTurnLayout()!=flow))ClearFlowTurnFrames();
        if(underPressure&&comicPrefetchPlan.Length>0)ClearBookPrefetch();
        else if(!underPressure&&comicPrefetchPlan.Length==0&&Interaction.CanNavigate
            &&(Document?.PresentationAt(ChapterIndex).Layout==EpubLayout.PrePaginated||flowTurnLayout is null))ScheduleBookPrefetch();
        if(retainedTurnFrame is null)return;
        if(!usePreparedTurnFrames||!TurnAnimationEnabled||underPressure
            ||retainedTurnIdentity!=FrameIdentity(retainedTurnIdentity?.Pixels??"")
            ||Document is not { } doc||SourceVersion.Capture(doc.Path)!=new SourceVersion(true,doc.SourceLength,doc.SourceModifiedUtc))
            ClearRetainedTurnFrame();
    }
    private async Task<TurnFrameIdentity?> ReadTurnFrameIdentityAsync(CancellationToken token,bool arm=false)
    {
        if(!usePreparedTurnFrames||!TurnAnimationEnabled||ResourceBudget.Shared.UnderPressure)return null;
        try
        {
            await RefreshPaperNumbersAsync().WaitAsync(token);
            var before=FrameIdentity("");if(before is null)return null;
            var leaves=VisibleLeaves();var revisions=new List<string>();
            foreach(var leaf in leaves)
            {
                var value=await leaf.Web.InvokeReadingScript(FrameRevisionScript+";window.__lazycatFrameRevision.read("+(arm?"true":"false")+")");
                token.ThrowIfCancellationRequested();
                if(!long.TryParse(value,out var revision)||revision<0)return null;
                revisions.Add(value!);
            }
            return before==FrameIdentity("")?before with{Pixels=string.Join("/",revisions)}:null;
        }
        catch(OperationCanceledException){throw;}
        catch(Exception error)
        {
            ClearRetainedTurnFrame();
            System.Diagnostics.Trace.WriteLine("EPUB frame eligibility: "+error.Message);
            return null;
        }
    }

    private async Task<ResourceLease<WebPageTurnFrame>?> TakeRetainedTurnFrameAsync(CancellationToken token)
    {
        TrimTurnFrames();
        if(retainedTurnFrame is null)return null;
        var frame=retainedTurnFrame;var identity=retainedTurnIdentity;
        var current=await ReadTurnFrameIdentityAsync(token);
        if(!ReferenceEquals(retainedTurnFrame,frame))return null;
        if(current is null||current!=identity){ClearRetainedTurnFrame();return null;}
        // Transfer ownership; invalidation must never dispose a frame in use by
        // an animation. Its original reservations follow the same lease.
        retainedTurnFrame=null;retainedTurnIdentity=null;turnFrameCacheHits++;
        return frame;
    }
    private async Task<bool> RetainTurnFrameAsync(ResourceLease<WebPageTurnFrame> frame,TurnFrameIdentity captured,CancellationToken token)
    {
        if(flowTurnLeaves.Count+(captured.Second is null?1:2)>ReadingPrefetchWindow.MaximumPages)return false;
        var revision=turnFrameInvalidations;
        var current=await ReadTurnFrameIdentityAsync(token,arm:true);
        if(current is null||current!=captured||revision!=turnFrameInvalidations||ResourceBudget.Shared.UnderPressure)return false;
        ClearRetainedTurnFrame();retainedTurnIdentity=current;retainedTurnFrame=frame;
        return true;
    }

    private const string FrameRevisionScript="""
    (()=>{
      if(window.__lazycatFrameRevision)return;
      let revision=0,armed=false,eligibilityDirty=true,stable=false;
      const liveContent='img,svg,canvas,video,object,embed,a[href],input,textarea,select,button,[tabindex],[contenteditable]:not([contenteditable="false"])';
      const relevant=record=>{
        const e=record.target.nodeType===1?record.target:record.target.parentElement;
        if(e&&e.closest('[data-lazycat-page-number]'))return false;
        if(record.type==='attributes')return ['style','src','srcset','href','contenteditable','tabindex'].includes(record.attributeName);
        if(e&&e.closest('style'))return true;
        const selector='style,link,[style],'+liveContent;
        return record.type==='childList'&&[...record.addedNodes,...record.removedNodes].some(n=>n.nodeType===1
          &&!n.hasAttribute('data-lazycat-page-number')&&(n.matches(selector)||n.querySelector(selector)));
      };
      const dirty=records=>{revision++;if(!Array.isArray(records)||records.some(relevant))eligibilityDirty=true;
        if(armed){armed=false;invokeCSharpAction(JSON.stringify({kind:'frame-dirty',url:location.href}))}};
      const observer=new MutationObserver(records=>dirty(records));
      observer.observe(document.documentElement,{subtree:true,childList:true,attributes:true,characterData:true});
      for(const event of ['load','error'])document.addEventListener(event,dirty,true);
      for(const event of ['pointerover','pointerout','focusin','focusout','selectionchange'])document.addEventListener(event,()=>dirty([]),true);
      addEventListener('resize',()=>dirty([]));
      if(document.fonts)for(const event of ['loading','loadingdone','loadingerror'])document.fonts.addEventListener(event,dirty);
      // Raster animations do not cause DOM mutations. Keep this first cache
      // restricted to text chapters; image/SVG/canvas chapters and CSS image
      // backgrounds take fresh captures. Reading and image quality are unchanged.
      const cssImages=style=>['background-image','border-image-source','list-style-image','mask-image']
        .some(name=>{const v=style.getPropertyValue(name);return v&&!/^(none|initial|inherit|unset|revert|revert-layer)$/i.test(v.trim())})
        ||/(?:url|image|image-set|cross-fade|var)\s*\(/i.test(style.getPropertyValue('content')||'');
      const rulesHaveImages=(rules,seen=new Set())=>Array.from(rules).some(rule=>{
        if(rule.style&&cssImages(rule.style))return true;
        if(rule.cssRules&&rulesHaveImages(rule.cssRules,seen))return true;
        if(rule.styleSheet&&!seen.has(rule.styleSheet)){seen.add(rule.styleSheet);return rulesHaveImages(rule.styleSheet.cssRules,seen)}
        return false;
      });
      const cacheable=()=>{
        if(document.readyState!=='complete'||document.fonts&&document.fonts.status!=='loaded')return false;
        if(document.getAnimations&&document.getAnimations().some(a=>a.playState!=='finished'&&a.playState!=='idle'))return false;
        // Inspect authored CSS only when its inputs change, never scan dense
        // chapter style rules again just because a page-number marker moved.
        if(!eligibilityDirty)return stable;
        eligibilityDirty=false;stable=false;
        if(document.querySelector(liveContent))return false;
        if(Array.from(document.querySelectorAll('[style]')).some(e=>cssImages(e.style)))return false;
        try{if(Array.from(document.styleSheets).some(sheet=>rulesHaveImages(sheet.cssRules)))return false}catch{return false}
        stable=true;return true;
      };
      window.__lazycatFrameRevision={read:arm=>{const pending=observer.takeRecords();if(pending.length)dirty(pending);const ok=cacheable();if(arm!==null)armed=!!arm&&ok;return ok?String(revision):'-1'}};
    })()
    """;
}
