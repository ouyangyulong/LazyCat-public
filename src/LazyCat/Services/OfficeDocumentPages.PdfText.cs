using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Media.Imaging;
using LazyCat.Core;

namespace LazyCat.Services;

public sealed partial class OfficeDocumentPages
{
    internal PdfWorkerSession CreatePdfTextSession() => worker?.ForkForText()
        ?? throw new InvalidOperationException("PDF 阅读进程尚未就绪。");

    internal async Task<PdfPageText> ReadPageTextAsync(int originalPage, bool recognize, CancellationToken token, PdfWorkerSession? searchWorker = null)
    {
        recognize &= IsPdf;
        if ((searchWorker ?? worker) is { } remote)
        {
            using var permit = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Text, token).ConfigureAwait(false);
            using var reservation = ResourceBudget.Shared.Reserve("pdf-search-page", recognize ? 48L << 20 : 4L << 20);
            var response = await remote.SendAsync(new("text", Page: originalPage, Recognize: recognize), token).ConfigureAwait(false);
            ApplyWorkerState(response.Reply);
            return response.Reply.Text ?? throw new InvalidDataException("PDF 未返回文字数据。");
        }
        if (PageIndexForOriginal(originalPage) is not { } index) return new("", []);
        PdfPageText text;
        lock (nativeGate)
        {
            token.ThrowIfCancellationRequested();
            text = macPdf is { } mac ? mac.ReadText(originalPage, token) : ReadPdfiumText(originalPage, token);
        }
        if (!recognize || !text.NeedsRecognition) return text;
        if (!PageTextRecognition.IsAvailable) return text with { RecognitionUnavailable = true };
        using var bitmap = (WriteableBitmap)await RenderAsync(index, new(2300, 2300), token).ConfigureAwait(false);
        var recognized = PageTextRecognition.Read(bitmap, token);
        if (recognized.RecognitionUnavailable) return text with { RecognitionUnavailable = true };
        return text.ScanImage && !recognized.HasSelectableTextOutside(text) ? text : recognized;
    }

    private PdfPageText ReadPdfiumText(int originalPage, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(document == IntPtr.Zero, this);
        fileReader?.Begin(token);
        if ((Native.FPDF_GetDocPermissions(document) & 16) == 0)
            throw new NotSupportedException("此 PDF 未授权复制文字。");
        var page = Native.FPDF_LoadPage(document, originalPage);
        try
        {
            fileReader?.ThrowIfFailed();
            if (page == IntPtr.Zero) throw new InvalidDataException("无法读取 PDF 文字页。");
            var layer = Native.FPDFText_LoadPage(page);
            if (layer == IntPtr.Zero) throw new InvalidDataException("无法读取 PDF 文字层。");
            try
            {
                var count = Native.FPDFText_CountChars(layer);
                if (count > PdfPageText.MaximumCharacters) throw new NotSupportedException("此 PDF 页文字过多。");
                if (count <= 0) return new("", []);
                var text = new StringBuilder(count);
                var boxes = new byte[checked(count * 16)];
                const int scale = PdfPageText.CoordinateScale;
                for (var i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var code = Native.FPDFText_GetUnicode(layer, i);
                    if (code == 0 || !Rune.TryCreate((int)code, out var glyph)) continue;
                    var start = text.Length;
                    text.Append(glyph.ToString());
                    if (Native.FPDFText_GetCharBox(layer, i, out var left, out var right, out var bottom, out var top) == 0
                        || Native.FPDF_PageToDevice(page, 0, 0, scale, scale, 0, left, bottom, out var x1, out var y1) == 0
                        || Native.FPDF_PageToDevice(page, 0, 0, scale, scale, 0, right, top, out var x2, out var y2) == 0) continue;
                    for (var position = start; position < text.Length; position++)
                        PdfPageText.StoreBox(boxes, position, (double)Math.Min(x1, x2) / scale, (double)Math.Min(y1, y2) / scale,
                            (double)Math.Max(x1, x2) / scale, (double)Math.Max(y1, y2) / scale);
                }
                fileReader?.ThrowIfFailed();
                var value = text.ToString();
                if (!PdfPageText.HasText(value)) return new("", []);
                var result = new PdfPageText(value, boxes[..(value.Length * 8)]);
                // Born-digital labels such as scan identifiers can sit anywhere
                // on a page. They do not make a page-sized scan searchable.
                return IsPdf && result.HasSelectableText && !result.HasSubstantialBodyLayer() && HasScanImage(page, token)
                    ? result with { ScanImage = true } : result;
            }
            finally { Native.FPDFText_ClosePage(layer); }
        }
        finally { if (page != IntPtr.Zero) Native.FPDF_ClosePage(page); }
    }

    private static bool HasScanImage(IntPtr page, CancellationToken token)
    {
        const int imageObject = 3; // FPDF_PAGEOBJ_IMAGE
        const int scale = 1000;
        const int minimumSpan = 650;
        var count = Native.FPDFPage_CountObjects(page);
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            var item = Native.FPDFPage_GetObject(page, index);
            if (item == IntPtr.Zero || Native.FPDFPageObj_GetType(item) != imageObject
                || Native.FPDFPageObj_GetBounds(item, out var left, out var bottom, out var right, out var top) == 0
                || Native.FPDF_PageToDevice(page, 0, 0, scale, scale, 0, left, bottom, out var x1, out var y1) == 0
                || Native.FPDF_PageToDevice(page, 0, 0, scale, scale, 0, right, top, out var x2, out var y2) == 0) continue;
            if (Math.Abs(Math.Clamp(x2, 0, scale) - Math.Clamp(x1, 0, scale)) >= minimumSpan
                && Math.Abs(Math.Clamp(y2, 0, scale) - Math.Clamp(y1, 0, scale)) >= minimumSpan) return true;
        }
        return false;
    }

    private static partial class Native
    {
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern uint FPDF_GetDocPermissions(IntPtr document);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDFPage_CountObjects(IntPtr page);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDFPageObj_GetType(IntPtr item);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDFPageObj_GetBounds(IntPtr item,
            out float left, out float bottom, out float right, out float top);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern void FPDFText_ClosePage(IntPtr textPage);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDFText_CountChars(IntPtr textPage);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDFText_GetCharBox(IntPtr textPage, int index,
            out double left, out double right, out double bottom, out double top);
        [DllImport(Library, CallingConvention = CallingConvention.Winapi)] internal static extern int FPDF_PageToDevice(IntPtr page,
            int startX, int startY, int width, int height, int rotation, double x, double y, out int deviceX, out int deviceY);
    }
}
