using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private OfficeDocumentPages? officePages;
    private ContentLocation? officeOriginal;
    private CancellationTokenSource? officeCancellation;
    private readonly ReadingLoadState documentLoading=new();
    private sealed record TextSessionPosition(long ByteOffset);
    private sealed record PdfSessionPosition(int OriginalPage);
    private readonly ReadingPositionHistory<TextSessionPosition> textSessionPositions = new(32, FileOrdering.PathComparer);
    private readonly ReadingPositionHistory<PdfSessionPosition> pdfSessionPositions = new(32, FileOrdering.PathComparer);
    private bool IsSpreadsheet => SpreadsheetView.IsVisible;
    private bool IsEpub => EpubView.IsVisible;
    private bool IsText => TextView.IsVisible;
    private bool IsMarkdown => MarkdownView.IsVisible;

    private void CloseOffice()
    {
        ClosePageTextSelection();
        pageTextWindow = [];
        readerFocusWork.Cancel();
        RememberDocumentPosition();
        ClosePageStrip();
        documentLoading.Cancel();
        FloatingNotice.Dismiss(ReaderArea);
        CancelReadingPan();
        ClearTextBookmarks();
        ClearPdfBookmarks();
        sidebarSettingsWindow?.Close();
        ClearDocumentContents();
        if (officeCancellation is null && officePages is null && officeOriginal is null && !IsSpreadsheet && !IsText && !IsMarkdown) return;
        officeCancellation?.Cancel(); officeCancellation?.Dispose(); officeCancellation = null;
        officeOriginal = null;
        SheetSession.Close(); TextSession.Close(); EpubSession.Close(); MarkdownSession.Close(); PageSpread.IsVisible = true;
        pageCache?.Clear();
        officePages?.Dispose(); officePages = null;
        reading.MixedPages = true;
    }

    private void RememberDocumentPosition()
    {
        if (officeOriginal is not { IsLocal: true } source) return;
        if (IsText && TextView.Document is { } text && TextView.Surface.HasReadablePage)
            textSessionPositions.Remember(source.FilePath, text.Version, new(TextView.Surface.Position));
        else if (IsPdf && officePages is { } pages && (displayedPageNumbers?.Index ?? reading.Current?.Location.DocumentPageIndex) is { } page
            && page >= 0 && page < pages.Sizes.Count)
            pdfSessionPositions.Remember(source.FilePath, pdfBookmarkSource, new(pages.OriginalPageIndex(page)));
        else if (IsEpub) RememberEpubPosition();
    }

    private async Task OpenOffice(ContentLocation location)
    {
        if(!CanLeaveReader)return;
        // Archive members retain their existing placeholder/extraction behavior for this first stage.
        if (!location.IsLocal) return;
        ShowFolderView();
        // Commit the loading view before any await: never expose the containing
        // folder or start its covers while the explicitly chosen document opens.
        reading.Clear();
        FileList.IsVisible = false; WelcomePanel.IsVisible = false;
        ImageViewer.IsVisible = true; PageSpread.IsVisible = false;
        thumbnailLoader.Clear();
        ReadingLoadingIndicator.IsVisible = true;
        ReadingLoadingText.Text = "正在打开文档…";
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(windowCancellation.Token);
        officeCancellation = cancellation;
        var token = cancellation.Token; var request = directoryRequest;
        StatusText.Text = !FileFormats.IsOfficeReadable(location.FilePath)
            ? $"正在读取 {Path.GetExtension(location.FilePath)[1..].ToUpperInvariant()}…" : "正在读取 Office 文档…";
        var operation=documentLoading.Begin(token,()=>request==directoryRequest&&ReferenceEquals(officeCancellation,cancellation),StatusText.Text??"");
        try
        {
            // Give the already committed loading view and pending input a turn
            // before starting native document/view initialization on the UI thread.
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background, token);
            token.ThrowIfCancellationRequested();
            if (request != directoryRequest || !ReferenceEquals(officeCancellation, cancellation)) return;
            await ContentFileAvailability.Shared.PrepareAsync(location, token);
            var extension = Path.GetExtension(location.FilePath).ToLowerInvariant();
            if (FileFormats.IsWebBook(location.FilePath))
            {
                await OpenEpubAsync(location, request, token);
            }
            else if (FileFormats.IsMarkdown(location.FilePath))
            {
                await OpenMarkdownAsync(location, request, token);
            }
            else if (extension == ".txt")
            {
                var document = await TextDocument.OpenAsync(location.FilePath, textEncodingSettings.Load(), token);
                if (token.IsCancellationRequested || request != directoryRequest) { document.Dispose(); return; }
                officeOriginal = location;
                var item = currentEntries.FirstOrDefault(entry => entry.Location.Matches(location))?.Item
                    ?? new ContentItem(location, Path.GetFileName(location.FilePath), false, null);
                reading.Open(currentDirectory ?? location, [item], location, includeUnsupported: true);
                FileList.IsVisible = false; ImageViewer.IsVisible = true; PageSpread.IsVisible = false;
                WelcomePanel.IsVisible = false; TextView.IsVisible = true; thumbnailLoader.Clear();
                await ApplyTextPageSettingsAsync();
                textSessionPositions.TryRestore(location.FilePath, document.Version, out var savedText);
                var position = savedText?.ByteOffset ?? document.PreambleBytes;
                await TextView.OpenAtSourceAsync(document, reading.DoublePage, position, token);
                if (token.IsCancellationRequested || request != directoryRequest) return;
                if (TextView.Surface.ReadError is { } readError) throw new IOException(readError);
                ReadingLoadingIndicator.IsVisible = false;
                _ = PropertiesPanel.SelectAsync(item, reading: true);
                UpdateMenuState(); TextView.Surface.Focus();
            }
            else if (extension is ".xlsx" or ".csv")
            {
                var workbook = await Task.Run(() => SpreadsheetDocument.Read(location.FilePath, token), token);
                token.ThrowIfCancellationRequested();
                if (request != directoryRequest) return;
                officeOriginal = location;
                var item = currentEntries.FirstOrDefault(entry => entry.Location.Matches(location))?.Item
                    ?? new ContentItem(location, Path.GetFileName(location.FilePath), false, null);
                reading.Open(currentDirectory ?? location, [item], location, includeUnsupported: true);
                FileList.IsVisible = false; ImageViewer.IsVisible = true; PageSpread.IsVisible = false;
                WelcomePanel.IsVisible = false; SpreadsheetView.Open(workbook); SpreadsheetView.IsVisible = true;
                ReadingLoadingIndicator.IsVisible = false;
                thumbnailLoader.Clear();
                _ = PropertiesPanel.SelectAsync(item, reading: true);
                StatusText.Text = "只读表格 · 无法完整显示或无可用结果时显示 XXXX";
                UpdateMenuState(); SpreadsheetView.Surface.Focus();
            }
            else
            {
                var pdfSource = extension == ".pdf" ? SourceVersion.Capture(location.FilePath) : default;
                var pages = extension == ".pdf" ? await OpenPdfWithPasswordAsync(location, token)
                    : await OfficeDocumentPages.OpenAsync(location.FilePath, token);
                if (pages is null)
                {
                    if (!token.IsCancellationRequested && request == directoryRequest)
                    { ShowFolderView(); StatusText.Text = "已取消读取 PDF。"; }
                    return;
                }
                if (token.IsCancellationRequested || request != directoryRequest) { pages.Dispose(); return; }
                if (extension == ".pdf" && (!pdfSource.Exists || SourceVersion.Capture(location.FilePath) != pdfSource))
                { pages.Dispose(); throw new IOException("PDF 在打开期间已改变，请重新打开。"); }
                pdfBookmarkSource = pdfSource;
                officePages = pages; officeOriginal = location;
                pageTextSource = SourceVersion.Capture(location.FilePath);
                var items = DocumentItems(location, pages);
                pages.PageIndexChanged += () => Dispatcher.UIThread.Post(() =>
                {
                    if (!ReferenceEquals(officePages, pages) || officeOriginal is null || token.IsCancellationRequested) return;
                    ClosePageTextSelection();
                    pageTextWindow = [];
                    var index = pages.PageAfterIndexRepair(reading.Index);
                    CancelPageLoad(); pageCache?.Clear(); CancelMixedNavigation();
                    reading.Open(location, DocumentItems(location, pages), includeUnsupported: true);
                    // Repair is not a user jump: do not insert an isolated first leaf/white partner.
                    reading.MoveTo(index); ShowPage();
                    ClearDocumentContents(); _ = EnsureDocumentContentsAsync();
                });
                reading.Open(location, items, includeUnsupported: true);
                // Presentations remain individual slides even when the user's image preference is double-page.
                if (extension == ".pptx")
                {
                    reading.MixedPages = false;
                    reading.Open(location, items, includeUnsupported: true);
                    reading.TrySetDoublePageLayout(ReadingLayout.SinglePages(items.Length), reading.SequenceVersion);
                }
                if (pages.IsPdf && pdfSessionPositions.TryRestore(location.FilePath, pdfSource, out var savedPdf)
                    && savedPdf is not null && pages.PageIndexForOriginal(savedPdf.OriginalPage) is { } restoredPage)
                    reading.MoveTo(restoredPage);
                PageSpread.IsVisible = true;
                ShowPage();
                _ = EnsureDocumentContentsAsync();
            }
            documentLoading.Ready(operation, publish: () => ContentDisplayIssues.Set(location, ContentDisplayScope.Reading,
                null, ContentDisplayIssues.Capture(location)));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (token.IsCancellationRequested || request != directoryRequest) return;
            var reason = ContentDisplayIssues.Reason(location, error);
            ContentDisplayIssues.Set(location, ContentDisplayScope.Reading, reason, ContentDisplayIssues.Capture(location));
            documentLoading.Failed(operation, error.Message, true, () =>
            {
                ShowFileTypePage(location);
                if (FileFormats.IsEpub(location.FilePath))
                    FloatingNotice.Show(ReaderArea, $"无法打开 EPUB。{reason}", TimeSpan.FromSeconds(5));
            });
        }
        finally{documentLoading.Complete(operation);}
    }

    private static ContentItem[] DocumentItems(ContentLocation location, OfficeDocumentPages pages) =>
        Enumerable.Range(0, pages.Sizes.Count).Select(index => new ContentItem(location with { DocumentPageIndex = index },
            Path.GetFileName(location.FilePath), false, null)).ToArray();

    // Outline destinations use the same actual-page jump path as the footer.
    private bool JumpPdfChapter(PdfChapter chapter)
    {
        if (officePages is null || !officePages.HasContents || chapter.PageIndex is not { } page
            || page < 0 || page >= reading.Pages.Count || !ImageViewer.IsVisible) return false;
        GoToReadingPage(page);
        return true;
    }

    private async Task RestoreOffice(ContentLocation page, NavigationState? moved = null)
    {
        await OpenOffice(page with { DocumentPageIndex = null });
        if (officeOriginal?.FilePath is not { } path) return;
        if (moved is not null && moved.DocumentVersion == SourceVersion.Capture(path))
        {
            if (IsEpub && moved.EpubPosition is { } epub)
                await EpubView.RestorePositionAsync(epub);
            else if (IsText && moved.TextPercent is { } percent)
            {
                if (moved.TextEncoding is { } encoding && encoding != TextView.Document?.EncodingChoice)
                    await ChangeTextEncoding(encoding);
                await TextView.JumpAsync(percent);
            }
            else if (IsPdf && reading.Select(page)) ShowPage();
        }
        if (!IsPdf && officePages is not null && reading.Select(page)) ShowPage();
    }

    private void UpdateOfficeMenuState()
    {
        // Sorting a directory must never reorder document pages or worksheet rows.
        SortMenu.IsEnabled = GroupMenu.IsEnabled = officeOriginal is null;
        SpreadsheetTabsHost.IsVisible = IsSpreadsheet;
        PageNavigationControls.IsVisible = !IsSpreadsheet;
        FirstPageButton.Content = IsText ? "首页" : "封面";
        LastPageButton.Content = IsText ? "尾页" : "封底";
        PageJumpInput.Watermark = "页码";
        PageJumpInput.Width = 44;
        if (IsEpub) { UpdateEpubMenuState(); return; }
        if (IsText) { UpdateTextMenuState(); return; }
        if (IsMarkdown)
        {
            ApplyReaderCapabilities(MarkdownSession);
            ReadingFooter.IsVisible = PageNavigationControls.IsVisible = false;
            return;
        }
        if (!IsSpreadsheet) return;
        ReadingFooter.IsVisible = true;
        PreviousPageMenu.IsEnabled = NextPageMenu.IsEnabled = false;
        PageLayoutMenu.IsEnabled = ReadingDirectionMenu.IsEnabled = PageLayoutButton.IsEnabled = false;
        FitHeightMenu.IsEnabled = FitWidthMenu.IsEnabled = FitMenu.IsEnabled = ActualSizeMenu.IsEnabled = false;
    }
}
