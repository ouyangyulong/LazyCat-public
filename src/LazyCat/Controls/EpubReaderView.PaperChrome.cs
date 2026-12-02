using System.Text.Json;
using Avalonia.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private const string NumberCapability="""
    (view=>{const body=view.document.body||view.document.documentElement;
      return !view.__lazycatImages?.fixed&&body.getAttribute('data-lazycat-role')!=='cover'
        &&!Array.from(body.querySelectorAll('[data-lazycat-role="cover"]')).some(e=>Array.from(e.getClientRects()).some(r=>r.right>0&&r.left<view.innerWidth&&r.bottom>0&&r.top<view.innerHeight));})
    """;
    private readonly LatestWorkQueue paperNumberUpdates=new();
    private string? paperNumberIdentity;
    private bool sourceInvalid;
    public bool EnsureSourceCurrent()
    {
        if(Document is not { } document)return false;
        if(!sourceInvalid&&SourceVersion.Capture(document.Path)==new SourceVersion(true,document.SourceLength,document.SourceModifiedUtc))return true;
        sourceInvalid=true;ClearBookPrefetch();ClearRetainedTurnFrame();ClearBookPageNumbers();BookPageCountError="EPUB 来源已变化，请刷新后重开。";
        ViewChanged?.Invoke();Notice?.Invoke(BookPageCountError);return false;
    }
    public bool HasReflowableContent=>Document?.Presentations.Any(p=>p.Layout==EpubLayout.Reflowable)==true;
    private ReadingPageChrome PageChromeAt(int chapter)=>new(
        Document?.PresentationAt(chapter).Layout==EpubLayout.Reflowable,
        Document is { } doc&&chapter>=0&&chapter<doc.Spine.Count&&doc.ResourceRole(doc.Spine[chapter])==EpubContentRole.Cover);
    private string? SourcePageLabelAt(int chapter, int page)
    {
        if (!Appearance.UseSourcePageLabels || Document is not { } document || bookPageIndex is not { } index)
            return null;
        return document.SourcePagesAt(chapter).FirstOrDefault(marker =>
            !string.IsNullOrWhiteSpace(marker.SourcePageLabel) && index.TargetIsOnPage(marker.Target, chapter, page))?.SourcePageLabel;
    }

    public string FormatPageFooter(ReadingPageNumbers pages)
    {
        var footer = pages.Footer(BookPageCountProgress, BookPageCountError);
        if (!Appearance.UseSourcePageLabels || bookPageIndex is not { } index || pages.First is not { } first)
            return footer;
        string? Label(int number)
        {
            var (chapter, page) = index.Locate(number - 1);
            return SourcePageLabelAt(chapter, page);
        }
        var firstLabel = Label(first);
        var lastLabel = pages.Last > first ? Label(pages.Last.Value) : null;
        var source = firstLabel is not null && lastLabel is not null && firstLabel != lastLabel
            ? $"{firstLabel}–{lastLabel}" : firstLabel ?? lastLabel;
        return source is null ? footer : $"原书 {source} · 阅读{footer}";
    }

    private void QueuePaperNumbers()=>_=RefreshPaperNumbersAsync();
    private string PaperNumberPayload(LeafLocation location, bool left, Avalonia.Media.Color paper)
    {
        var (chapter,page)=location;
        var chrome=PageChromeAt(chapter);
        var number=bookPageIndex?.PageAt(chapter,page)+1;
        return JsonSerializer.Serialize(new { label=chrome.Label(number,SourcePageLabelAt(chapter,page)),left,
            margin=chrome.Margin((double)Appearance.PageMargin),font=ReadingPageChrome.FontSize,line=ReadingPageChrome.LineHeight,
            clearance=ReadingPageChrome.Clearance,ink=ReadingPageChrome.IsDark(paper.R,paper.G,paper.B)
                ? ReadingPageChrome.DarkInk : ReadingPageChrome.LightInk });
    }
    private static Task<string?> ApplyPaperNumberAsync(NativeWebView web, string payload, CancellationToken token=default) =>
        web.InvokeReadingScript(ReadingWebPageChrome.Script+";window.__lazycatPageChrome.set({..."+payload+",enabled:"+NumberCapability+"(window)});true",token);

    private Task RefreshPaperNumbersAsync()
    {
        if (ScrollPages) return SyncStripPageNumbersAsync();
        if(Continuous||Document is not { } document||engine is null||!ready)return paperNumberUpdates.WhenIdle;
        var version=generation;var layout=LayoutKey;var index=bookPageIndex;var primary=engine.Value;var first=FirstLeaf;var companion=secondLeaf;
        var leaves=new List<(NativeWebView Web,string Payload)>{(primary,PaperNumberPayload(first,DisplayPages==2&&!PrimaryOnRight,PaperColor))};
        if(companion is { } next&&peerEngine is { } peer)leaves.Add((peer.Value,PaperNumberPayload(next,DisplayPages==2&&PrimaryOnRight,peerPaperColor)));
        var payloads=leaves.Select(p=>p.Payload).ToArray();
        var identity=$"{version}/{peerGeneration}/{layout}/{pageCountKey}/{bookPageIndex?.Revision}/"+string.Join("|",payloads);
        if(paperNumberIdentity==identity)return paperNumberUpdates.WhenIdle;
        paperNumberIdentity=identity;
        return paperNumberUpdates.Replace(async token=>
        {
            try
            {
                for(var i=0;i<leaves.Count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    if(!ReferenceEquals(Document,document)||engine?.Value!=primary||version!=generation||FirstLeaf!=first||secondLeaf!=companion||LayoutKey!=layout||!ReferenceEquals(index,bookPageIndex))return;
                    await ApplyPaperNumberAsync(leaves[i].Web,payloads[i]);
                }
            }
            catch(OperationCanceledException){}
            catch(Exception error)
            {if(paperNumberIdentity==identity)paperNumberIdentity=null;System.Diagnostics.Trace.WriteLine("Reading paper footer: "+error.Message);}
        });
    }
}
