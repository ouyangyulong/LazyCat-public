namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private const string AnchorScript="""
    (()=>{
      if(window.__lazycatAnchor)return true;
      const body=document.body||document.documentElement;
      let marker=null,base=null,suffix=null,split=0,point=null;
      const clear=()=>{if(base&&suffix&&suffix.parentNode){base.appendData(suffix.data);suffix.remove()}if(marker)marker.remove();marker=base=suffix=null;split=0;point=null};
      const resolve=p=>{let n=body;if(p&&p.dom)for(const i of p.dom.split('/'))n=n&&Array.from(n.childNodes).filter(x=>x!==marker&&x!==suffix)[Number(i)];return n};
      const locate=p=>{let n=resolve(p),character=p.character||0;if(n===base&&suffix&&character>=split){n=suffix;character-=split}if(n&&n.nodeType===3){const r=document.createRange();r.setStart(n,Math.min(character,n.length));r.collapse(true);return r}return n};
      const logical=(node,character)=>node===suffix?{node:base,character:character+split}:{node,character};
      const index=(parent,n)=>Array.from(parent.childNodes).slice(0,n).filter(x=>x!==marker&&x!==suffix).length;
      const place=p=>{
        clear();if(!p)return;const n=resolve(p);if(!n||n===body)return;
        const prior=document.createTreeWalker(body,NodeFilter.SHOW_TEXT|NodeFilter.SHOW_ELEMENT);let other,hasBefore=false;
        while((other=prior.nextNode())&&other!==n){if(other.nodeType===3&&other.data.trim()&&!other.parentElement.closest('script,style')||other.nodeType===1&&['img','svg'].includes(other.localName)){hasBefore=true;break}}
        if(!hasBefore&&(n.nodeType!==3||!n.data.slice(0,p.character||0).trim()))return;
        marker=document.createElement('span');marker.setAttribute('data-lazycat-reading-boundary','');
        marker.style.cssText='display:block!important;position:static!important;float:none!important;break-before:column!important;width:0!important;min-width:0!important;max-width:0!important;height:0!important;min-height:0!important;max-height:0!important;margin:0!important;padding:0!important;border:0!important;line-height:0!important';
        if(n.nodeType===3){base=n;split=Math.max(0,Math.min(p.character||0,n.length));if(split>0&&split<n.length&&/[\uDC00-\uDFFF]/.test(n.data[split]))split--;suffix=n.splitText(split);suffix.before(marker)}else n.before(marker);
        point={...p};return point;
      };
      const first=()=>{
        const m=window.__lazycatPages?window.__lazycatPages.margin():0,w=window.innerWidth,h=window.innerHeight;
        const state=window.__lazycatPages?window.__lazycatPages.state():{},before=b=>state.vertical?b.bottom<=m:state.rtl?b.left>=w-m:b.right<=m,after=b=>state.vertical?b.top>=h-m:state.rtl?b.right<=m:b.left>=w-m;
        const walker=document.createTreeWalker(body,NodeFilter.SHOW_TEXT);let n;
        while(n=walker.nextNode()){
          if(!n.data.trim()||n.parentElement.closest('script,style,[data-lazycat-reading-boundary]'))continue;
          const r=document.createRange();r.selectNodeContents(n);
          if(!Array.from(r.getClientRects()).some(x=>x.right>m&&x.left<w-m&&x.bottom>m&&x.top<h-m))continue;
          let lo=0,hi=n.length;
          while(lo<hi){const mid=(lo+hi)>>1;r.setStart(n,mid);r.setEnd(n,Math.min(n.length,mid+1));const b=r.getBoundingClientRect();if(before(b))lo=mid+1;else hi=mid}
          for(let i=lo;i<n.length;i++){
            if(/\s/.test(n.data[i])||/[\uDC00-\uDFFF]/.test(n.data[i]))continue;
            r.setStart(n,i);r.setEnd(n,Math.min(n.length,i+(/[\uD800-\uDBFF]/.test(n.data[i])?2:1)));
            const x=r.getBoundingClientRect();if(after(x))break;
            if(x.right>m&&x.left<w-m&&x.bottom>m&&x.top<h-m)return {node:n,character:i,range:r};
          }
        }
        return null;
      };
      window.__lazycatAnchor={clear,resolve,locate,logical,index,place,first,point:()=>point};return true;
    })()
    """;
}
