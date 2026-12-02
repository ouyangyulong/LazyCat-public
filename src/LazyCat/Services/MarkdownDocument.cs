using System.Globalization;
using System.Text;
using LazyCat.Core;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using SkiaSharp;

namespace LazyCat.Services;

internal sealed class MarkdownDocument
{
    private const int MaximumSourceBytes = 2 * 1024 * 1024;
    private const int MaximumImageBytes = 8 * 1024 * 1024;
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
    private const int MaximumImages = 512;
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
        .UsePipeTables(new PipeTableOptions { UseGfmRules = true })
        .UseTaskLists()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .UseAutoLinks()
        .Build();

    private readonly Dictionary<string, Asset> images = new(StringComparer.Ordinal);
    private sealed record Asset(string RelativePath, string Type);
    private readonly string directory;
    internal byte[] Html { get; }
    internal SourceVersion Version { get; }
    internal string SourcePath { get; }

    private MarkdownDocument(string path, FileStream file, SourceVersion version, CancellationToken token)
    {
        directory = Path.GetDirectoryName(path)!;
        Version = version;
        SourcePath = path;
        var bytes = new byte[checked((int)version.Length)];
        file.ReadExactly(bytes);
        var (encoding, preamble) = TextDocument.Detect(bytes, "auto");
        token.ThrowIfCancellationRequested();

        var markdown = Markdig.Markdown.Parse(encoding.GetString(bytes, preamble, bytes.Length - preamble), Pipeline);
        var imageUrls = new Dictionary<string, string>(FileOrdering.PathComparer);
        foreach (var link in markdown.Descendants<LinkInline>())
        {
            token.ThrowIfCancellationRequested();
            var url = link.GetDynamicUrl?.Invoke() ?? link.Url;
            link.GetDynamicUrl = null;
            if (link.IsImage)
            {
                link.Url = ImageUrl(url, imageUrls);
                link.GetAttributes().AddProperty("loading", "lazy");
                link.GetAttributes().AddProperty("decoding", "async");
            }
            else if (url?.StartsWith('#') == true || ExternalLink(url) is not null)
                link.Url = url;
            else
                link.Url = "#";
        }

        Html = Encoding.UTF8.GetBytes(PageStart + Markdig.Markdown.ToHtml(markdown, Pipeline) + "</main></body></html>");
        token.ThrowIfCancellationRequested();
        if (SourceVersion.Capture(path) != version) throw new ContentSourceChangedException();
    }

    internal static Task<ResourceLease<MarkdownDocument>> OpenAsync(string path, CancellationToken token) => Task.Run(async () =>
    {
        using var slot = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Text, token).ConfigureAwait(false);
        var version = SourceVersion.Capture(path);
        using var file = File.OpenRead(path);
        if (file.Length > MaximumSourceBytes) throw new ContentReadLimitException("Markdown 文档超过当前 2 MiB 阅读限制。");
        if (!version.Exists || file.Length != version.Length) throw new ContentSourceChangedException();
        return ResourceLease<MarkdownDocument>.Create(() => new(path, file, version, token), _ => { },
            "markdown-document", version.Length * 48L + 65536);
    }, token);

    internal static Uri? ExternalLink(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme is "https" or "http" && uri.Host.Length != 0 ? uri : null;

    private string ImageUrl(string? url, Dictionary<string, string> imageUrls)
    {
        if (string.IsNullOrWhiteSpace(url)) return "missing-image";
        var path = Uri.UnescapeDataString(url);
        if (path.StartsWith('/') || path.IndexOfAny(['\\', ':', '\0', '?', '#']) >= 0) return "missing-image";
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(part => part != "." &&
            (part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(InvalidFileNameChars) >= 0)))
            return "missing-image";
        var key = string.Join('/', parts.Where(part => part != "."));
        var type = Path.GetExtension(key).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => null
        };
        if (type is null) return "missing-image";
        if (imageUrls.TryGetValue(key, out var cached)) return cached;
        if (images.Count >= MaximumImages) return "missing-image";
        var resource = "image/" + images.Count.ToString(CultureInfo.InvariantCulture);
        images.Add(resource, new(key, type));
        imageUrls.Add(key, resource);
        return resource;
    }

    internal async Task WriteImageAsync(Stream output, string resource, CancellationToken token)
    {
        if (!images.TryGetValue(resource, out var asset))
        {
            await ReadingWebServer.WriteHeadersAsync(output, 404, "text/plain", 0, Policy, token);
            return;
        }

        using var slot = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.WebResource, token);
        string path = directory;
        foreach (var part in asset.RelativePath.Split('/'))
        {
            path = Path.Combine(path, part);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Markdown 图片链接超出可读取范围。");
        }
        await ContentFileAvailability.Shared.PrepareAsync(ContentLocation.Local(path), token);

        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, useAsync: true);
        var length = file.Length;
        if (length > MaximumImageBytes)
        {
            await ReadingWebServer.WriteHeadersAsync(output, 413, "text/plain", 0, Policy, token);
            return;
        }
        // The header bounds native decoding before the image reaches the WebView.
        using var budget = ResourceBudget.Shared.Reserve("markdown-image-header", 3 * 65536);
        var header = new byte[Math.Min((int)length, 65536)];
        await file.ReadExactlyAsync(header, token);
        using var data = SKData.CreateCopy(header);
        using var codec = SKCodec.Create(data);
        var actualType = codec?.EncodedFormat switch
        {
            SKEncodedImageFormat.Png => "image/png",
            SKEncodedImageFormat.Jpeg => "image/jpeg",
            SKEncodedImageFormat.Gif => "image/gif",
            SKEncodedImageFormat.Webp => "image/webp",
            _ => null
        };
        if (codec is null || actualType != asset.Type || (long)codec.Info.Width * codec.Info.Height > 16_000_000)
        {
            await ReadingWebServer.WriteHeadersAsync(output, 415, "text/plain", 0, Policy, token);
            return;
        }

        file.Position = 0;
        await ReadingWebServer.WriteHeadersAsync(output, 200, asset.Type, length, Policy, token);
        var left = length;
        while (left > 0)
        {
            var count = (int)Math.Min(left, header.Length);
            await file.ReadExactlyAsync(header.AsMemory(0, count), token);
            await output.WriteAsync(header.AsMemory(0, count), token);
            left -= count;
        }
    }

    internal const string Policy = "default-src 'none'; img-src 'self'; style-src 'unsafe-inline'; script-src 'none'; connect-src 'none'; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";

    private const string PageStart = """
        <!doctype html><html lang="zh"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <style>
        :root{color-scheme:light;--paper:#fff;--ink:#24272c;--muted:#535d68;--line:#d0d7de;--subtle:#f4f6f8;--link:#145db4}
        :root[data-dark]{color-scheme:dark;--paper:#22242a;--ink:#e9edf1;--muted:#bbc4cf;--line:#515964;--subtle:#30343c;--link:#9cc5ff}
        html,body{margin:0;background:var(--paper);color:var(--ink)}
        html{scrollbar-width:none}html::-webkit-scrollbar{display:none}
        body{font:16px/1.65 system-ui,sans-serif;overflow-wrap:anywhere}
        main{box-sizing:border-box;max-width:62rem;margin:auto;padding:2.5rem clamp(1.25rem,5vw,3.5rem) 4rem}
        h1,h2,h3,h4,h5,h6{line-height:1.27;margin:1.55em 0 .55em;scroll-margin-top:1.25rem}
        main>:first-child{margin-top:0}
        h1{font-size:2em}h2{font-size:1.55em}h3{font-size:1.25em}h4{font-size:1.1em}h5{font-size:1em}h6{font-size:.95em;color:var(--muted)}
        h1,h2{padding-bottom:.3em;border-bottom:1px solid var(--line)}
        p,ul,ol,pre,blockquote,table{margin:0 0 1rem}
        li>p:last-child,li>ul:last-child,li>ol:last-child{margin-bottom:0}
        a{color:var(--link)}hr{border:0;border-top:1px solid var(--line)}
        blockquote{border-left:.25rem solid var(--line);padding:0 1rem;color:var(--muted)}
        img{max-width:100%;height:auto}
        code,pre{font-family:ui-monospace,Consolas,monospace;font-size:.9em}
        code{background:var(--subtle);padding:.12em .3em;border-radius:.2em}
        pre{background:var(--subtle);padding:.9rem 1rem;border-radius:.4rem;overflow:auto}
        pre code{font-size:inherit;padding:0}
        table{border-collapse:collapse;white-space:normal}
        th,td{min-width:4rem;padding:.4rem .75rem;border:1px solid var(--line);overflow-wrap:normal}
        th,tr:nth-child(even){background:var(--subtle)}
        .table-scroll{max-width:100%;overflow:auto}
        </style></head><body><main>
        """;
}
