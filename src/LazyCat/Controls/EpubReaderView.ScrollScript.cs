namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private const string ChapterStripScript = """
    ((sources,initialAppearance,backdrop,scrollWindow,contents,install)=>{
      const {gap,before:groupsBefore,minimumAfter,maximumAfter}=scrollWindow;
      const viewport=document.getElementById('reader-scroll');
      const above=viewport.appendChild(document.createElement('div'));
      const below=viewport.appendChild(document.createElement('div'));
      const viewHeight=()=>viewport.clientHeight;
      const scrollTo=y=>{viewport.scrollTop=y};
      const scrollBy=y=>{scrollTo(viewport.scrollTop+y);return true};
      const mounted=new Map(), heights=new Map();
      let appearance=initialAppearance, active=0, target=null, queued=false;
      const estimated=()=>Math.max(160,viewHeight());
      const extent=i=>(heights.get(i)??estimated())+gap;
      const before=i=>{let y=0;for(let j=0;j<i;j++)y+=extent(j);return y};
      const at=y=>{
        y=Math.max(0,y);
        for(let i=0;i<sources.length-1;i++){y-=extent(i);if(y<0)return i}
        return sources.length-1
      };
      const clampIndex=i=>Math.max(0,Math.min(sources.length-1,i));
      let first=0,last=-1;
      const spacers=()=>{
        above.style.height=before(first)+'px';
        const endPadding=Math.max(0,viewHeight()-extent(sources.length-1));
        below.style.height=(Math.max(0,before(sources.length)-before(last+1))+endPadding)+'px';
      };
      const send=o=>invokeCSharpAction(JSON.stringify(o));
      document.body.style.backgroundColor=backdrop;
      const restyle=entry=>{
        const {style,fixed,metrics,frame}=entry;
        frame.contentWindow.__lazycatImages.background(appearance.dark);
        if(fixed)return;
        const background=appearance.background||(appearance.dark?'#242424':'');
        const ink=appearance.dark?'#ededed':'#202124';
        const rules=[
          'html{box-sizing:border-box!important;margin:0!important;padding:0!important;overflow:hidden!important}',
          'body{box-sizing:border-box!important;margin:0!important;padding:'+appearance.margin+'px!important;width:100%!important;min-width:0!important;max-width:100%!important;height:auto!important;min-height:0!important;max-height:none!important;display:flow-root!important;column-count:auto!important;column-width:auto!important;writing-mode:horizontal-tb!important;overflow:visible!important}',
          'img,svg{max-width:100%!important}img{height:auto}pre{white-space:pre-wrap!important}p,li,pre,blockquote{overflow-wrap:anywhere}'
        ];
        if(background)rules.push('html,body{color:'+ink+'!important;background:'+background+'!important}body :is(p,div,span,li,section,article){color:inherit!important;background-color:transparent!important}');
        if(appearance.font!=='系统默认')rules.push('body,body :is(p,div,span,li,h1,h2,h3,h4,h5,h6){font-family:'+JSON.stringify(appearance.font)+'!important}');
        if(appearance.line!==null)rules.push('body,body :is(p,div,li){line-height:'+appearance.line+'!important}');
        if(appearance.letter!==null)rules.push('body,body :is(p,div,li){letter-spacing:'+appearance.letter+'px!important}');
        if(appearance.size!==18)for(let i=0;i<metrics.length;i++)rules.push('[data-reader-font="'+i+'"]{font-size:'+(metrics[i]*appearance.size/18)+'px!important}');
        style.textContent=rules.join('\n');
      };
      const measure=entry=>{
        const {doc,frame,index,section}=entry;
        if(mounted.get(index)!==entry||!doc)return;
        let height;
        if(entry.fixed){
          const r=doc.documentElement;
          const meta=doc.querySelector('meta[name="viewport"]')?.content||'';
          const dim=name=>Number(meta.match(new RegExp(name+'\\s*=\\s*([0-9.]+)','i'))?.[1]);
          const box=r.viewBox?.baseVal;
          const w=dim('width')||box?.width||parseFloat(r.getAttribute('width'))||frame.clientWidth;
          const h=dim('height')||box?.height||parseFloat(r.getAttribute('height'))||estimated();
          const scale=frame.clientWidth/Math.max(1,w);
          height=Math.max(1,h*scale);
          const css=':root{margin:0!important;overflow:hidden!important;width:'+w+'px!important;height:'+h+'px!important;transform:scale('+scale+')!important;transform-origin:0 0!important}body{margin:0!important;width:'+w+'px!important;height:'+h+'px!important}';
          if(entry.style.textContent!==css)entry.style.textContent=css;
        }else{
          const b=doc.body||doc.documentElement;
          height=Math.max(1,b.scrollHeight,b.getBoundingClientRect().bottom);
        }
        height=Math.ceil(Math.max(estimated()*.55,height));
        const old=heights.get(index)??estimated();
        if(height===old)return;
        const retain=section.getBoundingClientRect().bottom<=0;
        heights.set(index,height);section.style.height=height+'px';
        if(index===sources.length-1)spacers();
        if(retain && target===null)scrollBy(height-old);
        queue();
      };
      const keys=e=>{
        if(e.defaultPrevented||e.ctrlKey||e.metaKey||e.altKey||e.target?.closest?.('input,textarea,select,button,[contenteditable]'))return;
        const distance={ArrowDown:44,ArrowUp:-44,PageDown:viewHeight()*.85,PageUp:-viewHeight()*.85,' ':viewHeight()*.85}[e.key];
        if(distance!==undefined){e.preventDefault();scrollBy(distance);return}
        const commands={Escape:'exit',Backspace:'parent',ArrowLeft:'physical-previous',ArrowRight:'physical-next',Home:'first',End:'last',F5:'refresh',F11:'fullscreen'};
        if(commands[e.key]){e.preventDefault();send({kind:'command',command:commands[e.key]})}
      };
      let findOpen=false, selectionOpen=false, findHit=null, matchOffset=null;
      const sendFind=command=>send({kind:'command',command});
      const applyFind=entry=>{
        const find=entry.frame.contentWindow.__lazycatFind;
        if(!find)return;
        find.setOpen(findOpen,sendFind);
        find.setSelection(selectionOpen?{bounds:()=>{
          const local=viewport.getBoundingClientRect().top-entry.frame.getBoundingClientRect().top;
          return {top:local-viewHeight(),bottom:local+viewHeight()*5};
        }}:null,sendFind);
        if(!findHit){find.clear();return}
        const isMatch=entry.index===findHit.chapter;
        const bounds=()=>{
          const match=mounted.get(findHit.chapter)?.frame.contentWindow?.__lazycatFind?.range();
          if(match)matchOffset=match.getBoundingClientRect().top;
          if(matchOffset===null)return null;
          const local=before(findHit.chapter)+matchOffset-viewport.scrollTop
            +viewport.getBoundingClientRect().top-entry.frame.getBoundingClientRect().top;
          const forwards=findHit.direction>=0;
          return {top:local-viewHeight()*(forwards?1:4),bottom:local+viewHeight()*(forwards?5:2)};
        };
        find.mark(findHit.query,isMatch?findHit.occurrence:-1,{bounds});
      };
      const mount=index=>{
        const section=document.createElement('section');
        section.style.height=(heights.get(index)??estimated())+'px';
        const frame=document.createElement('iframe');
        // WebKit silences the reader's own input callbacks without allow-scripts.
        // Authored scripts remain blocked by the chapter response CSP and sanitizer.
        frame.title='章节 '+(index+1);frame.setAttribute('sandbox','allow-same-origin allow-scripts');frame.setAttribute('scrolling','no');
        const entry={index,section,frame,doc:null,failed:false};
        mounted.set(index,entry);
        frame.addEventListener('load',()=>{
          if(mounted.get(index)!==entry)return;
          const doc=frame.contentDocument;
          if(!doc?.documentElement?.hasAttribute('data-lazycat-rendered')){
            if(doc?.URL==='about:blank')return;
            entry.failed=true;section.textContent='无法读取此章节';return;
          }
          entry.doc=doc;
          entry.fixed=doc.documentElement.getAttribute('data-lazycat-layout')==='fixed';
          const childBody=doc.body||doc.documentElement;
          const metrics=entry.fixed?[]:Array.from(childBody.querySelectorAll('p,div,span,h1,h2,h3,h4,h5,h6,li,blockquote,pre,td,th,a,strong,em')).slice(0,50000);
          entry.metrics=metrics.map((node,i)=>{node.setAttribute('data-reader-font',i);return parseFloat(frame.contentWindow.getComputedStyle(node).fontSize)||18});
          const style=doc.createElementNS(doc.documentElement.namespaceURI,'style');
          (doc.head||doc.documentElement).appendChild(style);entry.style=style;
          install(frame.contentWindow,message=>window.__lazycatStripPointer.forward(frame,JSON.parse(message)));
          restyle(entry);
          measure(entry);
          doc.documentElement.setAttribute('data-lazycat-visible','true');
          if(findOpen||selectionOpen)applyFind(entry);
          doc.addEventListener('wheel',e=>{
            if(e.ctrlKey||e.metaKey){e.preventDefault();return}
            if(e.deltaY){e.preventDefault();scrollBy(e.deltaY*(e.deltaMode===1?16:e.deltaMode===2?viewHeight():1))}
          },{passive:false});
          doc.addEventListener('keydown',keys);
          doc.addEventListener('click',e=>{
            const link=e.target.closest?.('a');const href=link?.getAttribute('href')||link?.getAttributeNS('http://www.w3.org/1999/xlink','href');
            if(!href)return;
            e.preventDefault();
            try{const url=new URL(href,doc.baseURI);if(url.origin===location.origin)send({kind:'navigate',target:url.href})}catch{}
          },true);
          if(!entry.fixed){
            entry.observer=new ResizeObserver(()=>measure(entry));
            entry.observer.observe(childBody);
            doc.addEventListener('load',()=>measure(entry),true);
          }
          queue();
        });
        frame.src=sources[index];section.appendChild(frame);
        const next=Array.from(mounted.values()).filter(e=>e.index>index).sort((a,b)=>a.index-b.index)[0];
        viewport.insertBefore(section,next?.section||below);
      };
      const showWindow=index=>{
        const nextFirst=Math.max(0,index-groupsBefore);
        const visibleLast=target===null?at(viewport.scrollTop+viewHeight()-1):index;
        const after=Math.max(minimumAfter,Math.min(maximumAfter,visibleLast-index));
        const nextLast=Math.min(sources.length-1,index+after);
        if(first===nextFirst&&last===nextLast)return;
        const scrollTop=viewport.scrollTop;
        first=nextFirst;last=nextLast;
        for(const [i,entry] of mounted)if(i<first||i>last){
          entry.frame.contentWindow?.__lazycatPointer?.cancel('unmount');
          entry.observer?.disconnect();entry.section.remove();mounted.delete(i);
        }
        if(!mounted.has(index))mount(index);
        for(let i=first;i<=last;i++)if(!mounted.has(i))mount(i);
        spacers();
        // Replacing an iframe can temporarily shrink the native scroll extent.
        // Restore the same offset after its spacer and replacement are in place.
        if(viewport.scrollTop!==scrollTop)scrollTo(scrollTop);
      };
      const chapterAtTop=()=>at(viewport.scrollTop+1);
      const point=(index=active,readingTop=true)=>{
        const entry=mounted.get(index);if(!entry?.doc)return null;
        const {doc,frame,section}=entry, childBody=doc.body||doc.documentElement;
        const top=section.getBoundingClientRect().top;
        const y=readingTop?Math.max(0,Math.min(frame.clientHeight-1,Math.max(0,-top)+appearance.margin+1)):0;
        const x=Math.min(frame.clientWidth-1,appearance.margin+1);
        const caret=doc.caretRangeFromPoint?.(x,y)??doc.caretPositionFromPoint?.(x,y);
        let n=caret?.startContainer||caret?.offsetNode||doc.elementFromPoint(x,y)||childBody;
        const character=caret?.startOffset??caret?.offset??0;
        if(!childBody.contains(n))n=childBody;
        const dom=[];for(let current=n;current&&current!==childBody;current=current.parentNode)
          dom.unshift(Array.prototype.indexOf.call(current.parentNode.childNodes,current));
        const line=parseFloat(frame.contentWindow.getComputedStyle(n.nodeType===3?n.parentElement:n).lineHeight)||18;
        const box=caret?.getBoundingClientRect?.()||(n.nodeType===1?n.getBoundingClientRect():n.parentElement.getBoundingClientRect());
        return {dom:dom.join('/'),character,offset:(box.top+top)/line,...frame.contentWindow.__lazycatCfi.capture(n,character)};
      };
      let bookmarkRevision=-1, bookmarks=[];
      const bookmarkState=()=>{
        const bounds=viewport.getBoundingClientRect(), ids=[];
        for(const bookmark of bookmarks){
          const entry=mounted.get(bookmark.chapter);
          if(!entry?.doc)continue;
          const box=entry.frame.getBoundingClientRect();
          if(box.bottom<=bounds.top||box.top>=bounds.bottom)continue;
          const position=bookmark.dom!==null?bookmark:bookmark.cfi&&entry.frame.contentWindow.__lazycatCfi?.resolve(bookmark.cfi);
          if(!position||position.dom==null)continue;
          const doc=entry.doc;
          let node=doc.body||doc.documentElement;
          for(const index of position.dom?position.dom.split('/'):[])node=node?.childNodes[Number(index)];
          if(!node)continue;
          let rect;
          if(node.nodeType===3){
            const caret=doc.createRange();
            caret.setStart(node,Math.max(0,Math.min(node.length,position.character||0)));
            caret.collapse(true);
            rect=caret.getBoundingClientRect();
          }else if(node.nodeType===1)rect=node.getBoundingClientRect();
          if(!rect||rect.height<=0)continue;
          if(box.top+rect.bottom>bounds.top&&box.top+rect.top<bounds.bottom
            &&box.left+rect.right>=bounds.left&&box.left+rect.left<bounds.right){
              ids.push(bookmark.id);
              if(ids.length===2)break;
          }
        }
        return {revision:bookmarkRevision,ids};
      };
      const contentsAtTop=index=>{
        const entry=mounted.get(index), targets=contents[index];
        if(!entry?.doc||!targets)return null;
        const readingTop=viewport.getBoundingClientRect().top+appearance.margin+1;
        const frameTop=entry.frame.getBoundingClientRect().top;
        let closest=-Infinity, target=null;
        for(const item of targets){
          const anchor=entry.doc.getElementById(item.fragment)||entry.doc.getElementsByName(item.fragment)[0];
          if(!anchor||!anchor.getClientRects().length)continue;
          const top=frameTop+anchor.getBoundingClientRect().top;
          if(top<=readingTop&&top>closest){closest=top;target=item.target}
        }
        return target;
      };
      const emit=()=>{
        const index=chapterAtTop(), changed=active!==index;
        active=index;
        const position=point();
        if(position||changed)send({kind:'strip-position',index,position,contentsTarget:contentsAtTop(index),bookmarks:bookmarkState()});
      };
      function queue(){
        if(queued)return;queued=true;
        requestAnimationFrame(()=>{queued=false;if(target!==null)return;showWindow(chapterAtTop());emit()});
      }
      const open=index=>{
        target=active=clampIndex(index);showWindow(target);
        const failed=mounted.get(target);
        if(failed?.failed){failed.section.remove();mounted.delete(target);mount(target)}
        scrollTo(before(target));
      };
      const finish=(index,fragment,position,atEnd)=>{
        const entry=mounted.get(index);if(!entry?.doc)return false;
        const {doc,section,frame}=entry;
        let offset=0;
        if(fragment){
          const el=doc.getElementById(fragment)||doc.getElementsByName(fragment)[0];
          if(!el)return false;offset=el.getBoundingClientRect().top;
        }else if(position){
          let n=doc.body||doc.documentElement;
          for(const i of (position.dom?position.dom.split('/'):[]))n=n?.childNodes[Number(i)];
          if(n){
            const view=frame.contentWindow,el=n.nodeType===3?n.parentElement:n;
            let box=el.getBoundingClientRect();
            if(n.nodeType===3){const r=doc.createRange();r.setStart(n,Math.max(0,Math.min(n.length,position.character||0)));r.collapse(true);box=r.getBoundingClientRect()}
            const line=parseFloat(view.getComputedStyle(el).lineHeight)||18;
            offset=box.top-(position.offset||0)*line;
          }
        }else if(atEnd)offset=section.clientHeight;
        target=null;
        scrollTo(Math.max(before(index),before(index)+offset));
        queue();return true;
      };
      window.__lazycatStrip={
        setBookmarks:(revision,values)=>{
          if(revision>=bookmarkRevision){bookmarkRevision=revision;bookmarks=values}
          return bookmarkState();
        },
        find:(open,hit,selection=false)=>{
          if(!hit||!findHit||hit.chapter!==findHit.chapter||hit.occurrence!==findHit.occurrence||hit.query!==findHit.query)matchOffset=null;
          findOpen=open;findHit=hit;selectionOpen=selection;window.__lazycatFind?.setOpen(open,sendFind);window.__lazycatFind?.setSelection(selection?{}:null,sendFind);
          for(const entry of mounted.values())if(entry.doc)applyFind(entry);
          return true;
        },
        evaluate:(index,read)=>{const e=mounted.get(index);return e?.doc?read(e.frame.contentWindow):null},
        open,finish,point,scrollBy,cancel:()=>{target=null;queue()},

        status:index=>mounted.get(index)?.failed?'failed':mounted.get(index)?.doc?'ready':'loading',
        resolve:(index,cfi)=>mounted.get(index)?.frame.contentWindow.__lazycatCfi?.resolve(cfi),
        appearance:(s,background)=>{
          document.body.style.backgroundColor=background;
          if(JSON.stringify(s)===JSON.stringify(appearance))return true;
          const saved=point(), index=active;
          appearance=s;
          for(const entry of mounted.values())if(entry.doc){restyle(entry);measure(entry)}
          if(saved)finish(index,null,saved,false);
          return true;
        }
      };
      viewport.addEventListener('scroll',()=>{window.__lazycatStripPointer.cancel();queue()},{passive:true});
      addEventListener('resize',()=>{spacers();for(const entry of mounted.values())if(entry.doc)measure(entry);queue()});
      document.addEventListener('keydown',keys);
      return true;
    })
    """;
}
