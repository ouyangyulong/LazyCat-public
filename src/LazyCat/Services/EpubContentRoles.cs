using System.Xml.Linq;

namespace LazyCat.Services;

public enum EpubContentRole { Body, Cover, Contents, FrontMatter }

internal static class EpubContentRoles
{
    internal static EpubContentRole? FromType(string value)
    {
        foreach (var token in value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var role = Label(token);
            if (role is not null) return role;
            if (token is "bodymatter" or "chapter") return EpubContentRole.Body;
            if (token == "frontmatter") return EpubContentRole.FrontMatter;
        }
        return null;
    }
    internal static EpubContentRole? Label(string value) => value.Trim().ToLowerInvariant().Replace('_','-') switch
    {
        "cover" or "cover-page" or "coverpage" or "doc-cover" or "封面" => EpubContentRole.Cover,
        "toc" or "contents" or "table-of-contents" or "table of contents" or "doc-toc" or "目录" or "目錄" => EpubContentRole.Contents,
        "title" or "titlepage" or "title-page" or "title page" or "halftitlepage" or "copyright" or "copyright-page" or "扉页" or "扉頁" or "版权" or "版權" => EpubContentRole.FrontMatter,
        _ => null
    };
    internal static EpubContentRole? Element(XElement element)
    {
        var semantic = element.Attributes().FirstOrDefault(a => a.Name.LocalName == "type" && a.Name.NamespaceName == "http://www.idpf.org/2007/ops")?.Value;
        if (semantic is not null && FromType(semantic) is { } declared) return declared;
        if (FromType((string?)element.Attribute("role") ?? "") is { } aria) return aria;
        if (element.Name.LocalName == "nav") return EpubContentRole.Contents;
        // Legacy publications often mark a cover/toc container without EPUB 3 semantics.
        foreach (var token in (((string?)element.Attribute("class") ?? "") + " " + (string?)element.Attribute("id")).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))
            if (Label(token) is EpubContentRole.Cover or EpubContentRole.Contents) return Label(token);
        return null;
    }
}
