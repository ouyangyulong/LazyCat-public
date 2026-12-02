using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using LazyCat.Core;

namespace LazyCat.Services;

public sealed partial class EpubDocument
{
    private sealed class NativeMetadataScope : IDisposable
    {
        private readonly List<IDisposable> reservations=[];
        public void Reserve(long bytes)=>reservations.Add(ResourceBudget.Shared.Reserve("epub-web-package-parse",bytes));
        public void Dispose(){foreach(var reservation in reservations)reservation.Dispose();}
    }
    private sealed record NativePackage(Dictionary<string,string> Types, Dictionary<string,byte[]> Fonts);
    private NativePackage nativePackage = new(new(StringComparer.Ordinal),new(StringComparer.Ordinal));
    internal EpubContentRole ResourceRole(string path)=>publicationRoles.GetValueOrDefault(path,EpubContentRoles.Label(System.IO.Path.GetFileNameWithoutExtension(path))??EpubContentRole.Body);
    public string? ResourceType(string path) => nativePackage.Types.GetValueOrDefault(path) is {Length:>0} value ? value : null;
    private static void ValidateContainer(ZipArchive zip, CancellationToken token)
    {
        if(zip.Entries.Count>10000) throw new InvalidDataException("EPUB 条目数超过 10000。");
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            if(entry.FullName.EndsWith('/'))continue;
            if(EpubResourceServer.Normalize(entry.FullName)!=entry.FullName || !names.Add(entry.FullName))throw new InvalidDataException("EPUB 资源路径无效或重复。");
            // Validate the container without treating all unread resources as resident memory.
            // Per-resource limits are enforced when a resource is actually requested.
        }
        if(zip.GetEntry("META-INF/license.lcpl") is not null)throw new NotSupportedException("此 EPUB 使用 DRM 许可证，当前仅支持无 DRM EPUB。");
    }
    private static NativePackage ReadNativePackage(ZipArchive zip,XDocument opf,IEnumerable<XElement> manifest,string package,CancellationToken token,NativeMetadataScope metadata)
    {
        var types=manifest.GroupBy(item=>Resolve(package,Attr(item,"href")),StringComparer.Ordinal)
            .ToDictionary(group=>group.Key,group=>group.Select(item=>Attr(item,"media-type")).Distinct(StringComparer.Ordinal).ToArray() is [var type]
                ? type : throw new InvalidDataException("EPUB 同一资源声明了冲突的媒体类型。"),StringComparer.Ordinal);
        var fonts=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        if(zip.GetEntry("META-INF/encryption.xml") is not null)
        {
            var identifier=Nodes(opf,"identifier").FirstOrDefault(e=>Attr(e,"id")==Attr(opf.Root!,"unique-identifier"))?.Value;
            foreach(var data in Nodes(Xml(zip,"META-INF/encryption.xml",token,metadata),"EncryptedData"))
            {
                var algorithm=Attr(Nodes(data,"EncryptionMethod").FirstOrDefault()??new XElement("none"),"Algorithm");
                var name=EpubResourceServer.Normalize(Uri.UnescapeDataString(Attr(Nodes(data,"CipherReference").FirstOrDefault()??new XElement("none"),"URI")));
                // Encryption for an unselected rendition is not a capability of this manifest.
                if(!types.ContainsKey(name))continue;
                var type=types.GetValueOrDefault(name)??"";
                if(algorithm!="http://www.idpf.org/2008/embedding" || !(type.Contains("font",StringComparison.OrdinalIgnoreCase)||type=="application/vnd.ms-opentype"))
                    throw new NotSupportedException(algorithm=="http://ns.adobe.com/pdf/enc#RC"?"此 EPUB 字体混淆方式暂不支持。":"此 EPUB 含 DRM 或未知加密资源，当前仅支持无 DRM EPUB。");
                if(string.IsNullOrWhiteSpace(identifier))throw new InvalidDataException("字体混淆缺少书籍标识。");
                fonts[name]=SHA1.HashData(Encoding.UTF8.GetBytes(string.Concat(identifier.Where(c=>c is not (' ' or '\r' or '\n' or '\t')))));
            }
        }
        return new(types,fonts);
    }
    public async Task<ResourceLease<byte[]>> ReadWebResourceAsync(string resource,CancellationToken token)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        using var slot=await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.WebResource,token).ConfigureAwait(false);
        var queued=watch.ElapsedMilliseconds;
        return await Task.Run(()=>
        {
            token.ThrowIfCancellationRequested();
            var expected=new SourceVersion(true,SourceLength,SourceModifiedUtc);
            if(SourceVersion.Capture(Path)!=expected)throw new IOException("EPUB 来源已变化，请刷新后重开。");
            using var zip = OpenResourcePackage();
            var opened=watch.ElapsedMilliseconds;
            var entry=zip.GetEntry(resource)??throw new FileNotFoundException("EPUB 资源不存在。",resource);
            if(entry.Length>32L*1024*1024)throw new ContentReadLimitException("EPUB 单个资源超过当前 32 MiB 读取限制。");
            var lease=ResourceLease<byte[]>.Create(()=>Read(zip,resource,32*1024*1024,token),_=>{},"epub-web-input",checked(entry.Length*3+32768));
            try
            {
                if(nativePackage.Fonts.TryGetValue(resource,out var key))
                    for(var i=0;i<Math.Min(1040,lease.Value.Length);i++)lease.Value[i]^=key[i%key.Length];
                token.ThrowIfCancellationRequested();
                if(SourceVersion.Capture(Path)!=expected)throw new IOException("EPUB 来源已变化，请刷新后重开。");
                if(watch.ElapsedMilliseconds>100)System.Diagnostics.Trace.WriteLine($"EPUB read queue={queued} open={opened-queued} total={watch.ElapsedMilliseconds}ms bytes={lease.Value.Length}");
                return lease;
            }
            catch { lease.Dispose();throw; }
        },token).ConfigureAwait(false);
    }
    internal static XDocument ParseWebXml(byte[] bytes,bool recoverDisplay=false)
    {
        using var stream=new MemoryStream(bytes);
        using var reader=new StreamReader(stream,Encoding.UTF8,true);
        var text=Regex.Replace(reader.ReadToEnd(),@"<!\[CDATA\[[\s\S]*?\]\]>|<!--[\s\S]*?-->|&[A-Za-z][A-Za-z0-9]+;|&(?!\#(?:[0-9]+|x[0-9a-fA-F]+);)",match=>
        {
            if(!match.Value.StartsWith('&'))return match.Value;
            if(match.Value=="&")return "&amp;";
            if(match.Value is "&amp;" or "&lt;" or "&gt;" or "&quot;" or "&apos;")return match.Value;
            var decoded=System.Net.WebUtility.HtmlDecode(match.Value);
            return decoded==match.Value?match.Value:string.Concat(decoded.EnumerateRunes().Select(r=>"&#"+r.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)+";"));
        },RegexOptions.None,TimeSpan.FromMilliseconds(250));
        using var input=new StringReader(text);
        using var xml=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=32*1024*1024});
        try{return XDocument.Load(xml,LoadOptions.PreserveWhitespace);}
        catch(XmlException)when(recoverDisplay){return ReadingMarkupRecovery.Recover(text);}
    }
}
