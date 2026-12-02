using System.Text;
using System.Xml.Linq;
using LazyCat.Core;

namespace LazyCat.Services;

public sealed partial class EpubDocument
{
    public async Task<EpubReadingPosition?> MigrateBookmarkAsync(EpubReadingPosition old,CancellationToken token)
    {
        if(string.IsNullOrEmpty(Identifier)||old.PublicationId!=Identifier||old.PackagePath is { } package&&IsAlternatePackage(package))return null;
        var needle=Normalize((old.Before??"")+(old.After??""));
        if(needle.Length<24||needle.Length>144)return null;
        var before=Normalize(old.Before??"").Length;
        EpubReadingPosition? result=null;
        foreach(var chapter in Spine.Distinct(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if(ResourceType(chapter) is not ("application/xhtml+xml" or "text/html"))continue;
            using var input=await ReadWebResourceAsync(chapter,token);
            using var budget=ResourceBudget.Shared.Reserve("epub-bookmark-search",checked(input.Value.Length*48L+65536));
            using var admission=await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Document,token);
            var matches=await Task.Run(()=>FindBookmarkMatches(input.Value,needle,before,token),token);
            if(matches.Count>1||matches.Count==1&&result is not null)return null;
            if(matches.Count==1)
            {
                var match=matches[0];
                result=old with{ChapterPath=chapter,DomPath=null,CharacterOffset=match.Offset,Offset=0,
                    Cfi=CreateCfi(chapter,match.Path+":"+match.Offset),PackagePath=PackagePath,PublicationId=Identifier};
            }
        }
        token.ThrowIfCancellationRequested();
        if(SourceVersion.Capture(Path)!=new SourceVersion(true,SourceLength,SourceModifiedUtc))throw new IOException("EPUB 来源已变化，请刷新后重开。");
        return result;
    }
    private static string Normalize(string value)
    {
        var output=new StringBuilder();
        foreach(var c in value){if(char.IsWhiteSpace(c)){if(output.Length==0||output[^1]!=' ')output.Append(' ');}else output.Append(c);}
        return output.ToString();
    }
    private static List<(string Path,int Offset)> FindBookmarkMatches(byte[] bytes,string needle,int before,CancellationToken token)
    {
        var xml=ParseWebXml(bytes,recoverDisplay:true);var body=xml.Descendants().FirstOrDefault(e=>e.Name.LocalName=="body");
        if(body is null)return [];
        var text=new StringBuilder();var points=new List<(XText Node,int Offset)>();
        foreach(var node in body.DescendantNodes().OfType<XText>())
        {
            token.ThrowIfCancellationRequested();
            if(node.Ancestors().Any(e=>e.Name.LocalName.ToLowerInvariant() is "script" or "style" or "iframe" or "object" or "embed" or "form"))continue;
            for(var i=0;i<node.Value.Length;i++)
            {
                var c=node.Value[i];if(char.IsWhiteSpace(c)){if(text.Length>0&&text[^1]==' ')continue;c=' ';}
                text.Append(c);points.Add((node,i));
            }
        }
        var content=text.ToString();var results=new List<(string,int)>();
        for(var at=content.IndexOf(needle,StringComparison.Ordinal);at>=0;at=content.IndexOf(needle,at+1,StringComparison.Ordinal))
        {
            token.ThrowIfCancellationRequested();var point=points[Math.Min(at+before,points.Count-1)];
            var parent=point.Node.Parent!;var parts=new Stack<int>();
            for(var e=parent;e.Parent is { } ancestor;e=ancestor)parts.Push((ancestor.Elements().TakeWhile(n=>n!=e).Count()+1)*2);
            if(parts.Count>256)return [];
            var slot=1;var offset=point.Offset;
            for(var n=parent.FirstNode;n!=point.Node&&n is not null;n=n.NextNode)
                if(n is XElement){slot+=2;offset=point.Offset;}else if(n is XText t)offset+=t.Value.Length;
            results.Add((string.Concat(parts.Select(n=>"/"+n))+"/"+slot,offset));
            if(results.Count==2)break;
        }
        return results;
    }
}
