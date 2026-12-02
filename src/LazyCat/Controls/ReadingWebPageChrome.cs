namespace LazyCat.Controls;

// Web-backed book adapters can reuse this presentation without sharing parsers.
// A footer stays outside chapter content, so anchors, contents and pagination ignore it.
internal static class ReadingWebPageChrome
{
    internal const string Script="""
    (()=>{
      if(window.__lazycatPageChrome)return true;
      const create=container=>{
        let number=null,last='';
        const parent=container||document.documentElement;
        const position=container?'absolute':'fixed';
        const hide=()=>{last='';if(number){number.remove();number=null}};
        const set=s=>{
          const label=s.enabled!==false?s.label:null,key=JSON.stringify({...s,label});
          if(last===key)return true;last=key;
          if(!label){if(number){number.remove();number=null}return true}
          if(!number){number=document.createElement('div');number.setAttribute('data-lazycat-page-number','');number.setAttribute('aria-hidden','true');parent.appendChild(number)}
          number.style.cssText='all:initial!important;display:block!important;position:'+position+'!important;z-index:2147483646!important;pointer-events:none!important;user-select:none!important;-webkit-user-select:none!important;cursor:default!important;white-space:nowrap!important;background:transparent!important;font-family:system-ui,sans-serif!important;font-weight:400!important;font-style:normal!important;letter-spacing:0!important;direction:ltr!important;text-align:center!important;font-size:'+s.font+'px!important;line-height:'+s.line+'px!important;height:'+s.line+'px!important;color:'+s.ink+'!important;bottom:'+Math.max(s.clearance,(s.margin-s.line)/2)+'px!important;'+(s.left?'left:':'right:')+s.margin+'px!important;';
          number.textContent=label;
          if(number.getBoundingClientRect().width>(container?.clientWidth??window.innerWidth)-2*s.margin)number.style.setProperty('display','none','important');
          return true;
        };
        return {hide,set};
      };
      window.__lazycatPageChrome={...create(null),create};
      return true;
    })()
    """;
}
