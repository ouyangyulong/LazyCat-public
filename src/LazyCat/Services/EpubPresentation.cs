using System.Xml.Linq;

namespace LazyCat.Services;

public enum EpubLayout { Reflowable, PrePaginated }
public enum EpubSpread { Auto, None, Landscape, Both }
public enum EpubPageSide { Default, Left, Right, Center }
public sealed record EpubPresentation(EpubLayout Layout=EpubLayout.Reflowable,EpubSpread Spread=EpubSpread.Auto,EpubPageSide Side=EpubPageSide.Default,EpubFlow Flow=EpubFlow.Auto);

public sealed partial class EpubDocument
{
    public bool RightToLeft {get;private set;}
    public bool HasPageSideConstraints {get;private set;}
    public bool HasReflowableReadingContent {get;private set;}
    public string? ReadingConstraintNotice {get;private set;}
    private void InitializeReadingConstraints()
    {
        // Metadata is immutable after opening; avoid scanning every spine item
        // again on each page-state/menu update in a large publication.
        HasPageSideConstraints=Presentations.Any(p=>p.Side is EpubPageSide.Left or EpubPageSide.Right);
        HasReflowableReadingContent=Enumerable.Range(0,Spine.Count).Any(i=>PresentationAt(i).Layout==EpubLayout.Reflowable
            &&ResourceRole(Spine[i]) is not (EpubContentRole.Cover or EpubContentRole.Contents));
        if(Presentations.Count>0&&Presentations.All(p=>p.Layout==EpubLayout.PrePaginated))
        {ReadingConstraintNotice=null;return;}
        ReadingConstraintNotice=HasPageSideConstraints
        ?"本书指定了页面左右位置。"
        :Presentations.Any(p=>p.Side==EpubPageSide.Center||p.Spread==EpubSpread.None)?"本书要求部分页面单独显示；保留原书单双页要求。":null;
        if(Presentations.Any(p=>p.Flow is EpubFlow.ScrolledDocument or EpubFlow.ScrolledContinuous))
            ReadingConstraintNotice=(ReadingConstraintNotice is null?"":ReadingConstraintNotice+"\n")+"本书建议滚动呈现；当前阅读器使用分页阅读，保留正文与书内导航。";
    }
    public IReadOnlyList<EpubPresentation> Presentations {get;private set;}=[];
    public EpubPresentation PresentationAt(int chapter)=>chapter>=0&&chapter<Presentations.Count?Presentations[chapter]:new();
    private static EpubPresentation[] ReadPresentations(XDocument opf,XElement spine)
    {
        string Meta(string name)=>Nodes(opf,"metadata").Elements().FirstOrDefault(e=>e.Name.LocalName=="meta"&&Attr(e,"property")==name)?.Value.Trim()??"";
        var layout=Meta("rendition:layout")=="pre-paginated"?EpubLayout.PrePaginated:EpubLayout.Reflowable;
        var spread=Meta("rendition:spread") switch {"none"=>EpubSpread.None,"landscape"=>EpubSpread.Landscape,"both" or "portrait"=>EpubSpread.Both,_=>EpubSpread.Auto};
        EpubFlow Flow(string value)=>value switch{"paginated"=>EpubFlow.Paginated,"scrolled-doc"=>EpubFlow.ScrolledDocument,"scrolled-continuous"=>EpubFlow.ScrolledContinuous,_=>EpubFlow.Auto};
        var flow=Flow(Meta("rendition:flow"));
        return spine.Elements().Where(e=>e.Name.LocalName=="itemref").Select(e=>
        {
            var tokens=Attr(e,"properties").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            var localLayout=tokens.Contains("rendition:layout-pre-paginated")?EpubLayout.PrePaginated:tokens.Contains("rendition:layout-reflowable")?EpubLayout.Reflowable:layout;
            var localSpread=tokens.Contains("rendition:spread-none")?EpubSpread.None:tokens.Contains("rendition:spread-landscape")?EpubSpread.Landscape:tokens.Any(t=>t is "rendition:spread-both" or "rendition:spread-portrait")?EpubSpread.Both:tokens.Contains("rendition:spread-auto")?EpubSpread.Auto:spread;
            var side=tokens.Any(t=>t is "page-spread-left" or "rendition:page-spread-left")?EpubPageSide.Left:tokens.Any(t=>t is "page-spread-right" or "rendition:page-spread-right")?EpubPageSide.Right:tokens.Contains("rendition:page-spread-center")?EpubPageSide.Center:EpubPageSide.Default;
            var flowToken=tokens.FirstOrDefault(t=>t.StartsWith("rendition:flow-",StringComparison.Ordinal));
            return new EpubPresentation(localLayout,localSpread,side,flowToken is null?flow:Flow(flowToken[15..]));
        }).ToArray();
    }
}
