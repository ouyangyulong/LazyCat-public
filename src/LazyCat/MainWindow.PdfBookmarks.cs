using Avalonia.Automation;
using Avalonia.Controls;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private readonly PdfBookmarksStore pdfBookmarks;
    private readonly ReadingBookmarksPanel<PdfBookmark> pdfBookmarksPanel = new();
    private readonly LatestOperationScope pdfBookmarkOperations = new();
    private OfficeDocumentPages? pdfBookmarksDocument;
    private SourceVersion pdfBookmarkSource;
    private bool pdfBookmarksLoaded, pdfBookmarksBusy;
    private bool IsPdf => ImageViewer.IsVisible && officePages is { IsPdf: true };

    private void InitializePdfBookmarks()
    {
        pdfBookmarksPanel.PageNumber = b => PdfBookmarkPage(b) is { } page ? page + 1 : null;
        pdfBookmarksPanel.PageUnavailable = b => PdfBookmarkPage(b) is null;
        pdfBookmarksPanel.CanDeleteWithKey = b => CanDeleteBookmarkWithKey(pdfBookmarksPanel.Items, b, pdfBookmarksPanel.PageNumber);
        pdfBookmarksPanel.Notice += message => StatusText.Text = message;
        pdfBookmarksPanel.JumpRequested += b => _ = RunReaderCommandAsync(() => RunPdfBookmarkAsync(token =>
        {
            if (!EnsurePdfBookmarkSource()) return Task.CompletedTask;
            if (PdfBookmarkPage(b) is not { } page)
            { pdfBookmarksPanel.SetNotice("PDF 已改变或书签页不可用，原记录已保留。"); return Task.CompletedTask; }
            GoToReadingPage(page);
            return Task.CompletedTask;
        }));
        pdfBookmarksPanel.RenameRequested += (b, name) => _ = RunPdfBookmarkAsync(async token =>
        {
            await pdfBookmarks.RenameAsync(pdfBookmarksDocument!.SourcePath, b.Id, name, token);
            await ReadPdfBookmarksAsync(token, b.Id);
        });
        pdfBookmarksPanel.DeleteRequested += b => _ = RunPdfBookmarkAsync(async token =>
        {
            await pdfBookmarks.DeleteAsync(pdfBookmarksDocument!.SourcePath, b.Id, token);
            await ReadPdfBookmarksAsync(token);
        });
        Closed += (_, _) => ClearPdfBookmarks();
    }

    private int? PdfBookmarkPage(PdfBookmark bookmark) => pdfBookmarksDocument is { } doc
        && bookmark.Anchor.Source == pdfBookmarkSource ? doc.PageIndexForOriginal(bookmark.Anchor.PageIndex) : null;

    private bool EnsurePdfBookmarkSource()
    {
        if (pdfBookmarksDocument is { } doc && pdfBookmarkSource.Exists && SourceVersion.Capture(doc.SourcePath) == pdfBookmarkSource) return true;
        pdfBookmarksPanel.SetNotice("PDF 文件已改变或无法访问，请重新打开；原书签已保留。");
        return false;
    }

    private IEnumerable<PdfBookmark> VisiblePdfBookmarks() => pdfBookmarksPanel.Items.Where(b =>
        PdfBookmarkPage(b) is { } page && page >= reading.SpreadStart && page <= reading.SpreadEnd);

    private void ClearPdfBookmarks()
    {
        pdfBookmarkOperations.Cancel(); pdfBookmarksDocument = null;
        pdfBookmarksLoaded = pdfBookmarksBusy = false;
        pdfBookmarksPanel.SetBusy(false); pdfBookmarksPanel.Clear();
    }

    private void UpdatePdfBookmarks()
    {
        var doc = IsPdf && !fileOperationBusy ? officePages : null;
        if (!ReferenceEquals(doc, pdfBookmarksDocument))
        {
            ClearPdfBookmarks(); pdfBookmarksDocument = doc;
            if (doc is not null) _ = LoadPdfBookmarksAsync();
        }
        if (!IsPdf) return;
        DocumentBookmarksPanel.Child = pdfBookmarksPanel;
        TextBookmarkButton.IsVisible = true;
        TextBookmarkButton.IsEnabled = doc is not null && pdfBookmarksLoaded && !pdfBookmarksBusy && reading.Pages.Count > 0;
        var visible = VisiblePdfBookmarks().Take(2).Count();
        TextBookmarkGlyph.Classes.Set("bookmarked", visible > 0);
        AutomationProperties.SetName(TextBookmarkButton, visible > 1 ? "在书签列表中删除指定书签" : visible == 1 ? "取消书签" : "添加书签");
        pdfBookmarksPanel.RefreshPageNumbers();
    }

    private Task LoadPdfBookmarksAsync() => RunPdfBookmarkAsync(token => ReadPdfBookmarksAsync(token), requireNavigation: false);

    private async Task ReadPdfBookmarksAsync(CancellationToken token, Guid? selected = null)
    {
        var doc = pdfBookmarksDocument!;
        var items = await pdfBookmarks.ReadAsync(doc.SourcePath, token);
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(doc, pdfBookmarksDocument)) return;
        pdfBookmarksPanel.SetItems(items, selected); pdfBookmarksLoaded = true;
    }

    private async Task TogglePdfBookmarkAsync()
    {
        if (!ReaderInteraction.CanNavigate || pdfBookmarksBusy || !pdfBookmarksLoaded || pdfBookmarksDocument is not { } doc || !EnsurePdfBookmarkSource()) return;
        var visible = VisiblePdfBookmarks().Take(2).ToArray();
        if (visible.Length > 1)
        { pdfBookmarksPanel.SetNotice("当前显示范围有多个书签，请在列表中右键删除指定书签。"); return; }
        var page = doc.OriginalPageIndex(reading.Index);
        await RunPdfBookmarkAsync(async token =>
        {
            if (visible.Length == 1)
            { await pdfBookmarks.DeleteAsync(doc.SourcePath, visible[0].Id, token); await ReadPdfBookmarksAsync(token); }
            else
            {
                var added = await pdfBookmarks.AddAsync(doc.SourcePath, new(page, pdfBookmarkSource, doc.OriginalPageCount), token);
                await ReadPdfBookmarksAsync(token, added.Bookmark.Id);
            }
        });
    }

    private async Task RunPdfBookmarkAsync(Func<CancellationToken, Task> work, bool requireNavigation = true)
    {
        if (pdfBookmarksBusy || pdfBookmarksDocument is not { } doc || requireNavigation && !ReaderInteraction.CanNavigate) return;
        var operation = pdfBookmarkOperations.Begin(officeCancellation?.Token ?? windowCancellation.Token);
        pdfBookmarksBusy = true; pdfBookmarksPanel.SetBusy(true); TextBookmarkButton.IsEnabled = false;
        try { await work(operation.Token); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (pdfBookmarkOperations.CanPublish(operation)) pdfBookmarksPanel.SetNotice("书签操作未完成，原记录已保留：" + error.Message);
        }
        finally
        {
            if (pdfBookmarkOperations.IsCurrent(operation) && ReferenceEquals(doc, pdfBookmarksDocument))
            { pdfBookmarksBusy = false; pdfBookmarksPanel.SetBusy(false); UpdatePdfBookmarks(); }
            pdfBookmarkOperations.Complete(operation);
        }
    }
}
