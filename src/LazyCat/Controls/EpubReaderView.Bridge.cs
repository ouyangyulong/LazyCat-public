namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private static string CommonReadingBridge=>ImageScript+"(true);"+WritingScript+";"+AnchorScript+";"+CfiScript+";"+ReadingWebFind.Script+";"+BridgeScript;
    private const string BridgeScript = """
    (()=>{
      if(window.__lazycat)return true;
      const root=document.body||document.documentElement;
      const send=o=>invokeCSharpAction(JSON.stringify(o));
      const path=n=>{let p=[];while(n&&n!==root){let parent=n.parentNode;if(!parent)return '';const i=Array.prototype.indexOf.call(parent.childNodes,n);p.push(window.__lazycatAnchor?window.__lazycatAnchor.index(parent,i):i);n=parent}return p.reverse().join('/')};
      let placing=false,queued=false,last=null;
      const capture=()=>{
        if(placing)return;
        const inset=window.__lazycatPages?window.__lazycatPages.margin()+1:8;
        let r=document.caretRangeFromPoint?document.caretRangeFromPoint(Math.max(inset,root.getBoundingClientRect().left+inset),inset):null;
        let n=r?r.startContainer:root,character=r?r.startOffset:0;
        const first=window.__lazycatAnchor&&window.__lazycatAnchor.first();if(first){n=first.node;character=first.character;r=first.range}
        const leading=Array.from(root.querySelectorAll('img,svg')).find(i=>{const b=i.getBoundingClientRect();return b.height>100&&b.right>inset&&b.left<window.innerWidth-inset&&b.bottom>inset&&b.top<window.innerHeight-inset&&(!r||b.top<r.getBoundingClientRect().top-1)});if(leading){n=leading;character=0;r=null}
        const image=window.__lazycatPages&&window.__lazycatPages.currentImage();if(image){n=image;character=0;r=null;}
        if(!root.contains(n)&&n!==root){n=root;character=0;r=null}
        let box=r?r.getBoundingClientRect():n.getBoundingClientRect();
        let element=n.nodeType===3?n.parentElement:n;
        let line=parseFloat(getComputedStyle(element).lineHeight)||parseFloat(getComputedStyle(element).fontSize)||18;
        const logical=window.__lazycatAnchor?window.__lazycatAnchor.logical(n,character):{node:n,character};
        last={dom:path(logical.node),character:logical.character,offset:Math.max(-1000,Math.min(1000,box.top/line))};
        if(window.__lazycatCfi)Object.assign(last,window.__lazycatCfi.capture(logical.node,logical.character));
        send({kind:'position',url:location.href,...last});return last;
      };
      const restore=p=>{
        if(!p)return;
        if(window.__lazycatAnchor)window.__lazycatAnchor.clear();
        let n=window.__lazycatAnchor?window.__lazycatAnchor.resolve(p):root;
        if(!window.__lazycatAnchor&&p.dom)for(const part of p.dom.split('/')){n=n&&n.childNodes[Number(part)];if(!n)break}
        if(!n){scrollTo(0,0);capture();return}
        if(window.__lazycatPages){
          let target=n;
          if(n.nodeType===3){target=document.createRange();target.setStart(n,Math.max(0,Math.min(p.character||0,n.length)));target.collapse(true)}
          placing=true;
          try{window.__lazycatPages.restoreStart(p);last=p}
          finally{placing=false}
          return;
        }
        placing=true;
        try{
          let box;
          if(n.nodeType===3){let r=document.createRange();r.setStart(n,Math.max(0,Math.min(p.character||0,n.length)));r.collapse(true);box=r.getBoundingClientRect()}
          else box=n.getBoundingClientRect();
          let e=n.nodeType===3?n.parentElement:n;
          let line=parseFloat(getComputedStyle(e).lineHeight)||parseFloat(getComputedStyle(e).fontSize)||18;
          scrollBy(0,box.top-(p.offset||0)*line);last=p;
        }finally{requestAnimationFrame(()=>{placing=false;capture()})}
      };
      const styled=Array.from(root.querySelectorAll('p,div,span,h1,h2,h3,h4,h5,h6,li,blockquote,pre,td,th,a,strong,em')).slice(0,50000)
        .filter(e=>!e.closest('[data-lazycat-role="cover"]'));
      // Read authored font sizes before changing any DOM attributes. Long
      // legacy books can have thousands of nodes but only a few font sizes.
      const fontSizes=styled.map(e=>parseFloat(getComputedStyle(e).fontSize)||18);
      const sizeGroups=new Map();
      styled.forEach((element,i)=>{
        const size=fontSizes[i];
        if(!sizeGroups.has(size))sizeGroups.set(size,sizeGroups.size);
        element.setAttribute('data-lazycat-style',String(sizeGroups.get(size)));
      });
      const sheet=document.createElement('style');sheet.id='lazycat-reader-appearance';(document.head||root).appendChild(sheet);
      const paperColor=()=>{
        const canvas=document.createElement('canvas');canvas.width=canvas.height=1;const ctx=canvas.getContext('2d');
        ctx.fillStyle='white';ctx.fillRect(0,0,1,1);
        for(const e of [document.documentElement,document.body])if(e){ctx.fillStyle=getComputedStyle(e).backgroundColor;ctx.fillRect(0,0,1,1)}
        return '#'+Array.from(ctx.getImageData(0,0,1,1).data).slice(0,3).map(v=>v.toString(16).padStart(2,'0')).join('');
      };
      window.__lazycat={capture,restore,position:()=>last,ready:()=>!placing,appearance:(s,preserve=true,reflow=true)=>{
        const position=preserve?last:null;placing=true;
        // Clearing only our sheet restores authored styles, including per-chapter backgrounds.
        sheet.textContent='';window.__lazycat.originalBackground=paperColor();
        const css=[];const fixed=window.__lazycatImages.fixed;window.__lazycatImages.background(s.dark);
        if(!fixed&&s.background&&/^#[0-9a-f]{6}$/i.test(s.background))css.push(':root,body{background:'+s.background+'!important}');
        if(!fixed&&(s.dark||s.background))css.push(':root,body{color:'+(s.dark?s.ink:'#202124')+'!important;color-scheme:'+(s.dark?'dark':'light')+'!important}body :is(p,div,span,h1,h2,h3,h4,h5,h6,li,blockquote,pre,td,th,a,strong,em,section,article,ul,ol){color:inherit!important;background-color:transparent!important}a,a *{color:'+(s.dark?'#A8C7FA':'#185ABC')+'!important}');
        if(!fixed&&root.getAttribute('data-lazycat-role')!=='cover'){
          const declarations=[];
          if(s.font!=='系统默认')declarations.push('font-family:'+JSON.stringify(s.font)+'!important');
          if(s.line!==null)declarations.push('line-height:'+s.line+'!important');
          if(s.letter!==null)declarations.push('letter-spacing:'+s.letter+'px!important');
          if(declarations.length)css.push('[data-lazycat-style]{'+declarations.join(';')+'}');
          if(s.size!==18)for(const [size,group] of sizeGroups)
            css.push('[data-lazycat-style="'+group+'"]{font-size:'+(size*s.size/18)+'px!important}');
        }
        sheet.textContent=css.join('\n');placing=false;if(reflow&&window.__lazycatPages){window.__lazycatPages.setMargin(!fixed&&root.getAttribute('data-lazycat-role')!=='cover'?Math.max(s.numberMargin,s.margin):s.margin);window.__lazycatPages.restoreStart(position)}
        if(reflow){if(position)restore(position);else capture()}return true;
      },paperColor,originalBackground:paperColor()};
      addEventListener('scroll',()=>{if(window.__lazycatPages&&!window.__lazycatPages.align())return;if(!queued&&!placing){queued=true;requestAnimationFrame(()=>{queued=false;capture()})}},{passive:true});
      addEventListener('resize',()=>{if(!window.__lazycatPages){const p=last;requestAnimationFrame(()=>restore(p))}});
      if(document.fonts)document.fonts.ready.then(()=>{if(!window.__lazycatPages&&last)restore(last)});
      document.addEventListener('keydown',e=>{
        if((e.ctrlKey||e.metaKey)&&['+','-','=','0','Add','Subtract'].includes(e.key)){e.preventDefault();return}
        if(e.ctrlKey||e.metaKey){const k=e.key.toLowerCase();const c=k==='o'?'open-file':k==='d'?'open-folder':e.metaKey&&k==='r'?'refresh':e.metaKey&&e.ctrlKey&&k==='f'?'fullscreen':null;if(c){e.preventDefault();send({kind:'command',command:c})}return}
        const target=e.target instanceof Element?e.target:document.body||document.documentElement;
        if(e.shiftKey||e.altKey||target.closest('input,textarea,select,button')||target.isContentEditable||target.closest('[data-lazycat-image-scroll]')&&['ArrowUp','ArrowDown','PageUp','PageDown','Home','End',' '].includes(e.key))return;
        if(window.__lazycatStripFrame)return;
        if(['ArrowLeft','ArrowRight','ArrowUp','ArrowDown'].includes(e.key)){
          e.preventDefault();send({kind:'turn-key',key:e.key,down:true,repeat:e.repeat,physical:e.isTrusted});return;
        }
        const c={Escape:'exit',Backspace:'parent',ArrowLeft:'physical-previous',ArrowRight:'physical-next',ArrowUp:'previous',ArrowDown:'next',PageUp:'previous',PageDown:'next',' ':'reader-space',Home:'first',End:'last',F5:'refresh',F11:'fullscreen'}[e.key];
        if(c){e.preventDefault();send({kind:'command',command:c})}
      });
      document.addEventListener('keyup',e=>{
        if(!window.__lazycatStripFrame&&['ArrowLeft','ArrowRight','ArrowUp','ArrowDown'].includes(e.key))
          send({kind:'turn-key',key:e.key,down:false});
      });
      document.addEventListener('wheel',e=>{if(e.ctrlKey||e.metaKey)e.preventDefault()},{capture:true,passive:false});
      capture();return true;
    })()
    """;
}
