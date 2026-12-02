using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LazyCat.Core;

// Display-only recovery. Package metadata and format anchors remain the caller's responsibility.
public static class ReadingMarkupRecovery
{
    public const string FailureText="此处内容解析失败";
    private static readonly HashSet<string> VoidTags=new("area base br col embed hr img input link meta param source track wbr".Split(' '),StringComparer.OrdinalIgnoreCase);
    private static readonly Regex Tokens=new("<!--[\\s\\S]*?-->|<!\\[CDATA\\[[\\s\\S]*?\\]\\]>|<[^>\\\"']*(?:(?:\\\"[^\\\"]*\\\"|'[^']*')[^>\\\"']*)*>|[^<]+|<",RegexOptions.Compiled,TimeSpan.FromSeconds(1));
    public static XDocument Recover(string text)
    {
        if(text.Length>32*1024*1024)throw new InvalidDataException("阅读内容超过恢复限制。");
        var container=new XElement("recovery");
        var stack=new List<XElement>{container};
        var count=0;
        void Failure()=>stack[^1].Add(new XElement(stack[^1].Name.Namespace+"span",new XAttribute("data-lazycat-parse-failure","true"),FailureText));
        foreach(Match token in Tokens.Matches(text))
        {
            if(++count>200000)throw new InvalidDataException("阅读内容节点超过恢复限制。");
            var value=token.Value;
            if(value.StartsWith("<!--",StringComparison.Ordinal)||value.StartsWith("<?",StringComparison.Ordinal)||value.StartsWith("<!DOCTYPE",StringComparison.OrdinalIgnoreCase))continue;
            if(value.StartsWith("<![CDATA[",StringComparison.Ordinal)){stack[^1].Add(new XText(value[9..^3]));continue;}
            if(!value.StartsWith('<'))
            {
                // Decode XML entities using the same bounded, external-entity-free parser.
                try{var node=Parse("<text>"+value+"</text>");stack[^1].Add(new XText(node.Value));}
                catch(XmlException){Failure();}
                continue;
            }
            if(value.StartsWith("</",StringComparison.Ordinal))
            {
                var name=value[2..^1].Trim();
                var index=stack.FindLastIndex(e=>e.Name.LocalName==name||e.GetPrefixOfNamespace(e.Name.Namespace) is {Length:>0} prefix&&prefix+":"+e.Name.LocalName==name);
                if(index<=0){Failure();continue;}
                if(index!=stack.Count-1)
                {
                    var failed=stack[index+1];
                    failed.ReplaceWith(new XElement(stack[index].Name.Namespace+"span",new XAttribute("data-lazycat-parse-failure","true"),FailureText));
                }
                stack.RemoveRange(index,stack.Count-index);continue;
            }
            try
            {
                if(value.Length<3||!char.IsLetter(value[1])){Failure();continue;}
                var opening=value.EndsWith("/>",StringComparison.Ordinal)?value:value[..^1]+"/>";
                // Inherit namespace declarations, without importing any content or DTD.
                var context=new XElement(stack[^1].GetDefaultNamespace()+"context");
                foreach(var attribute in stack.SelectMany(e=>e.Attributes().Where(a=>a.IsNamespaceDeclaration)).GroupBy(a=>a.Name).Select(g=>g.Last()))context.SetAttributeValue(attribute.Name,attribute.Value);
                var serialized=context.ToString(SaveOptions.DisableFormatting);
                var end=serialized.LastIndexOf("/>",StringComparison.Ordinal);
                var parsed=Parse(serialized[..end]+">"+opening+"</context>").Elements().Single();
                parsed.Remove();stack[^1].Add(parsed);
                if(!value.EndsWith("/>",StringComparison.Ordinal)&&!VoidTags.Contains(parsed.Name.LocalName))
                {
                    if(stack.Count>=256)throw new InvalidDataException("阅读内容嵌套超过恢复限制。");
                    stack.Add(parsed);
                }
            }
            catch(XmlException){Failure();}
        }
        if(stack.Count>1)
        {
            var failed=stack.LastOrDefault(e=>e!=container&&e.Name.LocalName is not ("html" or "body"))??stack[^1];
            if(failed.Name.LocalName is "html" or "body")Failure();
            else failed.ReplaceWith(new XElement("span",new XAttribute("data-lazycat-parse-failure","true"),FailureText));
        }
        var root=container.Elements().FirstOrDefault(e=>e.Name.LocalName is "html" or "svg");
        if(root is not null){root.Remove();return new XDocument(root);}
        return new XDocument(new XElement("html",new XElement("body",container.Nodes().ToArray())));
    }
    private static XElement Parse(string text)
    {
        using var input=new StringReader(text);
        using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=32*1024*1024});
        return XElement.Load(reader,LoadOptions.PreserveWhitespace);
    }
}
