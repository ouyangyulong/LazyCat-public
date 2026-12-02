using System.Text;
using System.Xml.Linq;
using LazyCat.Core;

namespace LazyCat.Services;

// Per-book loopback origin; never exposes a filesystem directory or accepts writes.
public sealed class EpubResourceServer : IDisposable
{
    private readonly EpubDocument book;
    private readonly bool textMeasurement;
    private readonly ReadingWebServer server;
    private readonly bool ownsComicPrefetch;
    internal EpubComicPrefetch ComicPrefetch { get; }
    private long comicPrefetchHits;
    internal long ComicPrefetchHits => Interlocked.Read(ref comicPrefetchHits);
    public Uri Origin => server.Origin;
    private readonly string scrollPath = Guid.NewGuid().ToString("N");
    internal Uri ScrollDocument => Url(scrollPath);
    private static readonly string ScrollMarkup = $$"""
        <!doctype html><html lang="zh"><head><meta charset="utf-8"><style>
        html,body{height:100%;margin:0;overflow:hidden}
        main{height:100%;overflow-x:hidden;overflow-y:auto;overflow-anchor:none;overscroll-behavior:none;scroll-behavior:auto}
        section{position:relative;background:white;background-clip:padding-box;border-bottom:{{ReadingScrollWindow.PaperGap}}px solid transparent;box-shadow:inset 0 -1px #7775}
        iframe{display:block;width:100%;height:100%;border:0}
        </style></head><body><main id="reader-scroll"></main></body></html>
        """;
    public const string Policy = "default-src 'none'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; font-src 'self' data:; script-src 'none'; connect-src 'none'; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";
    public EpubResourceServer(EpubDocument book, ContentWorkPriority priority = ContentWorkPriority.Reading, bool textMeasurement = false)
        : this(book,priority,textMeasurement,null) { }

    internal EpubResourceServer(EpubDocument book, ContentWorkPriority priority, EpubComicPrefetch sharedAssets)
        : this(book,priority,false,sharedAssets) { }

    private EpubResourceServer(EpubDocument book, ContentWorkPriority priority, bool textMeasurement, EpubComicPrefetch? sharedAssets)
    {
        this.book = book;
        this.textMeasurement = textMeasurement;
        ownsComicPrefetch = sharedAssets is null;
        ComicPrefetch = sharedAssets ?? new(book);
        server = new ReadingWebServer(RespondAsync, priority);
    }
    public static string Normalize(string path)
    {
        if(path.Contains('\\') || path.Contains('\0') || path.StartsWith('/') || path.Contains(':'))throw new InvalidDataException("EPUB 路径越界。");
        var parts=new List<string>();
        foreach(var part in path.Split('/'))
        {
            if(part is "" or ".")continue;
            if(part=="..") { if(parts.Count==0)throw new InvalidDataException("EPUB 路径越界。");parts.RemoveAt(parts.Count-1); }
            else parts.Add(part);
        }
        return string.Join('/',parts);
    }
    public Uri Url(string path) => new(Origin, string.Join('/', path.Split('#')[0].Split('/').Select(Uri.EscapeDataString)) + (path.Contains('#') ? "#" + path.Split('#', 2)[1] : ""));
    public string? BookPath(Uri? uri)
    {
        if (uri is null || !Origin.IsBaseOf(uri)) return null;
        return Normalize(Uri.UnescapeDataString(uri.AbsolutePath[Origin.AbsolutePath.Length..]));
    }
    private async Task RespondAsync(Uri origin, Stream stream, string? target, CancellationToken token)
    {
        var status = 403;
        string? type = null;
        var policy = textMeasurement
            ? Policy.Replace("img-src 'self' data:", "img-src 'none'", StringComparison.Ordinal)
            : Policy;
        byte[] bytes = [];
        ResourceLease<byte[]>? inputLease = null;
        EpubComicPrefetch.BorrowedAsset? prefetched = null;
        ResourceBudget.Reservation? transformBudget = null;
        try
        {
        if (target is not null)
        {
            try
            {
                var path = BookPath(new Uri(origin, target));
                if (path == scrollPath)
                {
                    // Only the app-generated document can embed the book's sanitized resources.
                    policy = Policy.Replace("frame-src 'none'", "frame-src 'self'", StringComparison.Ordinal);
                    bytes = Encoding.UTF8.GetBytes(ScrollMarkup);
                    type = "text/html; charset=utf-8";
                    status = 200;
                }
                else if (path is not null)
                {
                    var fallback=book.ResolveReadingTarget(path);
                    if(fallback!=path)
                    {
                        // Redirect keeps relative URLs inside a fallback SVG/XHTML based on its real resource path.
                        var redirect=Encoding.ASCII.GetBytes($"HTTP/1.1 302 Found\r\nLocation: {Url(fallback).AbsoluteUri}\r\nContent-Length: 0\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
                        await stream.WriteAsync(redirect,token);return;
                    }
                    type = ResourceTypeFor(book,path);
                    if (type is not null && !type.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '+' or '-')) type = null;
                    if (type == "text/html") type = "application/xhtml+xml";
                    if (type is not null && !(type.StartsWith("image/", StringComparison.Ordinal) || type.StartsWith("font/", StringComparison.Ordinal) || type is "text/css" or "application/xhtml+xml" or "application/vnd.ms-opentype" or "application/font-sfnt" or "application/font-woff")) type = null;
                    if (type is null) status = 415;
                    else
                    {
                        prefetched = ComicPrefetch.Borrow(path);
                        if(prefetched is null)inputLease = await book.ReadWebResourceAsync(path, token);
                        else Interlocked.Increment(ref comicPrefetchHits);
                        bytes = prefetched?.Bytes ?? inputLease!.Value;
                        transformBudget = type is "application/xhtml+xml" or "image/svg+xml" ? ResourceBudget.Shared.Reserve("epub-web-markup", checked((long)bytes.Length * 24 + 32768)) : null;
                        if (type is "application/xhtml+xml" or "image/svg+xml") bytes = await book.PrepareWebMarkupAsync(bytes,path,token);
                        status = 200;
                    }
                }
            }
            catch (ContentReadLimitException) { status = 413; }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Xml.XmlException or UriFormatException or ObjectDisposedException) { status = 404; }
        }
        if (status != 200) { type = "text/plain; charset=utf-8"; bytes = Encoding.UTF8.GetBytes("无法读取 EPUB 资源。"); }
        // The origin is unique to this immutable source-version session. Never cache error pages.
        var cache=status==200?"private, max-age=3600, immutable":"no-store";
        await ReadingWebServer.WriteHeadersAsync(stream, status, type!, bytes.Length, policy, token, cache);
        await stream.WriteAsync(bytes, token);
        }
        finally { inputLease?.Dispose(); prefetched?.Dispose(); transformBudget?.Dispose(); }
    }
    public static byte[] Sanitize(byte[] bytes, EpubContentRole role = EpubContentRole.Body,EpubLayout layout=EpubLayout.Reflowable,Func<string,(int Width,int Height)?>? geometry=null,bool cloakSvg=false)
    {
        var document = EpubDocument.ParseWebXml(bytes,recoverDisplay:true);
        EpubCfi.Annotate(document);
        if(document.Root is {Name.LocalName:"html"} html && html.Name.NamespaceName.Length==0)
            foreach(var node in html.DescendantsAndSelf().Where(e=>e.Name.NamespaceName.Length==0))node.Name=XName.Get(node.Name.LocalName,"http://www.w3.org/1999/xhtml");
        foreach (var element in document.Descendants().ToArray())
        {
            var name = element.Name.LocalName.ToLowerInvariant();
            if(name=="img")
            {
                element.SetAttributeValue("loading",layout==EpubLayout.PrePaginated?"eager":"lazy");element.SetAttributeValue("decoding","async");
                if(geometry?.Invoke((string?)element.Attribute("src")??"") is { } size)
                {
                    element.SetAttributeValue("data-lazycat-intrinsic-width",size.Width);
                    element.SetAttributeValue("data-lazycat-intrinsic-height",size.Height);
                }
            }
            if (name is "script" or "iframe" or "object" or "embed" or "base" or "form" || name == "meta" && element.Attributes().Any(a => a.Name.LocalName.Equals("http-equiv", StringComparison.OrdinalIgnoreCase))) { element.Remove(); continue; }
            foreach (var a in element.Attributes().Where(a => a.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase) || a.Name.LocalName.Equals("srcdoc", StringComparison.OrdinalIgnoreCase)).ToArray()) a.Remove();
        }
        document.Root?.SetAttributeValue("data-lazycat-rendered","ready");
        if(document.Root is { } root&&(root.Name.LocalName!="svg"||cloakSvg))
        {
            root.Attribute("data-lazycat-visible")?.Remove();
            // Keep unpaginated chapters and invisible counting engines off screen.
            // Visibility does not change layout measurements or font loading.
            var cloak=new XElement(root.Name.Namespace+"style",new XAttribute("id","lazycat-reader-cloak"),
                ":root:not([data-lazycat-visible]){opacity:0!important}");
            (root.Elements().FirstOrDefault(e=>e.Name.LocalName=="head")??root).AddFirst(cloak);
        }
        document.Root?.SetAttributeValue("data-lazycat-layout",layout==EpubLayout.PrePaginated?"fixed":"reflowable");
        var body = document.Descendants().FirstOrDefault(e=>e.Name.LocalName=="body") ?? document.Root;
        if(body is not null)
        {
            var declared=EpubContentRoles.Element(body)??EpubContentRoles.Element(document.Root!)??role;
            body.SetAttributeValue("data-lazycat-role",declared.ToString().ToLowerInvariant());
            foreach(var element in body.Descendants().ToArray())
                if(EpubContentRoles.Element(element) is { } childRole)element.SetAttributeValue("data-lazycat-role",childRole.ToString().ToLowerInvariant());
        }
        return Encoding.UTF8.GetBytes(document.ToString(SaveOptions.DisableFormatting));
    }
    private static string? ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".xhtml" or ".html" or ".htm" => "application/xhtml+xml", ".svg" => "image/svg+xml", ".css" => "text/css",
        ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".gif" => "image/gif", ".webp" => "image/webp",
        ".ttf" => "font/ttf", ".otf" => "font/otf", ".woff" => "font/woff", ".woff2" => "font/woff2", _ => null
    };
    internal static string? ResourceTypeFor(EpubDocument book,string path) => book.ResourceType(path) ?? ContentType(path);
    public void Dispose() { server.Dispose(); if (ownsComicPrefetch) ComicPrefetch.Dispose(); }
}
