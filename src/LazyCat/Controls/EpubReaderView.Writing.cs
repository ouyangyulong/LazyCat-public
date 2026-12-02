using System.Text.Json;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    public ReadingDirectionPolicy Direction => ReadingDirectionPolicy.ForFlow(!Continuous && Appearance.Vertical,
        preferPageLeft == true);
    public bool CanChangeTextDirection=>Document?.HasReflowableReadingContent==true;
    public Task SetVerticalAsync(bool vertical)
    {
        if(!Interaction.CanChangeLayout||!CanChangeTextDirection||Appearance.Vertical==vertical)return Task.CompletedTask;
        SetAppearance(Appearance with{Vertical=vertical});return layoutTransition;
    }
    private static readonly string WritingScript="""
    (()=>{
      if(window.__lazycatWriting)return true;
      const body=document.body||document.documentElement,original=new WeakMap(),quotes=__QUOTE_MAP__;
      const protectedSelector='[data-lazycat-role="cover"],[data-lazycat-role="contents"],figure,figcaption,[role="doc-caption"],.caption,.image-caption,.figure-caption';
      let active=false;
      const eligible=()=>!window.__lazycatImages.fixed&&!window.__lazycatImages.standalone&&!body.matches('[data-lazycat-role="cover"],[data-lazycat-role="contents"]');
      const set=requested=>{
        const next=!!requested&&eligible();if(next===active)return active;
        // A reading anchor may have split a text node. Merge it through the
        // existing anchor owner before applying equal-length display changes.
        if(window.__lazycatAnchor)window.__lazycatAnchor.clear();
        const walker=document.createTreeWalker(body,NodeFilter.SHOW_TEXT);let n;
        while(n=walker.nextNode()){
          if(n.parentElement.closest('script,style,svg,'+protectedSelector))continue;
          let value=original.get(n);
          if(value===undefined){if(!/[“”‘’「」『』﹃﹄]/.test(n.data))continue;value=n.data;original.set(n,value)}
          n.data=next?value.replace(/[“”‘’「」『』﹃﹄]/g,c=>quotes[c]||c):value;
        }
        active=next;return active;
      };
      window.__lazycatWriting={set,eligible,active:()=>active,protectedSelector,original:n=>original.get(n)??n.data};return true;
    })()
    """.Replace("__QUOTE_MAP__",JsonSerializer.Serialize(ReadingVerticalPunctuation.Quotes));
}
