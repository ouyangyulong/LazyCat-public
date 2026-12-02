using System.Text.Json;
using Avalonia;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Media;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    public event Action<ReadingPointerPhase,Point,MouseButton>? HostPointer;
    private NativeWebView? holdFeedbackView;
    private long holdFeedbackRevision;

    internal bool ShowHoldFeedback(Point press, Point position, double progress, Color color)
    {
        if (!ready) return false;
        NativeWebView? target = null;
        Point local = default;
        foreach (var (web, _, _) in VisibleLeaves())
        {
            if (!web.IsEffectivelyVisible || MacWebPageSnapshot.IsContentHidden(web)
                || web.Bounds.Width < ReadingHoldIndicator.DisplaySize || web.Bounds.Height < ReadingHoldIndicator.DisplaySize
                || this.TranslatePoint(position, web) is not { } offset) continue;
            var bounds = new Rect(web.Bounds.Size);
            var containsPress = this.TranslatePoint(press, web) is { } pointer && bounds.Contains(pointer);
            if (!containsPress && (target is not null || !bounds.Contains(offset))) continue;
            target = web;
            local = ReadingHoldIndicator.ClampPosition(offset, bounds.Size);
            if (containsPress) break;
        }
        if (!ReferenceEquals(target, holdFeedbackView)) HideHoldFeedback();
        if (target is null) return false;
        holdFeedbackView = target;
        var value = JsonSerializer.Serialize(new { x = local.X, y = local.Y, progress = Math.Clamp(progress, 0, 1),
            track = ReadingHoldIndicator.CssColor(color) });
        _ = UpdateHoldFeedbackAsync(target, value, ++holdFeedbackRevision);
        return true;
    }

    internal void HideHoldFeedback()
    {
        if (holdFeedbackView is not { } view) return;
        holdFeedbackView = null;
        _ = UpdateHoldFeedbackAsync(view, "null", ++holdFeedbackRevision);
    }

    internal static async Task UpdateHoldFeedbackAsync(NativeWebView web, string value, long revision)
    {
        try
        {
            await web.InvokeReadingScript(FormattableString.Invariant($"window.__lazycatPointer?.feedback({value},{revision});true"));
        }
        catch(Exception error) {System.Diagnostics.Trace.WriteLine("EPUB hold feedback: "+error.GetType().Name);}
    }
    private const string ScrollPointerBridgeScript = """
    (()=>{
      let owner=null;
      window.__lazycatStripPointer={
        forward:(frame,state)=>{
          if(state.phase==='Pressed')owner=frame;
          else if(owner!==frame)return;
          if(state.phase==='Released'||state.phase==='Canceled')owner=null;
          const bounds=frame.getBoundingClientRect();
          invokeCSharpAction(JSON.stringify({...state,url:location.href,x:state.x+bounds.left,y:state.y+bounds.top}));
        },
        cancel:()=>{
          owner?.contentWindow?.__lazycatPointer?.cancel('scroll');
          owner=null;
          window.__lazycatPointer?.cancel('scroll');
        }
      };
    })()
    """;

    internal static readonly string PointerScript=$$$"""
    (()=>{
      if(window.__lazycatPointer)return true;
      // Reading gestures own the text surface; do not advertise text selection.
      // Keep this separate from appearance overrides so restoring book styles
      // or changing paper colors cannot bring the text cursor back.
      const pointerStyle=document.createElement('style');pointerStyle.id='lazycat-reader-pointer';
      pointerStyle.textContent=':root,:root *{cursor:default!important;-webkit-user-select:none!important;user-select:none!important}:root a[href],:root a[href] *{cursor:pointer!important}';
      (document.head||document.documentElement).appendChild(pointerStyle);
      const hold={{{ReadingHoldIndicator.WebStyle}}};
      const svgNamespace='http://www.w3.org/2000/svg';
      const root=document.documentElement;
      const svgPage=root.namespaceURI===svgNamespace;
      const center=hold.designSize/2;
      let active=null,indicator=null,track=null,arcs=[],lastFeedback=0;
      const feedback=(p,revision)=>{
        if(revision!==undefined){if(revision<lastFeedback)return;lastFeedback=revision}
        if(!p){if(indicator)indicator.remove();indicator=null;track=null;arcs=[];return}
        if(!indicator){
          indicator=document.createElementNS(svgNamespace,'svg');
          indicator.setAttribute('aria-hidden','true');
          indicator.setAttribute('data-lazycat-hold-feedback','');
          indicator.setAttribute('viewBox','0 0 '+hold.designSize+' '+hold.designSize);
          indicator.setAttribute('width',hold.size);
          indicator.setAttribute('height',hold.size);
          indicator.style.cssText='all:initial!important;display:block!important;pointer-events:none!important;z-index:2147483647!important;width:'+hold.size+'px!important;height:'+hold.size+'px!important;';
          if(!svgPage)indicator.style.setProperty('position','fixed','important');
          const stroke=(color,width,elapsed)=>{
            const circle=document.createElementNS(svgNamespace,'circle');
            circle.setAttribute('cx',center);circle.setAttribute('cy',center);circle.setAttribute('r',hold.radius);
            circle.style.cssText='fill:none!important;stroke-linecap:butt!important;stroke-width:'+width+'px!important;';
            circle.style.setProperty('stroke',color,'important');
            if(elapsed){
              circle.setAttribute('pathLength','1');
              circle.setAttribute('transform','rotate(-90 '+center+' '+center+')');
              arcs.push(circle);
            }else circle.style.setProperty('stroke-dasharray','none','important');
            indicator.appendChild(circle);
            return circle;
          };
          stroke(hold.outline,hold.outlineWidth,false);
          track=stroke(p.track,hold.trackWidth,false);
          stroke(hold.elapsedOutline,hold.elapsedOutlineWidth,true);
          stroke(hold.elapsed,hold.elapsedWidth,true);
          root.appendChild(indicator);
        }
        const x=Math.max(0,Math.min(window.innerWidth-hold.size,p.x)),y=Math.max(0,Math.min(window.innerHeight-hold.size,p.y));
        if(svgPage){
          const viewport=root.getScreenCTM()?.inverse().translate(x,y);
          if(viewport){
            indicator.style.setProperty('transform-origin','0 0','important');
            indicator.style.setProperty('transform','matrix('+[viewport.a,viewport.b,viewport.c,viewport.d,viewport.e,viewport.f].join(',')+')','important');
          }
        }else{
          indicator.style.setProperty('left',x+'px','important');
          indicator.style.setProperty('top',y+'px','important');
        }
        track.style.setProperty('stroke',p.track,'important');
        for(const arc of arcs)arc.style.setProperty('stroke-dasharray',p.progress+' 1','important');
      };
      const send=(phase,e,button,reason=null)=>invokeCSharpAction(JSON.stringify({kind:'pointer',url:location.href,phase,button,x:e.clientX,y:e.clientY,reason}));
      const cancel=(reason='cancel')=>{if(active){send('Canceled',{clientX:active.x,clientY:active.y},active.button,reason);active=null}feedback(null)};
      document.addEventListener('contextmenu',e=>e.preventDefault());
      document.addEventListener('pointerdown',e=>{
        if(active)cancel();
        const scrolling=!!(window.__lazycatStripFrame||window.__lazycatStripPointer||window.__lazycatFindContinuous);
        if(e.pointerType!=='mouse'||![0,2].includes(e.button)||scrolling&&e.button!==2||e.ctrlKey||e.metaKey||e.altKey||e.shiftKey
          ||e.target.closest('input,textarea,select,button')||e.target.isContentEditable||!scrolling&&e.target.closest('[data-lazycat-image-scroll]')
          ||e.button===0&&e.target.closest('a[href]'))return;
        const selecting=e.button===0&&window.__lazycatFind?.allowsPoint(e);
        if(!selecting)e.preventDefault();
        active={id:e.pointerId,button:e.button,x:e.clientX,y:e.clientY,moved:false,selecting};
        if(!selecting){try{document.documentElement.setPointerCapture(e.pointerId)}catch{}}
        send('Pressed',e,e.button);
      },true);
      document.addEventListener('pointermove',e=>{
        if(!active||e.pointerId!==active.id||active.moved)return;
        if(Math.abs(e.clientX-active.x)>4||Math.abs(e.clientY-active.y)>4){active.moved=true;send('Moved',e,active.button)}
      },true);
      document.addEventListener('pointerup',e=>{
        if(!active){
          // The press may have started on the animation while this DOM was hidden.
          // The host validates that a matching reader gesture is still pending.
          // A host-owned press can land over a link or control after handoff.
          // Forward its release; the host checks the original gesture/source.
          // A publisher link without a matching reading press remains a no-op.
          if(e.pointerType==='mouse'&&[0,2].includes(e.button)&&!e.ctrlKey&&!e.metaKey&&!e.altKey&&!e.shiftKey)
            send('Released',e,e.button);
          return;
        }
        if(active.id!==e.pointerId)return;
        const a=active;active=null;if(!a.selecting)e.preventDefault();feedback(null);send('Released',e,a.button);
        if(document.documentElement.hasPointerCapture(e.pointerId))document.documentElement.releasePointerCapture(e.pointerId);
      },true);
      document.addEventListener('pointercancel',()=>cancel('pointercancel'),true);document.addEventListener('lostpointercapture',()=>cancel('lostpointercapture'),true);
      addEventListener('blur',()=>cancel('blur'));addEventListener('pagehide',()=>cancel('pagehide'));
      window.__lazycatPointer={feedback,cancel};return true;
    })()
    """;
}
