namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private const string ImageScript="""
    (preparePages=>{
      if(window.__lazycatImages)return true;
      const root=document.documentElement,body=document.body||root;
      const fixed=root.getAttribute('data-lazycat-layout')==='fixed'||body.namespaceURI==='http://www.w3.org/2000/svg';
      const images=Array.from(body.querySelectorAll('img,svg')).filter(e=>!e.parentElement.closest('svg'));
      if(body.namespaceURI==='http://www.w3.org/2000/svg')images.unshift(body);
      const dimensions=e=>{
        if(e.localName==='svg'){const v=e.viewBox&&e.viewBox.baseVal;return v&&v.width>0&&v.height>0?[v.width,v.height]:[parseFloat(e.getAttribute('width')),parseFloat(e.getAttribute('height'))]}
        return [Number(e.getAttribute('data-lazycat-intrinsic-width'))||e.naturalWidth,Number(e.getAttribute('data-lazycat-intrinsic-height'))||e.naturalHeight];
      };
      const textOutside=e=>{
        const walker=document.createTreeWalker(e,NodeFilter.SHOW_TEXT);let n,text='';
        while(n=walker.nextNode())if(!n.parentElement.closest('svg,style,script,[aria-hidden="true"]'))text+=n.data;
        return text.trim();
      };
      // This runs once, before DOM anchors are installed. Classification does not
      // change with viewport size or image load order; explicit em-sized art stays inline.
      for(const image of images){
        const [w,h]=dimensions(image),style=getComputedStyle(image),font=parseFloat(style.fontSize)||18;
        if(preparePages&&image.localName==='img'&&w>0&&h>0){
          if(!image.hasAttribute('width'))image.setAttribute('width',w);
          if(style.aspectRatio==='auto')image.style.setProperty('aspect-ratio','auto '+w+' / '+h);
        }
        const inline=w>0&&h>0&&parseFloat(style.width)>0&&parseFloat(style.height)>0&&style.display.startsWith('inline')&&parseFloat(style.width)<=font*3&&(parseFloat(style.height)<=font*3||textOutside(image.parentElement)&&parseFloat(style.height)<=font*8);
        image.setAttribute('data-lazycat-image-kind',inline?'inline':'block');
        if(!preparePages)continue;
        const paragraph=image.closest('p');
        if(!fixed&&!inline&&paragraph&&!textOutside(paragraph)&&paragraph.querySelectorAll('img,svg').length===1&&style.cssFloat==='none')
          paragraph.setAttribute('data-lazycat-image-only','');
        if(!fixed&&!inline&&w>0&&h>w*3){
          const wrapper=document.createElement('span');wrapper.setAttribute('data-lazycat-image-scroll','');
          wrapper.setAttribute('tabindex','0');wrapper.setAttribute('role','region');wrapper.setAttribute('aria-label','长图，可上下滚动');
          image.before(wrapper);wrapper.appendChild(image);
        }
        const failed=()=>{if(image.localName!=='img')return;const alt=image.getAttribute('alt')||'';image.setAttribute('data-lazycat-image-error','');image.alt='图片无法加载'+(alt?'：'+alt:'');image.title=image.alt;};
        image.addEventListener('error',failed);if(image.localName==='img'&&image.complete&&image.naturalWidth===0)failed();
      }
      // A scan chapter may put every page in one indented paragraph. Keep its
      // anchors and DOM hierarchy, but lay out each non-floating image as a block.
      if(preparePages&&!fixed)for(const paragraph of body.querySelectorAll('p')){
        const art=Array.from(paragraph.querySelectorAll('img,svg')).filter(e=>!e.parentElement.closest('svg'));
        if(art.length>1&&!textOutside(paragraph)&&art.every(e=>e.getAttribute('data-lazycat-image-kind')==='block'&&getComputedStyle(e).cssFloat==='none'))
          paragraph.setAttribute('data-lazycat-image-sequence','');
      }
      const candidates=preparePages?images.filter(e=>e.getAttribute('data-lazycat-image-kind')!=='inline'&&getComputedStyle(e).display!=='none'):[];
      const lone=candidates.length===1?candidates[0]:null,d=lone?dimensions(lone):[0,0];
      const standalone=!fixed&&images.length===1&&lone&&!textOutside(body)&&d[0]>=100&&d[1]>=100&&d[1]/d[0]>=.6&&d[1]/d[0]<=3;
      const fixedArtwork=fixed&&images.length>0&&!textOutside(body)&&images.every(e=>e.localName==='img'||
        e.querySelector('image')&&!e.querySelector('text,foreignObject,path,rect,line,polyline,polygon,circle,ellipse,use'));
      if(standalone)root.setAttribute('data-lazycat-standalone-image','');
      if(preparePages)for(const figure of body.querySelectorAll('figure'))if(figure.querySelector('figcaption'))figure.setAttribute('data-lazycat-image-group','');
      const sheet=document.createElement('style');sheet.id='lazycat-reader-images';(document.head||root).appendChild(sheet);
      sheet.textContent=(preparePages?'[data-lazycat-image-group]{break-inside:avoid!important}'+
        '[data-lazycat-image-only]{text-indent:0!important;break-inside:avoid!important}'+
        '[data-lazycat-image-only] img[data-lazycat-image-kind="block"],[data-lazycat-image-only]>svg[data-lazycat-image-kind="block"]{display:block!important;margin-left:auto!important;margin-right:auto!important}'+
        '[data-lazycat-image-sequence]{text-indent:0!important;margin-left:0!important;margin-right:0!important;padding-left:0!important;padding-right:0!important;break-inside:auto!important}'+
        '[data-lazycat-image-sequence] img[data-lazycat-image-kind="block"],[data-lazycat-image-sequence] svg[data-lazycat-image-kind="block"]{display:block!important;max-width:100%!important;margin-left:auto!important;margin-right:auto!important;break-inside:avoid!important;vertical-align:top!important}'+
        '[data-lazycat-image-scroll]{display:block!important;overflow:auto!important;overscroll-behavior:contain;box-sizing:border-box;break-inside:avoid!important;max-width:100%!important}'+
        '[data-lazycat-image-error]{outline:1px dashed #888!important;color:inherit}':'')+
        ':root[data-lazycat-white-images] [data-lazycat-image-kind="block"],:root[data-lazycat-white-images][data-lazycat-image-kind="block"]{background-color:white!important}';
      window.__lazycatImages={fixed,fixedArtwork,standalone:!!standalone,images,dimensions,
        background:white=>root.toggleAttribute('data-lazycat-white-images',!!white)};
      return true;
    })
    """;
}
