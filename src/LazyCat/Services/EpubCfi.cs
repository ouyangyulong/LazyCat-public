using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace LazyCat.Services;

// Text/element CFIs use source XML element order, never the injected reader DOM.
public static class EpubCfi
{
    public sealed record Location(int[] PackageSteps,string LocalPath,int CharacterOffset,string? PackageId,
        IReadOnlyDictionary<string,string> Assertions,string? Before,string? After);
    public static string Escape(string value)=>string.Concat(value.Select(c=>"^[](),;=".Contains(c)?"^"+c:c.ToString()));
    private static string[]? Split(string value,char delimiter)
    {
        var parts=new List<string>();var start=0;var bracket=0;
        for(var i=0;i<value.Length;i++)
        {
            if(value[i]=='^'){if(++i==value.Length)return null;continue;}
            if(value[i]=='['&&++bracket>1)return null;
            if(value[i]==']'&&--bracket<0)return null;
            if(value[i]==delimiter&&bracket==0){parts.Add(value[start..i]);start=i+1;}
        }
        if(bracket!=0)return null;parts.Add(value[start..]);return parts.ToArray();
    }
    private static string? WithoutAssertions(string value)
    {
        if(Split(value,'!') is null)return null;
        var output=new StringBuilder();var bracket=0;
        for(var i=0;i<value.Length;i++)
        {
            var c=value[i];if(c=='^'){if(++i==value.Length||bracket==0)return null;continue;}
            if(c=='['){bracket++;continue;}if(c==']'){bracket--;continue;}
            if(bracket==0)output.Append(c);
        }
        return output.ToString();
    }
    public static Location? Parse(string? value)
    {
        if(value is null||value.Length>8192)return null;
        if(value.StartsWith('#'))value=value[1..];
        if(!value.StartsWith("epubcfi(",StringComparison.Ordinal)||!value.EndsWith(')'))return null;
        var ranges=Split(value[8..^1],',');if(ranges is null||ranges.Length is not (1 or 3))return null;
        // A range navigates to its start; the end is still syntax-checked.
        var point=ranges[0]+(ranges.Length==3?ranges[1]:"");
        if(ranges.Length==3&&Parse("epubcfi("+ranges[0]+ranges[2]+")") is null)return null;
        var pieces=Split(point,'!');if(pieces is not {Length:2})return null;
        var package=WithoutAssertions(pieces[0]);var local=WithoutAssertions(pieces[1]);
        if(package is null||local is null)return null;
        var packageSteps=Steps(package);if(packageSteps is null||packageSteps.Any(n=>n%2!=0))return null;
        var offset=0;var colon=local.IndexOf(':');
        if(colon>=0){if(!int.TryParse(local[(colon+1)..],NumberStyles.None,CultureInfo.InvariantCulture,out offset))return null;local=local[..colon];}
        var steps=Steps(local);if(steps is null||steps.Take(steps.Length-1).Any(n=>n%2!=0)||colon>=0&&steps[^1]%2==0)return null;
        var assertions=new Dictionary<string,string>(StringComparer.Ordinal);string? left=null,right=null;
        var raw=pieces[1];var plain=new StringBuilder();
        for(var i=0;i<raw.Length;i++)
        {
            if(raw[i]!='['){plain.Append(raw[i]);continue;}
            var assertion=new StringBuilder();
            for(i++;i<raw.Length&&raw[i]!=']';i++)
            {if(raw[i]=='^'&&i+1<raw.Length){assertion.Append('^');assertion.Append(raw[++i]);}else assertion.Append(raw[i]);}
            var text=assertion.ToString();
            if(plain.ToString().Contains(':'))
            {
                var fields=Split(Split(text,';')![0],',')!;
                if(fields.Length==1&&fields[0].Length==0)continue;
                if(fields.Length!=2)return null;left=Unescape(fields[0]);right=Unescape(fields[1]);
            }
            else if(text.Length>0)assertions[plain.ToString()]=Unescape(Split(text,';')![0]);
        }
        string? packageId=null;
        var opening=-1;
        for(var i=0;i<pieces[0].Length;i++){if(pieces[0][i]=='^'){i++;continue;}if(pieces[0][i]=='[')opening=i;}
        if(opening>=0)
        {
            var id=new StringBuilder();
            for(var i=opening+1;i<pieces[0].Length&&pieces[0][i]!=']';i++)
            {if(pieces[0][i]=='^'&&i+1<pieces[0].Length)id.Append(pieces[0][++i]);else id.Append(pieces[0][i]);}
            packageId=id.ToString();
        }
        return new(packageSteps,local,offset,packageId,assertions,left,right);
    }
    private static string Unescape(string value)
    {
        var result=new StringBuilder();for(var i=0;i<value.Length;i++){if(value[i]=='^'&&i+1<value.Length)i++;result.Append(value[i]);}return result.ToString();
    }
    private static int[]? Steps(string value)
    {
        if(!value.StartsWith('/'))return null;var result=new List<int>();
        foreach(var part in value[1..].Split('/'))
        {if(!int.TryParse(part,NumberStyles.None,CultureInfo.InvariantCulture,out var n)||n<=0||result.Count>=256)return null;result.Add(n);}
        return result.Count==0?null:result.ToArray();
    }
    internal static bool MatchesSource(XDocument document, Location point, string? before, string? after)
    {
        if (document.Root is not { } element || Steps(point.LocalPath) is not { } steps) return false;
        var prefix = "";
        foreach (var step in steps)
        {
            if (step % 2 != 0)
            {
                var text = new StringBuilder();
                var slot = 1;
                foreach (var node in element.Nodes())
                {
                    if (node is XElement) slot += 2;
                    if (slot > step) break;
                    if (slot == step && node is XText data) text.Append(data.Value);
                }
                if (text.Length == 0 || point.CharacterOffset > text.Length) return false;
                var value = text.ToString().AsSpan();
                var left = value[..point.CharacterOffset];
                var right = value[point.CharacterOffset..];
                return left.EndsWith(before.AsSpan(), StringComparison.Ordinal)
                    && right.StartsWith(after.AsSpan(), StringComparison.Ordinal)
                    && left.EndsWith(point.Before.AsSpan(), StringComparison.Ordinal)
                    && right.StartsWith(point.After.AsSpan(), StringComparison.Ordinal);
            }

            prefix += "/" + step.ToString(CultureInfo.InvariantCulture);
            if (element.Elements().ElementAtOrDefault(step / 2 - 1) is not { } child
                || child.Name.LocalName.ToLowerInvariant() is "script" or "iframe" or "object" or "embed" or "form" or "base"
                || point.Assertions.TryGetValue(prefix, out var id) && (string?)child.Attribute("id") != id) return false;
            element = child;
        }
        return string.IsNullOrEmpty(before) && string.IsNullOrEmpty(after);
    }
    public static void Annotate(XDocument document)
    {
        if(document.Root is not { } root)return;
        foreach(var element in root.DescendantsAndSelf())
        {element.Attribute("data-lazycat-cfi")?.Remove();element.Attribute("data-lazycat-cfi-text")?.Remove();}
        var visited=0;
        void Visit(XElement element,string path,int depth=0)
        {
            if(depth>256||++visited>50000)return;
            element.SetAttributeValue("data-lazycat-cfi",path);
            var groups=new List<object>();var slot=1;var text=new StringBuilder();
            void Flush(){if(text.Length>0){groups.Add(new{step=slot,text=text.ToString()});text.Clear();}}
            var index=0;
            foreach(var node in element.Nodes())
                if(node is XElement child){Flush();Visit(child,path+"/"+(++index*2),depth+1);slot+=2;}
                else if(node is XText data)text.Append(data.Value);
            Flush();element.SetAttributeValue("data-lazycat-cfi-text",JsonSerializer.Serialize(groups));
        }
        // The document element itself is the root, not a /2 step.
        Visit(root,"");
    }
}
