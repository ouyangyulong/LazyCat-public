using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Xml;
using System.Xml.Linq;
using LazyCat.Core;

namespace LazyCat.Services;

public enum EpubFlow { Auto, Paginated, ScrolledDocument, ScrolledContinuous }

public sealed partial class EpubDocument
{
    public string PackagePath {get;private set;}="";
    public string Identifier {get;private set;}="";
    private int packageSpineStep;
    private string[] spineIds=[];
    public string? CreateCfi(string chapter,string? local)
    {
        var index=IndexOf(chapter);if(index<0||string.IsNullOrEmpty(local))return null;
        return $"epubcfi(/{packageSpineStep}/{(index+1)*2}[{EpubCfi.Escape(spineIds[index])}]!{local})";
    }
    public (string Chapter,EpubCfi.Location Location)? ResolveCfi(string cfi)
    {
        var point=EpubCfi.Parse(cfi);
        if(point is null||point.PackageSteps.Length!=2||point.PackageSteps[0]!=packageSpineStep)return null;
        var index=point.PackageSteps[1]/2-1;
        if(!string.IsNullOrEmpty(point.PackageId))index=Array.IndexOf(spineIds,point.PackageId);
        return index>=0&&index<Spine.Count?(Spine[index],point):null;
    }
    private readonly HashSet<string> alternatePackagePaths = new(StringComparer.Ordinal);
    internal bool IsAlternatePackage(string path) => alternatePackagePaths.Contains(path);
    internal bool IsDefaultPackage { get; private set; }
    internal bool HasUntriedPackage(HashSet<string> attempted) => !alternatePackagePaths.IsSubsetOf(attempted);
    public IReadOnlyList<bool> LinearItems {get;private set;}=[];
    public int FirstLinearChapter=>Enumerable.Range(0,LinearItems.Count).FirstOrDefault(i=>LinearItems[i]);
    private Dictionary<string,string> fallbackTargets=new(StringComparer.Ordinal);
    public string ResolveReadingTarget(string target)
    {
        var split=target.Split('#',2);
        return fallbackTargets.GetValueOrDefault(split[0],split[0])+(split.Length==2?"#"+split[1]:"");
    }
    private static bool IsReadingType(string type)=>type is "application/xhtml+xml" or "text/html" or "image/svg+xml";
    private static bool IsStaticResourceType(string type)=>IsReadingType(type)||type is "image/jpeg" or "image/png" or "image/gif" or "image/webp" or "image/avif" or "image/bmp"
        or "text/css" or "font/ttf" or "font/otf" or "font/woff" or "font/woff2" or "application/vnd.ms-opentype" or "application/font-sfnt" or "application/font-woff";
    private static void ReadResourceFallbacks(ZipArchive zip,string package,Dictionary<string,XElement> manifest,Dictionary<string,string> aliases)
    {
        foreach(var item in manifest.Values.Where(e=>Attr(e,"fallback").Length>0))
        {
            var origin=Resolve(package,Attr(item,"href"));if(aliases.ContainsKey(origin))continue;
            var current=item;var visited=new HashSet<string>(StringComparer.Ordinal);
            while(visited.Add(Attr(current,"id")))
            {
                var path=Resolve(package,Attr(current,"href"));
                if(IsStaticResourceType(Attr(current,"media-type"))&&zip.GetEntry(path) is not null)
                {if(origin!=path)aliases[origin]=path;break;}
                if(!manifest.TryGetValue(Attr(current,"fallback"),out var next))break;current=next;
            }
        }
    }
    private static string[] DeclaredPackagePaths(XContainer container) =>
        Nodes(container, "rootfile").Select(element =>
        {
            try { return EpubResourceServer.Normalize(Attr(element, "full-path")); }
            catch (InvalidDataException) { return ""; }
        }).ToArray();

    private static T ReadAvailablePackage<T>(string[] paths, HashSet<string>? attempted, CancellationToken token,
        Func<string, T> read)
    {
        attempted ??= new(StringComparer.Ordinal);
        ExceptionDispatchInfo? firstError = null;
        foreach (var package in paths)
        {
            token.ThrowIfCancellationRequested();
            if (package.Length == 0 || !attempted.Add(package)) continue;
            try { return read(package); }
            catch (Exception error) when (error is InvalidDataException or XmlException or NotSupportedException
                or ArgumentException or UriFormatException or ResourceLimitException)
            {
                firstError ??= ExceptionDispatchInfo.Capture(error);
            }
        }
        token.ThrowIfCancellationRequested();
        firstError?.Throw();
        throw new InvalidDataException("EPUB 没有可用的内容清单。");
    }

    private static string ResolveSpineItem(ZipArchive zip,string package,Dictionary<string,XElement> manifest,string id,Dictionary<string,string> aliases)
    {
        var seen=new HashSet<string>(StringComparer.Ordinal);var paths=new List<string>();
        while(seen.Add(id)&&manifest.TryGetValue(id,out var item))
        {
            var path=Resolve(package,Attr(item,"href"));paths.Add(path);
            if(IsReadingType(Attr(item,"media-type"))&&zip.GetEntry(path) is not null)
            {foreach(var prior in paths)aliases[prior]=path;return path;}
            id=Attr(item,"fallback");
            if(id.Length==0)break;
        }
        throw new InvalidDataException("EPUB 阅读资源没有可用的正文后备，或后备链失效／循环。");
    }
}
