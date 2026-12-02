using LazyCat.Core;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace LazyCat.Services;

public sealed record EpubChapter(string Title, string Target, IReadOnlyList<EpubChapter> Children, string? SourcePageLabel=null);
public sealed partial class EpubDocument : IDisposable
{
    public string Path { get; }
    public string Title { get; }
    public long SourceLength { get; }
    public DateTime SourceModifiedUtc { get; }
    public IReadOnlyList<string> Spine { get; }
    public IReadOnlyList<EpubChapter> Chapters { get; private set; }
    private readonly IReadOnlyDictionary<string,EpubContentRole> publicationRoles;
    private readonly Dictionary<string,int> spinePositions=new(StringComparer.Ordinal);
    private KindleBookPackage? convertedPackage;

    public void Dispose() => convertedPackage?.Dispose();

    private ZipArchive OpenResourcePackage() => convertedPackage?.Open() ?? OpenSourcePackage(Path);
    private static ZipArchive OpenSourcePackage(string path)
    {
        var stream = BackgroundFileRead.Open(path);
        try { return new ZipArchive(stream, ZipArchiveMode.Read); }
        catch { stream.Dispose(); throw; }
    }
    private EpubDocument(string path, string title, string[] spine, EpubChapter[] chapters, IReadOnlyDictionary<string,EpubContentRole> roles)
    {
        Path = path; Title = title; Spine = spine; Chapters = chapters; publicationRoles = roles;
        var version=LazyCat.Core.SourceVersion.Capture(path);
        if(!version.Exists)throw new FileNotFoundException("EPUB 来源不可访问。",path);
        SourceLength=version.Length;SourceModifiedUtc=version.Modified;
        for(var i=0;i<spine.Length;i++)spinePositions.TryAdd(spine[i],i);
    }
    public static string Resolve(string document, string reference)
    {
        if (reference.Contains('\\') || Uri.TryCreate(reference, UriKind.Absolute, out _))
            throw new InvalidDataException("不支持外部 EPUB 资源。");
        var hash = reference.IndexOf('#');
        var fragment = hash < 0 ? "" : reference[hash..];
        var resource = hash < 0 ? reference : reference[..hash];
        if (resource.Length == 0) return document.Split('#')[0] + fragment;
        var parts = new List<string>();
        var combined = document.Contains('/') ? document[..(document.LastIndexOf('/') + 1)] + resource : resource;
        foreach (var part in Uri.UnescapeDataString(combined).Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..") { if (parts.Count == 0) throw new InvalidDataException("EPUB 资源路径越界。"); parts.RemoveAt(parts.Count - 1); }
            else parts.Add(part);
        }
        return string.Join('/', parts) + fragment;
    }
    private static byte[] Read(ZipArchive zip, string name, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var entry = zip.GetEntry(name) ?? throw new InvalidDataException("EPUB 缺少资源：" + name);
        if (entry.Length > limit) throw new ContentReadLimitException("EPUB 单个资源超过当前读取限制。");
        using var stream = entry.Open(); using var result = new MemoryStream();
        var buffer = new byte[32768]; int count;
        while ((count = stream.Read(buffer)) > 0)
        { token.ThrowIfCancellationRequested(); if (result.Length + count > limit) throw new ContentReadLimitException("EPUB 资源超出当前读取限制。"); result.Write(buffer, 0, count); }
        return result.ToArray();
    }
    private static XDocument Xml(ZipArchive zip, string name, CancellationToken token, NativeMetadataScope metadata)
    {
        var entry=zip.GetEntry(name)??throw new InvalidDataException("EPUB 缺少资源："+name);
        if(entry.Length>8L*1024*1024)throw new ContentReadLimitException("EPUB 元数据资源超过当前 8 MiB 读取限制。");
        metadata.Reserve(checked(entry.Length*12+32768));
        return ParseWebXml(Read(zip, name, 8 * 1024 * 1024, token));
    }
    private static IEnumerable<XElement> Nodes(XContainer node, string name) => node.Descendants().Where(e => e.Name.LocalName == name);
    private static string Attr(XElement node, string name) => node.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value ?? "";
    public static Task<EpubDocument> OpenAsync(string path, CancellationToken token) => OpenAsync(path, null, token);

    internal static async Task<EpubDocument> OpenAsync(string path, HashSet<string>? attemptedPackages, CancellationToken token)
    {
        if (!FileFormats.IsKindleBook(path))
            return await ReadPackageAsync(path, null, attemptedPackages, token).ConfigureAwait(false);

        var converted = await KindleBookPackage.ConvertAsync(path, token).ConfigureAwait(false);
        try
        {
            var document = await ReadPackageAsync(path, converted, null, token).ConfigureAwait(false);
            document.convertedPackage = converted;
            return document;
        }
        catch
        {
            converted.Dispose();
            throw;
        }
    }

    private static Task<EpubDocument> ReadPackageAsync(string path, KindleBookPackage? converted, HashSet<string>? attemptedPackages, CancellationToken token) => Task.Run(async () =>
    {
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Document, token).ConfigureAwait(false);
        var observed = converted?.Source ?? SourceVersion.Capture(path);
        using var metadata=new NativeMetadataScope();
        metadata.Reserve(1024*1024);
        using var zip = converted?.Open() ?? OpenSourcePackage(path);
        ValidateContainer(zip, token);
        var container = Xml(zip, "META-INF/container.xml", token, metadata);
        var paths = DeclaredPackagePaths(container);
        return ReadAvailablePackage(paths, attemptedPackages, token,
            package => ReadPackage(path, zip, observed, paths, package, token));
    }, token);

    private static EpubDocument ReadPackage(string path, ZipArchive zip, SourceVersion observed, string[] paths,
        string package, CancellationToken token)
    {
        using var metadata = new NativeMetadataScope();
        var opf = Xml(zip, package, token, metadata);
        var manifest = Nodes(opf, "manifest").Elements().ToDictionary(e => Attr(e, "id"), e => e);
        var nativePackage = ReadNativePackage(zip, opf, manifest.Values, package, token, metadata);
        var spineNode = Nodes(opf, "spine").FirstOrDefault() ?? throw new InvalidDataException("EPUB 没有阅读顺序。");
        var aliases=new Dictionary<string,string>(StringComparer.Ordinal);
        var spine = spineNode.Elements().Where(e => e.Name.LocalName == "itemref")
            .Select(e => ResolveSpineItem(zip,package,manifest,Attr(e,"idref"),aliases))
            .ToArray();
        if (spine.Any(name => zip.GetEntry(name) is null)) throw new InvalidDataException("EPUB 阅读顺序引用的章节缺失。");
        if (spine.Length == 0) throw new InvalidDataException("EPUB 没有正文。");
        ReadResourceFallbacks(zip,package,manifest,aliases);
        var roles = new Dictionary<string,EpubContentRole>(StringComparer.Ordinal);
        foreach (var reference in Nodes(opf,"guide").Elements())
        {
            if (EpubContentRoles.FromType(Attr(reference,"type")) is not { } role) continue;
            var target=LocalTarget(package,Attr(reference,"href"));
            // EPUB 2 guide entries identify the cover/toc document, often via an opening anchor.
            if (target.Length>0) roles[target.Split('#')[0]]=role;
        }
        var chapters = Array.Empty<EpubChapter>();
        var landmarks = Nodes(opf,"guide").Elements().Select(e=>new EpubChapter(
            Attr(e,"title") is {Length:>0} title?title:Attr(e,"type"),LocalTarget(package,Attr(e,"href")),[])).ToArray();
        var pageList = Array.Empty<EpubChapter>();
        var nav = manifest.Values.FirstOrDefault(e => Attr(e, "properties").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Contains("nav"));
        if (nav is not null)
        {
            var navPath = Resolve(package, Attr(nav, "href"));
            roles[navPath]=EpubContentRole.Contents;
            var tree = Xml(zip, navPath, token, metadata);
            foreach(var landmarkNav in Nodes(tree,"nav").Where(e=>Attr(e,"type").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Contains("landmarks")))
                foreach(var link in Nodes(landmarkNav,"a"))
                    if(EpubContentRoles.FromType(Attr(link,"type")) is { } role)
                    {
                        var target=LocalTarget(navPath,Attr(link,"href"));
                        if(target.Length>0)
                        {
                            var hash=target.IndexOf('#');
                            var key=hash<0?target:target[..hash]+"#"+Uri.UnescapeDataString(target[(hash+1)..]);
                            roles[key]=role;
                        }
                    }
            var toc = Nodes(tree, "nav").FirstOrDefault(e => Attr(e, "type").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Contains("toc"));
            EpubChapter[] List(XElement list) => list.Elements().Where(e => e.Name.LocalName == "li").Select(e =>
            {
                var label = e.Elements().FirstOrDefault(n => n.Name.LocalName is "a" or "span");
                var target = label is null || Attr(label, "href").Length == 0 ? "" : LocalTarget(navPath, Attr(label, "href"));
                return new EpubChapter(label?.Value.Trim() ?? "", target, e.Elements().Where(n => n.Name.LocalName == "ol").SelectMany(List).ToArray());
            }).ToArray();
            chapters = toc?.Elements().Where(e => e.Name.LocalName == "ol").SelectMany(List).ToArray() ?? [];
            var navLandmarks=Nodes(tree,"nav").Where(e=>Attr(e,"type").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Contains("landmarks"))
                .SelectMany(n=>n.Elements().Where(e=>e.Name.LocalName=="ol").SelectMany(List)).ToArray();
            if(navLandmarks.Length>0)landmarks=navLandmarks;
            pageList=Nodes(tree,"nav").Where(e=>Attr(e,"type").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Contains("page-list"))
                .SelectMany(n=>Nodes(n,"a")).Select(a=>new EpubChapter(a.Value.Trim(),LocalTarget(navPath,Attr(a,"href")),[],a.Value.Trim())).ToArray();
        }
        if (chapters.Length == 0 || pageList.Length == 0)
        {
            var legacyToc=manifest.GetValueOrDefault(Attr(spineNode,"toc"));
            var ncx = legacyToc is not null&&Attr(legacyToc,"media-type")=="application/x-dtbncx+xml"?legacyToc
                :manifest.Values.FirstOrDefault(e => Attr(e, "media-type") == "application/x-dtbncx+xml");
            if (ncx is not null)
            {
                var ncxPath = Resolve(package, Attr(ncx, "href")); var tree = Xml(zip, ncxPath, token, metadata);
                EpubChapter Point(XElement e) => new(Nodes(e, "navLabel").FirstOrDefault()?.Value.Trim() ?? "",
                    LocalTarget(ncxPath, Attr(e.Elements().FirstOrDefault(n => n.Name.LocalName == "content") ?? new XElement("content"), "src")),
                    e.Elements().Where(n => n.Name.LocalName == "navPoint").Select(Point).ToArray());
                if(chapters.Length==0)chapters = Nodes(tree, "navMap").Elements().Where(e => e.Name.LocalName == "navPoint").Select(Point).ToArray();
                if(pageList.Length==0)pageList=Nodes(tree,"pageTarget").Select(e=>
                {
                    var label=Nodes(e,"navLabel").FirstOrDefault()?.Value.Trim()??Attr(e,"value");
                    var target=LocalTarget(ncxPath,Attr(e.Elements().FirstOrDefault(n=>n.Name.LocalName=="content")??new XElement("content"),"src"));
                    return new EpubChapter(label,target,[],label);
                }).ToArray();
            }
        }
        if (LazyCat.Core.SourceVersion.Capture(path) != observed) throw new ContentSourceChangedException();
        var document=new EpubDocument(path, Nodes(opf, "title").FirstOrDefault()?.Value ?? System.IO.Path.GetFileNameWithoutExtension(path), spine, chapters, roles) { nativePackage = nativePackage,RightToLeft=Attr(spineNode,"page-progression-direction")=="rtl",Presentations=ReadPresentations(opf,spineNode) };
        document.PackagePath=package;document.fallbackTargets=aliases;
        document.IsDefaultPackage = package == paths[0];
        foreach (var alternate in paths)
        {
            token.ThrowIfCancellationRequested();
            if (alternate.Length != 0 && alternate != package) document.alternatePackagePaths.Add(alternate);
        }
        document.Identifier=Nodes(opf,"identifier").FirstOrDefault(e=>Attr(e,"id")==Attr(opf.Root!,"unique-identifier"))?.Value.Trim()??"";
        document.packageSpineStep=(opf.Root!.Elements().TakeWhile(e=>e!=spineNode).Count()+1)*2;
        document.spineIds=spineNode.Elements().Where(e=>e.Name.LocalName=="itemref").Select(e=>Attr(e,"idref")).ToArray();
        document.LinearItems=spineNode.Elements().Where(e=>e.Name.LocalName=="itemref").Select(e=>Attr(e,"linear")!="no").ToArray();
        foreach(var alias in aliases)if(document.spinePositions.TryGetValue(alias.Value,out var index))document.spinePositions.TryAdd(alias.Key,index);
        EpubChapter Adapt(EpubChapter chapter)=>chapter with{Target=document.ResolveReadingTarget(chapter.Target),Children=chapter.Children.Select(Adapt).ToArray()};
        document.Chapters=chapters.Select(Adapt).ToArray();
        document.SetNavigation(landmarks.Select(Adapt).ToArray(),pageList.Select(Adapt).ToArray());
        document.InitializeReadingConstraints();
        LazyCat.Core.ResourceBudget.Shared.Track(document,"epub-web-metadata",checked(nativePackage.Types.Sum(p=>(long)(p.Key.Length+p.Value.Length)*2+256)+spine.Sum(p=>(long)p.Length*2+192)+document.NavigationBytes
            +aliases.Sum(p=>(p.Key.Length+p.Value.Length)*2L+128)+document.alternatePackagePaths.Sum(p=>p.Length*2L+64)+document.spineIds.Sum(id=>id.Length*2L+32)+32768));
        return document;
    }
    private static string LocalTarget(string document, string target)
    { try { return target.Length == 0 ? "" : Resolve(document, target); } catch (InvalidDataException) { return ""; } }
    public static string? CfiFragment(string target)
    {
        var fragment=Uri.UnescapeDataString(target.Contains('#')?target[(target.IndexOf('#')+1)..]:target);
        return fragment.StartsWith("epubcfi(",StringComparison.Ordinal)?fragment:null;
    }
    public int IndexOf(string target) => CfiFragment(target) is { } cfi
        ?ResolveCfi(cfi) is { } point?spinePositions.GetValueOrDefault(point.Chapter,-1):-1
        :spinePositions.GetValueOrDefault(target.Split('#')[0],-1);
}
