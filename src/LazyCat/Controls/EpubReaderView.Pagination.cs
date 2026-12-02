namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private const string PaginationScript="""
    (()=>{
      if(window.__lazycatPages)return true;
      const root=document.documentElement,body=document.body||root;
      const svgDocument=body.namespaceURI==='http://www.w3.org/2000/svg';
      // The outer strip owns scrolling. Position each embedded column without
      // asking the native browser to scroll a second, clipped viewport.
      const stripFrame=!!window.__lazycatStripFrame;
      let columnOffset=0;
      const placeColumn=offset=>{
        if(columnOffset===offset)return;
        columnOffset=offset;
        if(offset===0){
          body.style.removeProperty('--lazycat-strip-column-x');
          body.style.removeProperty('--lazycat-strip-column-y');
        }else{
          body.style.setProperty('--lazycat-strip-column-x',(vertical?0:-offset)+'px');
          body.style.setProperty('--lazycat-strip-column-y',(vertical?-offset:0)+'px');
        }
      };
      // Temporarily disabled for comparison with the publisher's image layout.
      const separateImages=false;
      const sheet=document.createElement('style');(document.head||root).appendChild(sheet);
      const images=svgDocument?[body]:Array.from(body.querySelectorAll('img,svg')).filter(e=>getComputedStyle(e).visibility!=='hidden'&&e.getClientRects().length>0).filter(e=>!e.parentElement.closest('svg,picture')||e.tagName.toLowerCase()==='img'&&e.parentElement.tagName.toLowerCase()==='picture');
      const fitProperties=['width','height','min-width','min-height','max-width','max-height','vertical-align','break-inside'];
      const originalImageStyles=new Map();
      const fitImages=()=>{
        for(const [image,original] of originalImageStyles)for(const [name,value,priority] of original){if(value)image.style.setProperty(name,value,priority);else image.style.removeProperty(name)}
        originalImageStyles.clear();
        if(svgDocument)return;
        for(const image of images){
          const style=getComputedStyle(image),w=parseFloat(style.width),h=parseFloat(style.height);
          if(w<=0||h<=0)continue;
          const maxWidth=leaf()-2*margin,maxHeight=height-2*margin-2;
          const scroll=image.closest('[data-lazycat-image-scroll]');
          const group=image.closest('[data-lazycat-image-group]');
          const caption=group&&group.querySelector('figcaption');
          let extra=0;if(caption){const c=getComputedStyle(caption);extra=caption.getBoundingClientRect().height+(parseFloat(c.marginTop)||0)+(parseFloat(c.marginBottom)||0)+8;}
          // Oversized captions may continue in the next column; never hide text.
          const available=extra<maxHeight*.6?Math.max(32,maxHeight-extra):maxHeight;
          const availableWidth=group?Math.min(maxWidth,group.clientWidth||maxWidth):maxWidth;
          const scale=Math.min(1,availableWidth/w,scroll?1:available/h);
          if(!Number.isFinite(scale))continue;
          if(scroll){scroll.style.maxHeight=available+'px';scroll.style.width=Math.min(w,maxWidth)+'px';}
          if(scale>=1)continue;
          originalImageStyles.set(image,fitProperties.map(name=>[name,image.style.getPropertyValue(name),image.style.getPropertyPriority(name)]));
          const changes={width:w*scale+'px',height:h*scale+'px','min-width':'0','min-height':'0','max-width':maxWidth+'px','max-height':scroll?'none':available+'px','break-inside':'avoid'};
          if(image.getAttribute('data-lazycat-image-kind')!=='inline')changes['vertical-align']='top';
          for(const [name,value] of Object.entries(changes))image.style.setProperty(name,value,'important');
        }
      };
      if(separateImages){
      for(const e of images)e.setAttribute('data-lazycat-paged-image','');
      if(!svgDocument)for(const image of images){
        let unit=image.closest('picture')||image;
        while(unit.parentElement&&unit.parentElement!==body){
          const parent=unit.parentElement,grand=parent.parentNode;
          const outside=parent.textContent.replace(unit.textContent,'').trim();
          if(outside===''&&parent.querySelectorAll('[data-lazycat-paged-image]').length===1){unit=parent;continue}
          const before=parent.cloneNode(false),after=parent.cloneNode(false);
          while(parent.firstChild&&parent.firstChild!==unit)before.appendChild(parent.firstChild);
          while(unit.nextSibling)after.appendChild(unit.nextSibling);
          if(before.hasChildNodes())grand.insertBefore(before,parent);
          grand.insertBefore(unit,parent);
          if(after.hasChildNodes())grand.insertBefore(after,parent);
          parent.remove();
        }
        if(unit===image||unit.tagName.toLowerCase()==='picture'){const wrapper=document.createElement('div');unit.before(wrapper);wrapper.appendChild(unit);unit=wrapper}
        unit.setAttribute('data-lazycat-image-unit','');
      }
      }
      const tail=svgDocument?null:document.createElement('i');if(tail){tail.setAttribute('aria-hidden','true');body.appendChild(tail)}
      let width=1,height=1,index=0,count=1,laying=false,queued=false,keepPage=false;
      let slots=1,gap=0,rtl=false,leading=0,lockedSide=false,layoutKey='',vertical=false;
      for(const e of body.children)e.setAttribute('data-lazycat-page-direction',getComputedStyle(e).direction);
      const viewport=()=>Math.max(100,window.innerWidth);
      const leaf=()=> (viewport()-(slots-1)*gap)/slots;
      const stride=()=>vertical?height:leaf()+gap;
      const start=p=>Math.max(0,Math.floor((p+leading)/slots)*slots-leading);
      const end=()=>Math.min(count-1,(index===0?0:index+leading)+slots-leading-1);
      const columnFor=r=>{
        const pos=vertical?r.top+window.scrollY+columnOffset
          :rtl?window.innerWidth-r.right-window.scrollX-columnOffset:r.left+window.scrollX+columnOffset;
        return Math.floor((pos+1)/stride());
      };
      let margin=24;
      const pageFor=n=>Math.max(0,Math.min(count-1,columnFor(n.getBoundingClientRect())-leading));
      const pageImages=()=>images.filter(e=>Array.from(e.getClientRects()).some(r=>{
        const p=columnFor(r)-leading;
        return p>=index&&p<=end();
      }));
      const currentImage=()=>window.__lazycatImages.fixed||window.__lazycatImages.standalone||separateImages?pageImages()[0]||null:null;
      const settled=()=> (!document.fonts||document.fonts.status==='loaded')&&images.every(image=>image.localName!=='img'||image.complete||image.loading==='lazy'&&image.hasAttribute('data-lazycat-intrinsic-width'));
      const state=()=>({index,count,end:end(),slots,gap,rtl,vertical,leading,leaf:leaf(),key:layoutKey,width:window.innerWidth,height:window.innerHeight,settled:settled(),image:!!currentImage(),fixedArtwork:window.__lazycatImages.fixedArtwork,anchor:window.__lazycatAnchor&&window.__lazycatAnchor.point()});
      const notify=()=>invokeCSharpAction(JSON.stringify({kind:'pages',url:location.href,...state()}));
      const scrollPosition=()=> (!vertical&&rtl?-1:1)*(index===0?0:index+leading)*stride();
      const move=()=>{
        const offset=scrollPosition();
        if(stripFrame){placeColumn(offset);if(window.scrollX||window.scrollY)scrollTo(0,0)}
        else scrollTo(vertical?0:offset,vertical?offset:0);
      };
      const align=()=>{
        if(laying)return true;
        const displaced=stripFrame?window.scrollX||window.scrollY:Math.abs((vertical?window.scrollY:window.scrollX)-scrollPosition())>.5;
        if(displaced){move();return false}
        return true;
      };
      const show=p=>{const next=start(Math.max(0,Math.min(count-1,p)));if(next!==index&&window.__lazycatPageChrome)window.__lazycatPageChrome.hide();index=next;move();for(const image of pageImages())if(image.localName==='img')image.loading='eager';if(window.__lazycat)window.__lazycat.capture();notify();return state()};
      // complete also covers a failed image whose error preceded bridge installation.
      const decodedImages=new WeakMap();
      const decoded=(element,url,create)=>{
        if(!url)return true;
        const existing=decodedImages.get(element);
        if(existing&&existing.url===url)return existing.done;
        const state={url,done:false};decodedImages.set(element,state);
        const image=create();
        const done=()=>state.done=true;
        if(typeof image.decode==='function')image.decode().then(done,done);
        else if(image.complete)done();
        else{image.addEventListener('load',done,{once:true});image.addEventListener('error',done,{once:true})}
        return false;
      };
      const ready=()=>{
        let imagesReady=true;
        for(const image of pageImages()){
          if(image.localName==='img'&&!image.complete){imagesReady=false;continue}
          if(!window.__lazycatImages.fixed&&!window.__lazycatImages.standalone)continue;
          if(image.localName==='img'&&image.naturalWidth>0&&!decoded(image,image.currentSrc||image.src,()=>image))imagesReady=false;
          if(image.localName==='svg')for(const raster of image.querySelectorAll('image')){
            const url=raster.href?.baseVal||raster.getAttribute('href')||raster.getAttributeNS('http://www.w3.org/1999/xlink','href');
            if(!decoded(raster,url,()=>{const bitmap=new Image();bitmap.src=url;return bitmap}))imagesReady=false;
          }
        }
        return imagesReady;
      };
      const layout=(preservePage=false)=>{
        if(laying)return state();laying=true;
        try{
          const point=!preservePage&&window.__lazycat&&window.__lazycat.position();
          const changed=width>1&&(width!==Math.max(100,window.innerWidth)||height!==Math.max(100,window.innerHeight));
          if(changed&&point&&window.__lazycatAnchor&&!stripFrame)window.__lazycatAnchor.place(point);
          if(stripFrame)placeColumn(0);
          width=Math.max(100,window.innerWidth);height=Math.max(100,window.innerHeight);
          if(window.__lazycatImages.fixed){
            // Fixed documents are a single authored canvas, including positioned
            // text and layered SVG. Scale the canvas, never individual children.
            const meta=document.querySelector('meta[name="viewport"]'),content=meta?meta.content:'';
            const dimension=name=>{const m=content.match(new RegExp(name+'\\s*=\\s*([0-9.]+)','i'));return m?Number(m[1]):0};
            const v=svgDocument&&root.viewBox&&root.viewBox.baseVal;
            const cw=dimension('width')||(v&&v.width)||parseFloat(root.getAttribute('width'))||width;
            const ch=dimension('height')||(v&&v.height)||parseFloat(root.getAttribute('height'))||height;
            const scale=Math.min(width/cw,height/ch),left=(width-cw*scale)/2,top=(height-ch*scale)/2;
            sheet.textContent=`html{margin:0!important;padding:0!important;overflow:hidden!important;width:${cw}px!important;height:${ch}px!important;transform-origin:0 0!important;transform:translate(${left}px,${top}px) scale(${scale})!important}body{width:${cw}px!important;height:${ch}px!important;min-width:0!important;max-width:none!important;column-count:auto!important;column-width:auto!important}svg:root{width:${cw}px!important;height:${ch}px!important;transform-origin:0 0!important;transform:translate(${left}px,${top}px) scale(${scale})!important;overflow:hidden!important}`;
            if(tail)tail.style.display='none';count=1;show(0);return state();
          }
          if(window.__lazycatImages.standalone){
            if(tail)tail.style.display='none';
            const inset=body.getAttribute('data-lazycat-role')==='cover'?0:margin,contentWidth=Math.max(1,width-2*inset),contentHeight=Math.max(1,height-2*inset);
            const image=images[0],d=window.__lazycatImages.dimensions(image),scale=Math.min(contentWidth/d[0],contentHeight/d[1]);
            sheet.textContent=`html{margin:0!important;padding:0!important;overflow:hidden!important}body{margin:${inset}px!important;padding:0!important;width:${contentWidth}px!important;height:${contentHeight}px!important;column-count:auto!important;column-width:auto!important;display:flex!important;align-items:center!important;justify-content:center!important}`;
            for(let parent=image.parentElement;parent&&parent!==body;parent=parent.parentElement){parent.setAttribute('data-lazycat-image-parent','');}
            sheet.textContent+=`[data-lazycat-image-parent]{display:flex!important;align-items:center!important;justify-content:center!important;width:100%!important;height:100%!important;margin:0!important;padding:0!important;line-height:0!important;min-width:0!important;min-height:0!important}body [data-lazycat-image-kind]{width:${d[0]*scale}px!important;height:${d[1]*scale}px!important;min-width:0!important;min-height:0!important;max-width:none!important;max-height:none!important;margin:0!important;object-fit:contain!important}`;
            count=1;show(0);return state();
          }
          if(tail)tail.style.display='none';
          sheet.textContent=`html{writing-mode:horizontal-tb!important;margin:0!important;padding:0!important;border:0!important;overflow:hidden!important;scroll-behavior:auto!important;overflow-anchor:none!important;direction:${!vertical&&rtl?'rtl':'ltr'}!important;${slots===2?'background-image:linear-gradient(to right,transparent calc(50% - .5px),#0002 50%,transparent calc(50% + .5px))!important;':''}}
            body{position:relative!important;${stripFrame?'left:var(--lazycat-strip-column-x,0px)!important;top:var(--lazycat-strip-column-y,0px)!important;right:auto!important;bottom:auto!important;':''}box-sizing:border-box!important;width:${leaf()-2*margin}px!important;min-width:0!important;max-width:none!important;direction:${!vertical&&rtl?'rtl':'ltr'}!important;height:${height-2*margin}px!important;min-height:0!important;max-height:none!important;margin:${margin}px!important;padding:0!important;column-count:auto!important;writing-mode:${vertical?'vertical-rl':'horizontal-tb'}!important;column-width:${(vertical?height:leaf())-2*margin}px!important;column-gap:${2*margin+(vertical?0:gap)}px!important;column-fill:auto!important;overflow:visible!important;overflow-anchor:none!important}
            body>[data-lazycat-page-direction="ltr"]{direction:ltr!important}body>[data-lazycat-page-direction="rtl"]{direction:rtl!important}
            ${leading?'body::before{content:""!important;display:block!important;width:1px!important;height:1px!important;margin:0!important;padding:0!important;break-after:column!important}':''}
            pre{white-space:pre-wrap!important;overflow-wrap:anywhere!important}p,li,td,blockquote{overflow-wrap:anywhere}[data-lazycat-reading-boundary]::before,[data-lazycat-reading-boundary]::after{display:none!important;content:none!important}`;
          if(separateImages)sheet.textContent+=`picture{display:contents!important}[data-lazycat-image-unit]{display:flex!important;align-items:center!important;justify-content:center!important;position:static!important;float:none!important;box-sizing:border-box!important;width:100%!important;height:${height-2*margin}px!important;max-height:none!important;margin:0!important;padding:0!important;border:0!important;line-height:0!important;break-before:column!important;break-after:column!important;break-inside:avoid!important}[data-lazycat-paged-image]{display:block!important;float:none!important;position:static!important;break-before:auto!important;break-after:auto!important;max-width:${width-2*margin}px!important;max-height:${height-2*margin}px!important;width:auto!important;height:auto!important;object-fit:contain!important;margin:0 auto!important}`;
          if(vertical)sheet.textContent+=`body :is([data-lazycat-role="contents"],[data-lazycat-role="cover"],figure,figcaption,[role="doc-caption"],.caption,.image-caption,.figure-caption){writing-mode:horizontal-tb!important;text-orientation:mixed!important}body figure{max-width:${leaf()-2*margin}px!important;break-inside:avoid}body :is(img,svg){text-orientation:upright!important}`;
          if(vertical){const protectedQuotes=window.__lazycatWriting.protectedSelector.split(',').map(s=>s+' q').join(',');sheet.textContent+=`body q:not(${protectedQuotes}){quotes:"﹁" "﹂" "﹁" "﹂"!important}`;}
          if(!separateImages)fitImages();
          count=Math.max(1,Math.ceil((vertical?Math.max(root.scrollHeight,body.scrollHeight+2*margin)-2:Math.max(slots===1?root.scrollWidth:0,body.scrollWidth+2*margin)-2+gap)/stride())-leading);
          tail.style.cssText='display:block;position:absolute;width:1px;height:1px;'+(vertical?'left:0;top:':'top:0;'+(rtl?'right:':'left:'))+(Math.ceil((count+leading)/slots)*slots*stride()-gap-margin-1)+'px';
          if(point&&point.dom){const n=window.__lazycatAnchor?window.__lazycatAnchor.locate(point):null;if(n){const target=pageFor(n);if(changed&&slots===2&&!lockedSide&&leading!==target%2){leading=target%2;laying=false;return layout()}show(target)}else show(index)}else show(index);
          return state();
        }finally{laying=false}
      };
      const flush=()=>{if(queued||width!==Math.max(100,window.innerWidth)||height!==Math.max(100,window.innerHeight)){const preserve=queued&&keepPage;queued=false;keepPage=false;return layout(preserve)}return state()};
      const fragmentTarget=hash=>{try{const id=decodeURIComponent(hash.replace(/^#/,''));return document.getElementById(id)||document.getElementsByName(id)[0]}catch{return null}};
      const sourcePageLookup=pages=>{
        const seen=new Set(),boundaries=[];
        for(const page of pages){const node=page.fragment?fragmentTarget(page.fragment):body;if(!node||seen.has(node))continue;seen.add(node);boundaries.push({node,label:page.label})}
        boundaries.sort((a,b)=>a.node===b.node?0:a.node.compareDocumentPosition(b.node)&4?-1:1);
        return hash=>{
          const target=hash?fragmentTarget(hash):body;if(!target)return null;
          let low=0,high=boundaries.length;
          while(low<high){const mid=(low+high)>>>1,node=boundaries[mid].node;if(node===target||(node.compareDocumentPosition(target)&4))low=mid+1;else high=mid}
          return low?boundaries[low-1].label:null;
        };
      };
      const showFragment=hash=>{if(window.__lazycatPeer&&hash){invokeCSharpAction(JSON.stringify({kind:'navigate',target:location.href.split('#')[0]+hash}));return}const n=fragmentTarget(hash);if(n)show(pageFor(n));else if(!hash||hash==='#')show(0)};
      const initial=(measure=true)=>{if(measure)layout();if(location.hash)showFragment(location.hash);else show(0);return state()};
      const restoreStart=p=>{
        if(p&&window.__lazycatAnchor)window.__lazycatAnchor.place(p);layout();
        if(p&&window.__lazycatAnchor.point()){
          const marker=document.querySelector('[data-lazycat-reading-boundary]');let target=pageFor(marker);
          if(slots===2&&!lockedSide&&leading!==target%2){leading=target%2;layout();target=pageFor(marker)}
          show(target);
        }
        window.__lazycat.capture();return state();
      };
      const configure=s=>{slots=s.slots===2?2:1;gap=slots===2?s.gap:0;rtl=!!s.rtl;leading=slots===2?s.leading:0;lockedSide=!!s.locked;vertical=window.__lazycatWriting.set(s.vertical);layoutKey=s.key;layout();return state()};
      const target=d=>d>0?end()+1:index===0?-1:Math.max(0,index-slots);
      window.__lazycatPages={sourcePageLookup,pageForTarget:hash=>{const n=fragmentTarget(hash);return n?pageFor(n):null},pageForPosition:p=>{const n=window.__lazycatAnchor.locate(p);return n?pageFor(n):null},layout,flush,configure,target,initial,show,state,pageFor,currentImage,ready,align,restoreStart,margin:()=>margin,setMargin:value=>{if(Number.isFinite(value))margin=Math.max(0,Math.min(96,value))}};
      const reflow=preserve=>{keepPage=queued?keepPage&&preserve:preserve;if(!queued){queued=true;requestAnimationFrame(()=>{if(!queued)return;const preserve=keepPage;queued=false;keepPage=false;layout(preserve);window.__lazycat.capture()})}};
      addEventListener('resize',()=>reflow(false));for(const image of images){if(image.localName==='img'&&!image.hasAttribute('data-lazycat-intrinsic-width'))image.loading='eager';image.addEventListener('load',()=>reflow(true));image.addEventListener('error',()=>{image.setAttribute('data-lazycat-image-error','');reflow(true)})}
      // Same-document fragment jumps do not necessarily cause native navigation completion.
      // Keep :target and URL behavior, then choose the entire column containing the anchor.
      addEventListener('hashchange',()=>{if(!location.hash||fragmentTarget(location.hash))invokeCSharpAction(JSON.stringify({kind:'navigate',target:location.href}))});
      document.addEventListener('click',e=>{
        if(e.defaultPrevented||e.button!==0||e.ctrlKey||e.metaKey||e.shiftKey||e.altKey)return;
        const a=e.target.closest&&e.target.closest('a[href]');if(!a)return;
        const href=a.getAttribute('href');if(!href.includes('#'))return;
        let url;try{url=new URL(href,location.href)}catch{return}
        if(url.origin!==location.origin||url.pathname!==location.pathname||url.search&&url.search!==location.search)return;
        if(url.hash&&!fragmentTarget(url.hash))return;
        e.preventDefault();invokeCSharpAction(JSON.stringify({kind:'navigate',target:url.href}));
      });
      if(document.fonts)document.fonts.ready.then(reflow);
      let wheel=0,lastWheel=0;
      document.addEventListener('wheel',e=>{if(window.__lazycatStripFrame||e.ctrlKey||e.metaKey||e.target.closest('[data-lazycat-image-scroll]'))return;e.preventDefault();wheel+=Math.abs(e.deltaX)>Math.abs(e.deltaY)?e.deltaX:e.deltaY;if(Math.abs(wheel)>50&&performance.now()-lastWheel>220){lastWheel=performance.now();invokeCSharpAction(JSON.stringify({kind:'command',command:wheel>0?'next':'previous'}));wheel=0}},{passive:false});
      initial();return true;
    })()
    """;
}
