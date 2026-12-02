namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private static string InstallScrollPageScript =>
        ScrollFrameInstaller(CommonReadingBridge + ";" + PaginationScript + ";window.__lazycatCanNumber=" + NumberCapability);

    private static string ScrollFrameInstaller(string scripts) =>
        """
        (window,invokeCSharpAction)=>{
          const {document,location,NodeFilter,Image}=window;
          const addEventListener=window.addEventListener.bind(window),getComputedStyle=window.getComputedStyle.bind(window);
          const scrollTo=window.scrollTo.bind(window),scrollBy=window.scrollBy.bind(window);
          window.__lazycatStripFrame=true;
        """ + scripts + ";" + PointerScript + ";}";

    private const string PageStripScript = """
    ((sources,config,appearance,backdrop,scrollWindow,install)=>{
      const {gap,maximumPages,neighbors,spreadNeighbors}=scrollWindow;
      const viewport=document.getElementById('reader-scroll');
      const track=viewport.appendChild(document.createElement('div'));
      track.style.position='relative';
      const span=()=>config.horizontal?viewport.clientWidth:viewport.clientHeight;
      const maximum=()=>Math.max(0,viewport.scrollWidth-viewport.clientWidth);
      const readingOffset=()=>config.horizontal
        ? (config.leftward?maximum()-viewport.scrollLeft:viewport.scrollLeft) : viewport.scrollTop;
      const moveTo=offset=>{
        if(!config.horizontal)viewport.scrollTop=offset;
        else viewport.scrollLeft=config.leftward?maximum()-offset:offset;
      };
      const scrollBy=distance=>{moveTo(readingOffset()+distance);return true};
      const paperWidth=paper=>paper.slots===2?paper.width*2+config.spreadGap:paper.width;
      const send=o=>invokeCSharpAction(JSON.stringify(o));
      const mounted=new Map(), measured=new Map();
      let segments=[], byChapter=[], extent=0, rows=0, target=null, active=null, queued=false;
      let prefixes=null, sourceLabels={}, countKey='', emitted='';
      let direction=1,lastOffset=0;
      const key=(chapter,page)=>chapter+':'+page;
      const count=c=>measured.get(c)??prefixes?.[c]?.count??1;
      const rebuild=()=>{
        segments=[];byChapter=[];extent=gap;rows=0;
        function add(chapter, first, slots, length, companion=null){
          if(length<1)return;
          const paper=config.papers[chapter],stride=(config.horizontal?paperWidth(paper):paper.height)+gap;
          const segment={chapter,first,slots,length,companion,paper,stride,start:extent,index:rows};
          segments.push(segment);(byChapter[chapter]??=[]).push(segment);
          if(companion)(byChapter[companion.chapter]??=[]).push(segment);
          extent+=length*stride;rows+=length;
        }
        let consumed=0;
        for(let c=0;c<sources.length;c++){
          const paper=config.papers[c],total=count(c);
          let start=consumed;consumed=0;
          if(paper.slots===1){add(c,start,1,total-start);continue}
          if(start===0&&paper.leading){add(c,0,1,1);start++}
          const pairs=Math.floor((total-start)/2);
          add(c,start,2,pairs);start+=pairs*2;
          if(start>=total)continue;
          const next=config.papers[c+1];
          if(next?.pairFromPrevious){
            add(c,start,1,1,{chapter:c+1,page:0});consumed=1;
          }else add(c,start,1,1);
        }
        viewport.style.overflowX=config.horizontal?'auto':'hidden';
        viewport.style.overflowY=config.horizontal?'hidden':'auto';
        const length=extent+Math.max(0,span()-(segments.at(-1)?.stride??0));
        track.style.overflow=config.horizontal?'hidden':'';
        track.style.width=config.horizontal?length+'px':'100%';
        track.style.height=config.horizontal?'100%':length+'px';
      };
      const row=(s,n)=>{
        const l={chapter:s.chapter,page:s.first+n*s.slots};
        const second=s.companion??(s.slots===2?{chapter:l.chapter,page:l.page+1}:null);
        return {first:l,second,paper:s.paper,index:s.index+n,start:s.start+s.stride*n,stride:s.stride};
      };
      const find=(value,field)=>{
        let lo=0,hi=segments.length;
        while(lo+1<hi){const mid=(lo+hi)>>>1;if(segments[mid][field]<=value)lo=mid;else hi=mid}
        return segments[lo];
      };
      const rowAt=offset=>{
        const s=find(offset,'start');
        return row(s,Math.max(0,Math.min(s.length-1,Math.floor((offset-s.start)/s.stride))));
      };
      const rowNumber=i=>{const s=find(i,'index');return row(s,i-s.index)};
      const rowFor=leaf=>{
        for(const s of byChapter[leaf.chapter]??[]){
          if(s.companion?.chapter===leaf.chapter&&leaf.page===0)return row(s,0);
          if(s.chapter===leaf.chapter&&leaf.page>=s.first&&leaf.page<s.first+s.length*s.slots)
            return row(s,Math.floor((leaf.page-s.first)/s.slots));
        }
        return null;
      };
      const entryFor=leaf=>mounted.get(key(leaf.chapter,leaf.page));
      const anchor=()=>{
        const r=rowAt(readingOffset()+gap+.5);
        return {leaf:r.first,offset:readingOffset()-(r.start-gap)};
      };
      const keep=a=>{
        const r=rowFor({...a.leaf,page:Math.min(a.leaf.page,count(a.leaf.chapter)-1)});
        if(r)moveTo(r.start-gap+Math.min(a.offset,r.stride-1));
      };
      const setCount=(chapter,value)=>{
        if(measured.get(chapter)===value)return;
        const saved=anchor(),previous=count(chapter);
        measured.set(chapter,value);
        if(previous!==value){rebuild();keep(saved)}
      };
      const keyScroll=e=>{
        if(e.defaultPrevented||e.ctrlKey||e.metaKey||e.altKey||e.shiftKey||e.target?.closest?.('input,textarea,select,button,[contenteditable],[data-lazycat-image-scroll]'))return;
        const distance={ArrowDown:44,ArrowUp:-44,PageDown:span()*.85,PageUp:-span()*.85}[e.key];
        if(distance!==undefined){e.preventDefault();scrollBy(distance);return}
        const commands={Escape:'exit',Backspace:'parent',ArrowLeft:'physical-previous',ArrowRight:'physical-next',Home:'first',End:'last',F5:'refresh',F11:'fullscreen',' ':'reader-space'};
        const command=commands[e.key];
        if(command){e.preventDefault();send({kind:'command',command})}
      };
      const wheel=e=>{
        if(e.ctrlKey||e.metaKey)return;
        const region=e.target.closest?.('[data-lazycat-image-scroll]');
        if(region&&((e.deltaY>0&&region.scrollTop+region.clientHeight<region.scrollHeight-1)||(e.deltaY<0&&region.scrollTop>0)))return;
        const distance=config.horizontal&&Math.abs(e.deltaX)>Math.abs(e.deltaY)
          ? (config.leftward?-e.deltaX:e.deltaX) : e.deltaY;
        if(distance){e.preventDefault();scrollBy(distance*(e.deltaMode===1?16:e.deltaMode===2?span():1))}
      };
      const label=entry=>{
        if(!entry.loaded||!entry.shown)return;
        const {chapter,page}=entry,view=entry.frame.contentWindow,s=config.number;
        const n=prefixes?.[chapter]?.start;
        const value=n===undefined?null:'— '+(sourceLabels[key(chapter,page)]??String(n+page).padStart(2,'0'))+' —';
        const identity=JSON.stringify([value,entry.ink,entry.left,appearance.margin]);
        if(identity===entry.labelIdentity)return;
        entry.labelIdentity=identity;
        entry.chrome.set({...s,label:value,left:entry.left,enabled:view.__lazycatCanNumber(view),
          ink:entry.ink,margin:Math.max(s.margin,appearance.margin)});
      };
      const restylePaper=entry=>{
        const view=entry.frame.contentWindow;
        view.__lazycat.appearance(appearance,false,false);
        const color=view.__lazycat.paperColor(),rgb=color.slice(1).match(/../g).map(x=>parseInt(x,16));
        entry.ink=(rgb[0]*299+rgb[1]*587+rgb[2]*114)<128000?config.number.dark:config.number.light;
        entry.box.style.backgroundColor=color;
      };
      const applyPaper=entry=>{
        const view=entry.frame.contentWindow;
        restylePaper(entry);
        view.__lazycatPages.setMargin(!view.__lazycatImages.fixed&&(view.document.body||view.document.documentElement)
          .getAttribute('data-lazycat-role')!=='cover'?Math.max(appearance.numberMargin,appearance.margin):appearance.margin);
        view.__lazycatPages.configure(config.pagination);
        view.__lazycatPages.layout(true);
      };
      let findOpen=false, selectionOpen=false, findHit=null;
      const sendFind=command=>send({kind:'command',command});
      const applyFind=entry=>{
        const find=entry.frame.contentWindow.__lazycatFind;
        if(!find)return;
        find.setOpen(findOpen,sendFind);
        find.setSelection(selectionOpen?{pageMin:entry.page,pageMax:entry.page}:null,sendFind);
        if(findHit) find.mark(findHit.query,entry.chapter===findHit.chapter?findHit.occurrence:-1,
          findHit.scopes?.[entry.chapter]||null);
        else find.clear();
      };
      const openFrame=({chapter,page})=>{
        const id=key(chapter,page),box=document.createElement('div'),frame=document.createElement('iframe');
        box.style.cssText='position:absolute;overflow:hidden;background:white;outline:1px solid #7775;outline-offset:-1px;box-shadow:0 1px 2px #0002';
        frame.title='章节 '+(chapter+1)+' · '+(page+1);
        frame.setAttribute('sandbox','allow-same-origin allow-scripts');frame.setAttribute('scrolling','no');
        const entry={chapter,page,box,frame,chrome:window.__lazycatPageChrome.create(box),loaded:false,shown:false,left:false,failed:false,position:null,deadline:performance.now()+15000};
        mounted.set(id,entry);
        frame.addEventListener('load',()=>{
          if(mounted.get(id)!==entry)return;
          const view=frame.contentWindow,doc=frame.contentDocument;
          if(!doc?.documentElement?.hasAttribute('data-lazycat-rendered')){
            if(doc?.URL==='about:blank')return;
            entry.failed=true;box.textContent='无法读取此页面';queue();return;
          }
          try{
            install(view,message=>{
              if(mounted.get(id)!==entry)return;
              const state=JSON.parse(message);
              if(state.kind==='position')entry.position=state;
              if(state.kind==='pages'&&entry.loaded&&!entry.preparing){entry.dirty=true;queue()}
              if(state.kind==='navigate'||state.kind==='command')send(state);
              if(state.kind==='pointer')window.__lazycatStripPointer.forward(frame,state);
            });
            applyPaper(entry);
            entry.loaded=entry.dirty=true;
            if(findOpen||selectionOpen)applyFind(entry);
            doc.addEventListener('wheel',wheel,{passive:false});
            doc.addEventListener('keydown',keyScroll,true);
            doc.addEventListener('click',e=>{
              const a=e.target.closest?.('a');
              const href=a?.getAttribute('href')||a?.getAttributeNS('http://www.w3.org/1999/xlink','href');
              if(!href)return;
              e.preventDefault();e.stopImmediatePropagation();
              try{const url=new URL(href,doc.baseURI);if(url.origin===location.origin)send({kind:'navigate',target:url.href})}catch{}
            },true);
            queue();
          }catch(error){
            entry.failed=true;box.textContent='无法排版此页面';
            send({kind:'strip-error',message:String(error)});
          }
        });
        frame.src=sources[chapter];box.appendChild(frame);track.appendChild(box);
        return entry;
      };
      const render=(r,wanted)=>{
        const {paper}=r, paired=paper.slots===2;
        const width=paper.width, spread=paperWidth(paper);
        const left=config.horizontal?(config.leftward?track.clientWidth-r.start-spread:r.start)
          :Math.floor((track.clientWidth-spread)/2);
        const top=config.horizontal?Math.floor((viewport.clientHeight-paper.height)/2):r.start;
        const paint=(leaf,right)=>{
          const id=key(leaf.chapter,leaf.page);
          if(!wanted.has(id))return;
          const entry=entryFor(leaf)??openFrame(leaf);
          entry.left=paired&&!right;
          entry.box.style.left=(left+(right?width+config.spreadGap:0))+'px';
          entry.box.style.top=top+'px';
          entry.box.style.width=width+'px';
          entry.box.style.height=paper.height+'px';
          label(entry);
        };
        const right=paired&&(r.first.page===0?paper.firstRight:config.spreadRightToLeft);
        paint(r.first,right);
        if(r.second)paint(r.second,!right);
      };
      const materialize=()=>{
        const top=rowAt(readingOffset()+gap+.5), bottom=rowAt(readingOffset()+span()-1);
        const ordered=[], wanted=new Set();
        const add=index=>{
          if(index<0||index>=rows||wanted.size>=maximumPages)return;
          const r=rowNumber(index);
          ordered.push(r);
          for(const leaf of [r.first,r.second])if(leaf&&wanted.size<maximumPages)wanted.add(key(leaf.chapter,leaf.page));
        };
        for(let i=top.index;i<=bottom.index&&wanted.size<maximumPages;i++)add(i);
        for(const delta of config.doublePage?spreadNeighbors:neighbors){
          const step=delta*direction;
          const index=(step>0&&!config.doublePage?bottom.index:top.index)+step;
          if(index<top.index||index>bottom.index)add(index);
        }
        for(const [id,entry] of mounted)if(!wanted.has(id)){
          entry.frame.contentWindow?.__lazycatPointer?.cancel('unmount');
          entry.box.remove();mounted.delete(id);
        }
        for(const r of ordered)render(r,wanted);
      };
      const settle=()=>{
        let waiting=false;
        for(const entry of mounted.values()){
          if(!entry.dirty||entry.failed)continue;
          const view=entry.frame.contentWindow,pages=view.__lazycatPages;
          entry.preparing=true;
          let state=pages.flush();
          if(state.settled)setCount(entry.chapter,state.count);
          if(state.index!==entry.page&&entry.page<state.count)state=pages.show(entry.page);
          const ready=state.index===entry.page&&pages.ready()&&view.document.fonts?.status!=='loading';
          entry.state=state;
          entry.preparing=false;
          entry.dirty=!ready;
          if(!ready){
            // Image decode has no layout event. Stop polling a failed or stalled page.
            if(performance.now()<entry.deadline)waiting=true;
            else{entry.failed=true;entry.box.textContent='无法读取此页面'}
            continue;
          }
          if(!entry.shown){entry.shown=true;view.document.documentElement.setAttribute('data-lazycat-visible','true');label(entry)}
        }
        return waiting;
      };
      const currentState=()=>{
        const r=rowAt(readingOffset()+gap+.5), e=entryFor(r.first), tail=r.second&&entryFor(r.second);
        if(!e?.shown||e.failed)return null;
        const pages=e.state;
        return {index:r.first.chapter,page:r.first.page,count:pages.count,width:pages.width,height:pages.height,
          settled:pages.settled,key:pages.key,image:pages.image,next:r.index<rows-1,last:tail?.shown?r.second:null,position:e.position};
      };
      function queue(){
        if(queued)return;queued=true;
        const frame=requestAnimationFrame(publish);
        // Native WebViews can pause animation callbacks while occluded.
        const timer=setTimeout(()=>{cancelAnimationFrame(frame);publish()},50);
        function publish(){
          clearTimeout(timer);
          queued=false;materialize();
          const waiting=settle();materialize();
          if(target===null){
            const state=currentState();
            if(state){
              active=state;const identity=JSON.stringify(state);
              if(identity!==emitted){emitted=identity;send({kind:'strip-position',...state})}
            }
          }
          if(waiting)setTimeout(queue,35);
        }
      }
      const seek=leaf=>{
        const r=rowFor(leaf);
        if(!r)return false;
        moveTo(r.start-gap);materialize();queue();return true;
      };
      const chapterEntry=chapter=>Array.from(mounted.values()).find(e=>e.chapter===chapter&&e.loaded&&!e.failed);
      const open=chapter=>{
        target=chapter;
        for(const [id,e] of mounted)if(e.chapter===chapter&&e.failed){e.box.remove();mounted.delete(id)}
        if(!measured.has(chapter)||!chapterEntry(chapter))seek({chapter,page:0});
      };
      const finish=(chapter,fragment,position,atEnd,page=null)=>{
        const probe=chapterEntry(chapter);
        if(!probe)return false;
        const pages=probe.frame.contentWindow.__lazycatPages;
        const index=fragment?pages.pageForTarget('#'+fragment):position?pages.pageForPosition(position):atEnd?count(chapter)-1:page??0;
        if(index===null)return false;
        return seek({chapter,page:Math.max(0,Math.min(count(chapter)-1,index))});
      };
      let layoutIdentity=JSON.stringify(config);
      document.body.style.backgroundColor=backdrop;
      rebuild();moveTo(0);materialize();queue();
      window.__lazycatStrip={
        find:(open,hit,selection=false)=>{findOpen=open;findHit=hit;selectionOpen=selection;window.__lazycatFind?.setOpen(open,sendFind);window.__lazycatFind?.setSelection(selection?{}:null,sendFind);for(const entry of mounted.values())if(entry.loaded)applyFind(entry);return true},
        open,finish,scrollBy,state:currentState,cancel:()=>{target=null;queue()},
        turn:direction=>{
          const row=rowAt(readingOffset()+gap+.5);
          const index=Math.max(0,Math.min(rows-1,row.index+direction));
          moveTo(rowNumber(index).start-gap);
          emitted=null;queue();
          return JSON.stringify(currentState());
        },
        status:chapter=>{
          // The host can be waiting for a chapter while the native view is
          // occluded. Flush loaded pages without waiting for an animation frame.
          if(!measured.has(chapter)&&chapterEntry(chapter)){
            settle();materialize();
          }
          if(measured.has(chapter)&&chapterEntry(chapter))return 'ready';
          return Array.from(mounted.values()).some(e=>e.chapter===chapter&&e.failed)?'failed':'loading';
        },
        point:()=>currentState()?.position??active?.position??null,
        evaluate:(chapter,read)=>{const e=chapterEntry(chapter);return e?read(e.frame.contentWindow):null},
        resolve:(chapter,cfi)=>chapterEntry(chapter)?.frame.contentWindow.__lazycatCfi.resolve(cfi),
        numbers:(values,labels,key)=>{
          if(key!==config.pagination.key)return false;
          // Changing the label style leaves the mounted papers and native scroll position alone.
          const geometryChanged=!!values!==!!prefixes||values?.some((entry,i)=>entry.count!==prefixes[i].count);
          const saved=geometryChanged?anchor():null;
          prefixes=values;sourceLabels=labels;countKey=key;
          if(saved){rebuild();keep(saved);queue()}
          else for(const entry of mounted.values())label(entry);
          return true;
        },
        appearance:(s,background,next,reflow)=>{
          document.body.style.backgroundColor=background;
          const changed=JSON.stringify(next)!==layoutIdentity;
          if(!changed&&JSON.stringify(s)===JSON.stringify(appearance))return true;
          const saved=anchor(),position=currentState()?.position;
          appearance=s;config=next;layoutIdentity=JSON.stringify(next);
          if(reflow||changed){
            const chapter=saved.leaf.chapter;
            const probe=chapterEntry(chapter);
            if(countKey!==config.pagination.key||changed){prefixes=null;sourceLabels={}}
            measured.clear();
            if(probe&&!changed){
              applyPaper(probe);
              measured.set(chapter,probe.frame.contentWindow.__lazycatPages.state().count);
              const page=position&&probe.frame.contentWindow.__lazycatPages.pageForPosition(position);
              if(Number.isInteger(page))saved.leaf.page=page;
            }
            for(const entry of mounted.values())entry.box.remove();mounted.clear();
            rebuild();keep(saved);materialize();queue();
            return true;
          }
          for(const entry of mounted.values())if(entry.loaded){
            restylePaper(entry);
            label(entry);
          }
          queue();return true;
        }
      };
      viewport.addEventListener('wheel',e=>{if(config.horizontal)wheel(e)},{passive:false});
      viewport.addEventListener('scroll',()=>{
        window.__lazycatStripPointer.cancel();
        const next=readingOffset();
        if(Math.abs(next-lastOffset)>.5){direction=next>lastOffset?1:-1;lastOffset=next}
        queue();
      },{passive:true});
      addEventListener('resize',()=>{const saved=anchor();rebuild();keep(saved);queue()});
      document.addEventListener('keydown',keyScroll);
      return true;
    })
    """;
}
