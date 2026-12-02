using System.Text.Json;
using LazyCat.Core;

namespace LazyCat.Controls;

internal static class ReadingWebFind
{
    internal sealed record Position(string Dom, int Character);
    internal sealed record ReadResult(int Count, int Before, Position? Point);

    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);

    internal static string Search(string query, int occurrence = -1, object? point = null, bool fromViewport = false) =>
        "JSON.stringify(window.__lazycatFind.read(" + JsonSerializer.Serialize(query) + "," + occurrence + ","
        + JsonSerializer.Serialize(point, json) + "," + (fromViewport ? "true" : "false") + "))";

    internal static ReadResult Parse(string? value) => value is null
        ? throw new IOException("无法读取正文以查找。")
        : JsonSerializer.Deserialize<ReadResult>(value, json) ?? throw new IOException("无法读取正文以查找。");

    internal static string Serialize<T>(T value) => JsonSerializer.Serialize(value, json);

    internal const string SelectedText = """
        (()=>{
          const direct=window.__lazycatFind?.selectedText()||'';
          if(direct)return direct;
          const frames=Array.from(document.querySelectorAll('iframe')).filter(frame=>{
            const b=frame.getBoundingClientRect();
            return b.width>0&&b.height>0&&b.right>0&&b.bottom>0&&b.left<innerWidth&&b.top<innerHeight;
          });
          const focused=document.activeElement;
          const index=frames.indexOf(focused);
          if(index>=0)frames.unshift(...frames.splice(index,1));
          for(const frame of frames){
            try{
              const text=frame.contentWindow?.__lazycatFind?.selectedText();
              if(text)return text;
            }catch{}
          }
          return '';
        })()
        """;

    internal static readonly string Script = """
        (()=>{
          if(window.__lazycatFind)return true;
          const root=document.documentElement, body=document.body||root;
          const sheet=document.createElementNS('http://www.w3.org/1999/xhtml','style');
          sheet.textContent=':root,:root body *{user-select:none!important;-webkit-user-select:none!important}'
            +':root[data-lazycat-find-select] body,:root[data-lazycat-find-select] body *{user-select:text!important;-webkit-user-select:text!important;cursor:text!important}'
            +':root[data-lazycat-find-select] body a[href],:root[data-lazycat-find-select] body a[href] *{cursor:pointer!important}'
            +'[data-lazycat-find-paper]{isolation:isolate!important}';
          (document.head||root).appendChild(sheet);
          const ignored='script,style,noscript,template,svg,[hidden],[data-lazycat-reading-boundary],[data-lazycat-find-ink],[data-lazycat-hold-feedback]';
          const locate=(point)=>{
            if(!point)return null;
            if(window.__lazycatAnchor)return window.__lazycatAnchor.locate(point);
            let n=body;for(const i of (point.dom?point.dom.split('/'):[]))n=n?.childNodes[+i];
            if(n?.nodeType!==3)return n;
            const r=document.createRange();r.setStart(n,Math.min(n.length,point.character||0));r.collapse(true);return r;
          };
          const position=(node,offset)=>{
            const logical=window.__lazycatAnchor?.logical(node,offset)||{node,character:offset};
            let n=logical.node;const path=[];
            for(;n!==body&&n?.parentNode;n=n.parentNode){
              const parent=n.parentNode,i=Array.prototype.indexOf.call(parent.childNodes,n);
              path.push(window.__lazycatAnchor?window.__lazycatAnchor.index(parent,i):i);
            }
            return {dom:path.reverse().join('/'),character:logical.character};
          };
          const hasBox=r=>Array.from(r.getClientRects()).some(b=>b.width>0&&b.height>0);
          const boxAt=(node,offset)=>{
            if(node?.nodeType!==3||!node.length)return null;
            const r=document.createRange();
            const start=Math.min(offset,node.length-1);
            r.setStart(node,start);r.setEnd(node,start+1);
            return r;
          };
          const visible=(r,bounds)=>{
            return Array.from(r.getClientRects()).some(b=>b.right>bounds.left&&b.left<bounds.right&&b.bottom>bounds.top&&b.top<bounds.bottom);
          };
          const viewport=()=>({left:0,top:0,right:window.innerWidth,bottom:window.innerHeight});
          function readMatches(query,ordinal,point,fromViewport){
            if(!query||root.localName==='svg')return {count:0,before:0,range:null};
            const pieces=[], chunks=[];
            const walker=document.createTreeWalker(body,NodeFilter.SHOW_TEXT);
            const range=document.createRange(), styles=new WeakMap();
            let n,previous=null,length=0;
            const style=e=>{let s=styles.get(e);if(!s){s=getComputedStyle(e);styles.set(e,s)}return s};
            const block=e=>{while(e&&e!==body&&/^(inline|contents)/.test(style(e).display))e=e.parentElement;return e};
            while(n=walker.nextNode()){
              const parent=n.parentElement;
              if(!n.length||!parent||parent.closest(ignored)||style(parent).visibility!=='visible')continue;
              range.selectNodeContents(n);
              if(!hasBox(range)&&n.data.trim())continue;
              const owner=block(parent);
              if(previous&&previous!==owner){chunks.push('\n');length++}
              previous=owner;
              const original=window.__lazycatWriting?.original(n);
              const text=original?.length===n.length?original:n.data;
              pieces.push({start:length,end:length+text.length,node:n});chunks.push(text);length+=text.length;
            }
            const at=i=>{
              let lo=0,hi=pieces.length;
              while(lo<hi){const mid=(lo+hi)>>>1;if(pieces[mid].end<=i)lo=mid+1;else hi=mid}
              const p=pieces[lo];return p&&i>=p.start?p:null;
            };
            const current=point?locate(point):null;
            const cursor=fromViewport&&!point?(window.__lazycatAnchor?.first()?.range||
              document.caretRangeFromPoint?.(Math.max(12,body.getBoundingClientRect().left+12),10)):null;
            const readingPoint=current||cursor;
            // Escape the literal before using a zero-width lookahead for overlapping matches.
            const escaped=query.replace(/[.*+?^${}()|[\]\\]/g,'\\$&');
            const pattern=new RegExp('(?=('+escaped+'))','giu');
            const text=chunks.join('');
            let count=0,before=0,target=null,m;
            while(m=pattern.exec(text)){
              const start=m.index,end=start+m[1].length;
              pattern.lastIndex=start+(text.codePointAt(start)>65535?2:1);
              const first=at(start),last=at(end-1);
              if(!first||!last)continue;
              if(readingPoint&&readingPoint.startContainer){
                range.setStart(first.node,start-first.start);range.collapse(true);
                if(range.compareBoundaryPoints(window.Range.START_TO_START,readingPoint)<0)before++;
              }else if(readingPoint&&first.node.compareDocumentPosition(readingPoint)&window.Node.DOCUMENT_POSITION_FOLLOWING)before++;
              if(count++===ordinal){
                target=document.createRange();target.setStart(first.node,start-first.start);target.setEnd(last.node,end-last.start);
              }
            }
            return {count,before,range:target};
          }
          let currentRange=null,scope=null,paintPending=false,gesture=false;
          let paintedQuery=null,paintedOrdinal=-1,acceptedSelection=null;
          const layers=new Map();
          function removeLayer(host,layer){
            layer.remove();host.removeAttribute('data-lazycat-find-paper');layers.delete(host);
          }
          function clearPaint(){
            for(const [host,layer] of layers)removeLayer(host,layer);
          }
          function paintBounds(host){
            const bounds=viewport();
            for(let e=host;e&&e!==root;e=e.parentElement){
              const style=getComputedStyle(e);
              if(style.display==='contents'||style.display==='inline'||style.overflowX==='visible'&&style.overflowY==='visible')continue;
              const b=e.getBoundingClientRect();
              if(style.overflowX!=='visible'){bounds.left=Math.max(bounds.left,b.left);bounds.right=Math.min(bounds.right,b.right)}
              if(style.overflowY!=='visible'){bounds.top=Math.max(bounds.top,b.top);bounds.bottom=Math.min(bounds.bottom,b.bottom)}
            }
            return bounds;
          }
          function redraw(){
            paintPending=false;
            if(!currentRange)return;
            const boxes=new Map();
            const hit=currentRange;
            const walker=document.createTreeWalker(hit.commonAncestorContainer,NodeFilter.SHOW_TEXT);
            walker.currentNode=hit.startContainer;
            const fragment=document.createRange();
            for(let node=walker.currentNode;node;node=walker.nextNode()){
              let host=node.parentElement;
              while(host&&getComputedStyle(host).display==='contents')host=host.parentElement;
              if(host&&!host.closest(ignored)&&getComputedStyle(host).visibility==='visible'){
                fragment.setStart(node,node===hit.startContainer?hit.startOffset:0);
                fragment.setEnd(node,node===hit.endContainer?hit.endOffset:node.length);
                const clip=paintBounds(host);
                for(const b of fragment.getClientRects()){
                  const left=Math.max(b.left,clip.left),top=Math.max(b.top,clip.top);
                  const right=Math.min(b.right,clip.right),bottom=Math.min(b.bottom,clip.bottom);
                  if(left>=right||top>=bottom)continue;
                  if(!boxes.has(host))boxes.set(host,[]);
                  boxes.get(host).push({left,top,right,bottom});
                }
              }
              if(node===hit.endContainer)break;
            }
            for(const [host,layer] of layers)if(!boxes.has(host))removeLayer(host,layer);
            for(const [host,rects] of boxes){
              let layer=layers.get(host);
              if(!layer){
                // The host's background paints below this layer and its original glyphs paint above it.
                host.setAttribute('data-lazycat-find-paper','');
                layer=document.createElementNS('http://www.w3.org/1999/xhtml','span');
                layer.setAttribute('data-lazycat-find-ink','');layer.setAttribute('aria-hidden','true');
                layer.style.cssText='all:initial!important;display:block!important;position:absolute!important;inset:0!important;pointer-events:none!important;z-index:-1!important;';
                host.appendChild(layer);layers.set(host,layer);
              }
              // Fixed-layout books can translate and scale the root. Ranges are measured in viewport pixels.
              const overlay=layer.getBoundingClientRect();
              const sx=overlay.width/layer.offsetWidth,sy=overlay.height/layer.offsetHeight;
              const fragments=document.createDocumentFragment();
              if(Number.isFinite(sx)&&Number.isFinite(sy)&&sx>0&&sy>0){
                for(const {left,top,right,bottom} of rects){
                  const part=document.createElementNS('http://www.w3.org/1999/xhtml','span');
                  part.style.cssText='all:initial!important;display:block!important;position:absolute!important;pointer-events:none!important;background-color:__LAZYCAT_MATCH_BACKGROUND__!important;';
                  const metrics={left:(left-overlay.left)/sx,top:(top-overlay.top)/sy,width:(right-left)/sx,height:(bottom-top)/sy};
                  for(const [name,value] of Object.entries(metrics))part.style.setProperty(name,value+'px','important');
                  fragments.appendChild(part);
                }
              }
              layer.replaceChildren(fragments);
            }
          }
          const queuePaint=()=>{if(currentRange&&!paintPending){paintPending=true;window.requestAnimationFrame(redraw)}};
          addEventListener('scroll',queuePaint,{passive:true,capture:true}); addEventListener('resize',queuePaint);
          document.addEventListener('load',queuePaint,true);
          document.fonts?.addEventListener('loadingdone',queuePaint);
          const clear=()=>{
            currentRange=null;scope=null;clearPaint();
            paintedQuery=null;paintedOrdinal=-1;
            if(manualScope)return;
            gesture=false;acceptedSelection=null;
            root.removeAttribute('data-lazycat-find-select');
            window.getSelection()?.removeAllRanges();
          };
          let manualScope=null;
          function allows(node,offset,viewOnly){
            const active=manualScope||scope;
            if(!active)return false;
            const r=boxAt(node,offset);if(!r||!hasBox(r)||viewOnly&&!visible(r,viewport()))return false;
            if(active.pageMin!==undefined){
              const p=window.__lazycatPages?.pageFor(r)??0;
              return p>=active.pageMin&&p<=active.pageMax;
            }
            const bounds=active.bounds?.()||active.viewportBounds;
            if(!bounds&&currentRange){
              const b=currentRange.getBoundingClientRect();
              const direction=active.direction>=0;
              return r.getBoundingClientRect().bottom>b.top-window.innerHeight*(direction?1:4)
                &&r.getBoundingClientRect().top<b.top+window.innerHeight*(direction?5:2);
            }
            if(!bounds)return false;
            const b=r.getBoundingClientRect();return b.bottom>bounds.top&&b.top<bounds.bottom;
          }
          const allowsPoint=e=>{
            if(!(manualScope||scope)||e.target?.closest?.('a[href],input,button,[contenteditable]'))return false;
            const caret=document.caretRangeFromPoint?.(e.clientX,e.clientY)
              ||(()=>{const p=document.caretPositionFromPoint?.(e.clientX,e.clientY);if(!p)return null;
                const r=document.createRange();r.setStart(p.offsetNode,p.offset);return r})();
            return !!caret&&allows(caret.startContainer,caret.startOffset,true);
          };
          function markPointer(e){
            const allowed=allowsPoint(e);
            root.toggleAttribute('data-lazycat-find-select', allowed||gesture);
            return allowed;
          }
          document.addEventListener('pointermove',markPointer,true);
          document.addEventListener('pointerdown',e=>{if(e.button===0){gesture=markPointer(e);root.toggleAttribute('data-lazycat-find-select',gesture)}},true);
          document.addEventListener('pointerup',e=>{gesture=false;markPointer(e)},true);
          document.addEventListener('pointercancel',()=>{gesture=false;root.removeAttribute('data-lazycat-find-select')});
          document.addEventListener('selectstart',e=>{if(!gesture)e.preventDefault()},true);
          document.addEventListener('paste',e=>{if(manualScope||scope)e.preventDefault()},true);
          function guardSelection(){
            if(!(manualScope||scope))return;
            const s=window.getSelection();
            if(!s?.rangeCount||s.isCollapsed){acceptedSelection=null;return}
            if(allows(s.anchorNode,s.anchorOffset,false)&&allows(s.focusNode,s.focusOffset,false)){
              acceptedSelection=[s.anchorNode,s.anchorOffset,s.focusNode,s.focusOffset];return;
            }
            if(acceptedSelection&&s.anchorNode===acceptedSelection[0]&&s.anchorOffset===acceptedSelection[1]
              &&allows(acceptedSelection[2],acceptedSelection[3],false))s.setBaseAndExtent(...acceptedSelection);
            else s.collapse(s.anchorNode,s.anchorOffset);
          }
          document.addEventListener('selectionchange',guardSelection);
          document.addEventListener('copy',guardSelection,true);
          let open=false, sendFindCommand=null;
          document.addEventListener('keydown',e=>{
            if((!open&&!manualScope)||e.defaultPrevented||e.isComposing||e.ctrlKey||e.metaKey||e.altKey
              ||e.target?.closest?.('input,textarea,select,button,[contenteditable]'))return;
            const command=e.key==='Escape'?(open?'find-close':'selection-close'):open&&e.key==='Enter'?(e.shiftKey?'find-previous':'find-next'):null;
            if(!command)return;
            e.preventDefault();e.stopImmediatePropagation();
            if(sendFindCommand)sendFindCommand(command);
            else invokeCSharpAction(JSON.stringify({kind:'command',command,url:location.href}));
          },true);
          window.__lazycatFind={
            setOpen:(enabled,send)=>{open=enabled;sendFindCommand=send;if(!open)clear();return true},
            setSelection:(settings,send)=>{
              const wasActive=!!manualScope;
              manualScope=settings;
              if(send)sendFindCommand=send;
              if(wasActive&&!settings){
                gesture=false;acceptedSelection=null;root.removeAttribute('data-lazycat-find-select');
                window.getSelection()?.removeAllRanges();
              }else if(settings)guardSelection();
              return true;
            },
            read:(query,ordinal=-1,point=null,fromViewport=false)=>{
              const result=readMatches(query,ordinal,point,fromViewport);
              const r=result.range;return {count:result.count,before:result.before,point:r?position(r.startContainer,r.startOffset):null};
            },
            mark:(query,ordinal,nextScope,reveal=false)=>{
              if(!query){clear();return true}
              const isSame=paintedQuery===query&&paintedOrdinal===ordinal;
              if(!isSame&&ordinal>=0&&!manualScope){window.getSelection()?.removeAllRanges();acceptedSelection=null}
              const r=ordinal<0?null:isSame&&currentRange?.startContainer.isConnected
                &&!currentRange.collapsed?currentRange:readMatches(query,ordinal,null,false).range;
              currentRange=r;scope=nextScope;paintedQuery=query;paintedOrdinal=ordinal;
              if(manualScope||scope)guardSelection();
              else{
                gesture=false;acceptedSelection=null;
                root.removeAttribute('data-lazycat-find-select');window.getSelection()?.removeAllRanges();
              }
              if(r&&reveal){
                r.startContainer.parentElement?.scrollIntoView({block:'nearest',inline:'nearest'});
                window.scrollBy(0,r.getBoundingClientRect().top-window.innerHeight/4);
              }
              if(r)redraw();else clearPaint();
              return ordinal<0||!!r;
            },
            selectedText:()=>{
              if(!(manualScope||scope))return '';
              guardSelection();
              return window.getSelection()?.toString()||'';
            },
            range:()=>currentRange,active:()=>!!(manualScope||scope),allowsPoint,clear
          };
          return true;
        })()
        """.Replace("__LAZYCAT_MATCH_BACKGROUND__", ReadingPaperColors.FindMatchBackground, StringComparison.Ordinal);
}
