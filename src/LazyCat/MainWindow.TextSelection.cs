using Avalonia;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace LazyCat;

public partial class MainWindow
{
    private bool ReaderTextSelectionActive => IsText ? TextView.Surface.TextSelectionActive
        : IsEpub ? EpubView.TextSelectionActive : IsMarkdown ? MarkdownView.TextSelectionActive
        : IsSpreadsheet ? SpreadsheetView.TextSelectionActive : pageTextOverlay.IsVisible;

    private bool CanCopyReaderSelection => IsText ? TextView.Surface.CanCopyFindSelection
        : IsSpreadsheet ? !string.IsNullOrEmpty(SpreadsheetView.SelectedCellText)
        : CanSelectPageText && pageSelectDragged;

    private async Task<string?> ReadWebReaderSelectionAsync(Point? anchor)
    {
        try
        {
            if (IsEpub)
                return await EpubView.ReadSelectedTextAsync(anchor is { } point ? ReaderArea.TranslatePoint(point, EpubView) : null);
            if (IsMarkdown) return await MarkdownView.ReadSelectedTextAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine("Reader selection: " + error.Message); }
        return null;
    }

    private async Task CopyReaderSelectionAsync(string? webText, object? webDocument)
    {
        try
        {
            if (IsText) { TextView.Surface.TryCopyFindSelection(); return; }
            if (CanSelectPageText) { await CopyPageSelectionAsync(); return; }
            var text = IsSpreadsheet ? SpreadsheetView.ReadSelectedCellText()
                : ReferenceEquals(webDocument, CurrentWebFindSource) ? webText : null;
            if (!string.IsNullOrEmpty(text) && Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!windowCancellation.IsCancellationRequested)
                Controls.FloatingNotice.Show(ReaderArea, "无法复制所选文字：" + error.Message, TimeSpan.FromSeconds(4));
        }
    }

    private async Task ToggleReaderTextSelectionAsync(Point? point)
    {
        readerFocusWork.Cancel();
        var enable = !ReaderTextSelectionActive;
        if (IsText)
        {
            TextView.Surface.SetTextSelection(enable);
            if (!enable && TextView.Surface.Highlight is { } hit)
                TextView.Surface.EnableFindSelection(hit.Position, 1);
            TextView.Surface.Focus();
        }
        else if (IsEpub) { await EpubView.SetTextSelectionAsync(enable); EpubView.FocusReading(); }
        else if (IsMarkdown) { await MarkdownView.SetTextSelectionAsync(enable); MarkdownView.FocusReading(); }
        else if (IsSpreadsheet)
            SpreadsheetView.SetTextSelection(enable, point is { } at ? ReaderArea.TranslatePoint(at, SpreadsheetView.Surface) : null);
        else if (CanSelectPageText) TogglePageTextSelection(point);
    }

    private async Task<bool> HandleReaderTextSelectionKeyAsync(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ReaderTextSelectionActive && !(IsText && TextView.FindVisible))
        {
            e.Handled = true;
            await ToggleReaderTextSelectionAsync(null);
            return true;
        }
        if (!CanSelectPageText || !pageTextOverlay.IsVisible || e.Source is not Visual source
            || !source.GetVisualAncestors().Prepend(source).Contains(ReaderArea)
            || e.KeyModifiers != (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) return false;
        if (e.Key == Key.V) { e.Handled = true; return true; }
        if (e.Key != Key.C || !pageSelectDragged) return false;
        e.Handled = true;
        await CopyPageSelectionAsync();
        return true;
    }
}
