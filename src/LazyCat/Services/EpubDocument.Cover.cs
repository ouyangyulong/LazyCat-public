using System.IO.Compression;
using System.Xml.Linq;
using LazyCat.Core;

namespace LazyCat.Services;

public sealed class EpubCover(string name, ResourceLease<byte[]> bytes) : IDisposable
{
    public string Name { get; } = name;
    public byte[] Bytes => bytes.Value;
    public void Dispose() => bytes.Dispose();
}

public sealed partial class EpubDocument
{
    public static Task<EpubCover?> ReadCoverAsync(string path,CancellationToken token) => Task.Run(async () =>
    {
        using var admission=await ArchiveReadGate.EnterAsync(token,foreground:false);
        using var metadata=new NativeMetadataScope();
        var version=SourceVersion.Capture(path);
        using var zip=OpenSourcePackage(path);
        ValidateContainer(zip,token);
        var container=Xml(zip,"META-INF/container.xml",token,metadata);
        return ReadAvailablePackage(DeclaredPackagePaths(container), null, token,
            package => ReadCover(zip, path, version, package, token));
    }, token);

    private static EpubCover? ReadCover(ZipArchive zip, string path, SourceVersion version, string package, CancellationToken token)
    {
        using var metadata = new NativeMetadataScope();
        var opf=Xml(zip,package,token,metadata);
        var manifest = Nodes(opf, "manifest").FirstOrDefault()
            ?? throw new InvalidDataException("EPUB 缺少资源清单。");
        var items = manifest.Elements().ToArray();
        var id=Nodes(opf,"metadata").Elements().FirstOrDefault(e=>e.Name.LocalName=="meta"&&Attr(e,"name")=="cover") is { } meta?Attr(meta,"content"):"";
        var image=items.FirstOrDefault(e=>Attr(e,"properties").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Contains("cover-image"))
            ??items.FirstOrDefault(e=>id.Length>0&&Attr(e,"id")==id);
        var target=image is not null?Resolve(package,Attr(image,"href")):null;
        target??=Nodes(opf,"guide").Elements().Where(e=>Attr(e,"type")=="cover").Select(e=>Resolve(package,Attr(e,"href"))).FirstOrDefault();
        target??=items.Where(e=>Attr(e,"media-type").StartsWith("image/",StringComparison.Ordinal)&&Attr(e,"id").Contains("cover",StringComparison.OrdinalIgnoreCase))
            .Select(e=>Resolve(package,Attr(e,"href"))).FirstOrDefault();
        if(target is null)return null;
        target=target.Split('#')[0];
        if(items.FirstOrDefault(e=>Resolve(package,Attr(e,"href")).Split('#')[0]==target) is { } candidate
            &&Attr(candidate,"media-type") is "application/xhtml+xml" or "text/html")
        {
            var cover=Xml(zip,target,token,metadata);
            var reference=cover.Descendants().FirstOrDefault(e=>e.Name.LocalName is "img" or "image");
            if(reference is null)return null;
            target=Resolve(target,Attr(reference,reference.Name.LocalName=="img"?"src":"href")).Split('#')[0];
        }
        var entry=zip.GetEntry(target)??throw new InvalidDataException("EPUB 声明的封面资源不存在。");
        if(entry.Length>32L*1024*1024)throw new ContentReadLimitException("EPUB 封面资源超过当前 32 MiB 读取限制。");
        var bytes=ResourceLease<byte[]>.Create(()=>Read(zip,target,32*1024*1024,token),_=>{},"epub-cover-input",checked(entry.Length*3+32768));
        try
        {
            token.ThrowIfCancellationRequested();
            if(SourceVersion.Capture(path)!=version)throw new ContentSourceChangedException();
            return new EpubCover(target,bytes);
        }
        catch{bytes.Dispose();throw;}
    }
}
