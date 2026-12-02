using System.IO.Compression;
using System.Xml;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LazyCat.Core;
using SkiaSharp;
using Svg;
using Svg.Skia;

namespace LazyCat.Services;

internal static partial class VectorThumbnail
{
    private static async Task<Bitmap?> RenderSvgAsync(string path, int side, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        await using var worker = new PdfWorkerSession(path, null, coverOnly: true);
        try
        {
            var result = await worker.SendAsync(new("svg", Path: path, Width: side), deadline.Token, preview: true).ConfigureAwait(false);
            return result.Bitmap;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested) { return null; }
    }

    internal static WriteableBitmap? RenderSvg(string path, int side)
    {
        using var input = BackgroundFileRead.Open(path);
        if (input.Length > TextWindow) return null;
        using var gzip = Path.GetExtension(path).Equals(".svgz", StringComparison.OrdinalIgnoreCase)
            ? new GZipStream(input, CompressionMode.Decompress, leaveOpen: true) : null;
        Stream source = (Stream?)gzip ?? input;
        using var xml = new MemoryStream();
        using var inputBudget = ResourceBudget.Shared.Reserve("vector-preview-input", 2L * TextWindow);
        var buffer = new byte[65536];
        int count;
        while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (xml.Length + count > TextWindow) return null;
            xml.Write(buffer, 0, count);
        }
        xml.Position = 0;
        if (!IsStandaloneSvg(xml)) return null;
        xml.Position = 0;

        SvgDocument.DisableDtdProcessing = true;
        SvgDocument.ResolveExternalXmlEntites = ExternalType.None;
        SvgDocument.ResolveExternalElements = ExternalType.None;
        SvgDocument.ResolveExternalImages = ExternalType.None;
        using var svg = new SKSvg();
        var picture = svg.Load(xml);
        if (picture is null) return null;
        var bounds = picture.CullRect;
        if (!float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height) || bounds.Width <= 0 || bounds.Height <= 0)
            return null;
        var scale = side / Math.Max(bounds.Width, bounds.Height);
        var width = Math.Clamp((int)Math.Round(bounds.Width * scale), 1, side);
        var height = Math.Clamp((int)Math.Round(bounds.Height * scale), 1, side);
        using var rasterBudget = ResourceBudget.Shared.Reserve("vector-preview-pixels", (long)width * height * 8);
        var bitmap = new WriteableBitmap(new(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using var pixels = bitmap.Lock();
            using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), pixels.Address, pixels.RowBytes);
            if (surface is null) throw new InvalidDataException("无法分配 SVG 缩略图。");
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(scale);
            canvas.Translate(-bounds.Left, -bounds.Top);
            canvas.DrawPicture(picture);
            canvas.Flush();
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    private static bool IsStandaloneSvg(Stream xml)
    {
        using var nodes = XmlReader.Create(xml, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, // Legacy Illustrator SVG headers may declare a public DTD.
            XmlResolver = null,
            MaxCharactersInDocument = TextWindow,
            CloseInput = false
        });
        var elements = 0;
        var styleDepth = -1;
        while (nodes.Read())
        {
            if (nodes.NodeType == XmlNodeType.ProcessingInstruction) return false;
            if (styleDepth >= 0 && nodes.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && nodes.Value.Contains('@'))
                return false; // Linked stylesheets and fonts are outside a standalone preview.
            if (nodes.NodeType == XmlNodeType.EndElement && nodes.Depth == styleDepth) styleDepth = -1;
            if (nodes.NodeType != XmlNodeType.Element) continue;
            if (++elements > 20000 || nodes.Depth > 64
                || elements == 1 && (nodes.LocalName != "svg" || nodes.NamespaceURI != "http://www.w3.org/2000/svg")
                || nodes.LocalName is "script" or "foreignObject") return false;
            if (nodes.LocalName == "style" && !nodes.IsEmptyElement) styleDepth = nodes.Depth;
            while (nodes.MoveToNextAttribute())
            {
                if (nodes.LocalName == "href" && !nodes.Value.TrimStart().StartsWith('#')
                    || nodes.LocalName == "base" && nodes.NamespaceURI == "http://www.w3.org/XML/1998/namespace")
                    return false;
            }
            nodes.MoveToElement();
        }
        return elements > 0;
    }

    private static unsafe Bitmap DecodeEpsi(byte[] samples, int width, int height, int pitch, int depth, int side,
        CancellationToken token)
    {
        var target = AnimationPixels.Target(new(width, height), default, side);
        using var budget = ResourceBudget.Shared.Reserve("embedded-preview-pixels", (long)width * height * 4 + (long)target.Width * target.Height * 8);
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var raster = new SKBitmap(info);
        if (raster.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException();
        var max = (1 << depth) - 1;
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = new Span<uint>((void*)(raster.GetPixels() + y * raster.RowBytes), width);
            for (var x = 0; x < width; x++)
            {
                var bit = x * depth;
                var sample = (samples[y * pitch + bit / 8] >> (8 - depth - bit % 8)) & max;
                var gray = (uint)(255 - sample * 255 / max);
                row[x] = 0xff000000 | gray * 0x010101;
            }
        }
        using var resized = target.Width == width && target.Height == height ? null
            : raster.Resize(new SKImageInfo(target.Width, target.Height, info.ColorType, info.AlphaType), SKFilterQuality.High)
                ?? throw new InvalidDataException("无法缩放 EPS 缩略图。");
        var image = resized ?? raster;
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, image.GetPixels(),
            new PixelSize(image.Width, image.Height), new Vector(96, 96), image.RowBytes);
    }
}
