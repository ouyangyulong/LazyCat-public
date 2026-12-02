using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Input;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private readonly ReadingPositionHistory<EpubReadingPosition> epubSessionPositions=new(32,FileOrdering.PathComparer);
    private void RememberEpubPosition()
    {
        if(!IsEpub || officeOriginal is not { IsLocal:true } source || EpubView.Document is not { } document || EpubView.CapturePosition() is not { } position) return;
        epubSessionPositions.Remember(source.FilePath,new(true,document.SourceLength,document.SourceModifiedUtc),
            position with { PackagePath = document.PackagePath });
    }

    private async Task OpenEpubAsync(ContentLocation location, int request, CancellationToken token)
    {
        var path = location.FilePath;
        var isEpub = FileFormats.IsEpub(path);
        var attempted = isEpub ? new HashSet<string>(StringComparer.Ordinal) : null;
        var source = isEpub ? SourceVersion.Capture(path) : default;
        var item = currentEntries.FirstOrDefault(entry => entry.Location.Matches(location))?.Item
            ?? new ContentItem(location, Path.GetFileName(path), false, null);
        EpubDocument document;
        while (true)
        {
            document = await EpubDocument.OpenAsync(path, attempted, token);
            try
            {
                if (token.IsCancellationRequested || request != directoryRequest) return;
                if (isEpub && source != new SourceVersion(true, document.SourceLength, document.SourceModifiedUtc))
                    throw new ContentSourceChangedException();
                officeOriginal = location;
                reading.Open(currentDirectory ?? location, [item], location, includeUnsupported: true);
                EpubView.SetAppearance(TextView.Surface.Appearance, userEdit: false);
                await EpubView.SetWideAsync(reading.DoublePage);
                if (token.IsCancellationRequested || request != directoryRequest) return;
                EpubView.IsVisible = true;
                await EpubView.OpenAsync(document, token, allowPageRetry: !isEpub);
                if (isEpub && SourceVersion.Capture(path) != source) throw new ContentSourceChangedException();
                break;
            }
            catch (Exception error) when (attempted is not null && document.HasUntriedPackage(attempted)
                && !token.IsCancellationRequested && request == directoryRequest
                && error is not ContentSourceChangedException
                && error is IOException or InvalidDataException or TimeoutException or NotSupportedException or InvalidOperationException)
            {
                if (SourceVersion.Capture(path) != source) throw new ContentSourceChangedException();
                // OpenAsync has cleared the failed native view before the next package is read.
                EpubView.IsVisible = false;
            }
            finally
            {
                if (!ReferenceEquals(EpubView.Document, document)) document.Dispose();
            }
        }
        if (token.IsCancellationRequested || request != directoryRequest) return;
        if (epubSessionPositions.TryRestore(location.FilePath,
            new SourceVersion(true, document.SourceLength, document.SourceModifiedUtc), out var position) && position is not null
            && (position.PackagePath is null ? document.IsDefaultPackage : position.PackagePath == document.PackagePath))
        {
            await EpubView.WaitForLayoutAsync(token);
            await EpubView.RestorePositionAsync(position, token);
        }
        if (token.IsCancellationRequested || request != directoryRequest) return;
        reading.DoublePage=EpubView.Wide;
        ReadingLoadingIndicator.IsVisible = false;
        _ = PropertiesPanel.SelectAsync(item, reading: true);
        StatusText.Text = $"{Path.GetExtension(location.FilePath)[1..].ToUpperInvariant()} · WebView 阅读";
        UpdateMenuState(); await EnsureDocumentContentsAsync(); FocusPreview();
    }
    private async void ReadingRetryClick(object? sender,Avalonia.Interactivity.RoutedEventArgs e){if(IsEpub)await EpubView.RetryPageAsync();}
    private void UpdateEpubMenuState()
    {
        ReadingRetryButton.IsVisible=EpubView.CanRetryPage;ReadingRetryButton.IsEnabled=EpubView.Interaction.CanNavigate;
        ReadingFooter.IsVisible = PageNavigationControls.IsVisible = true;
        FirstPageButton.Content = EpubView.Continuous ? "书首" : "首页";
        LastPageButton.Content = EpubView.Continuous ? "书末" : "末页";
        UpdateEpubPageNumbers();
        PageJumpInput.IsVisible = PageJumpButton.IsVisible = !EpubView.Continuous;
        if (EpubView.Continuous) PageJumpError.IsVisible = false;
        PageJumpInput.IsEnabled = PageJumpButton.IsEnabled = EpubView.TotalPages is > 0;
        ApplyReaderCapabilities(EpubSession);
        if (EpubView.Continuous)
            FirstPageButton.IsEnabled = LastPageButton.IsEnabled = EpubView.Document is not null;
        FitMenu.IsChecked=ActualSizeMenu.IsChecked=false;
        PreviousFolderMenu.IsEnabled = NextFolderMenu.IsEnabled = false;
        UpdateZoomPercent();UpdateReaderInteraction();
    }
    private void UpdateEpubPageNumbers()
    {
        if (!IsEpub) return;
        if(EpubView.Continuous && EpubView.Document is { } document)
        {
            PageNumberText.Text = $"章节：{EpubView.ChapterIndex + 1} / {document.Spine.Count}";
            return;
        }
        var shown = EpubView.NavigationPageNumbers;
        PageNumberText.Text = EpubView.PendingChapterPageFooter
            ?? (shown.First is null && EpubView.ScrollPages && EpubView.Document is not null
                ? $"第 {EpubView.ChapterIndex + 1} 章 · 页码：{new ReadingPageNumbers(EpubView.PageIndex + 1, EpubView.LastVisiblePageIndex + 1, EpubView.PageCount).Range} / {EpubView.PageCount}"
                : EpubView.FormatPageFooter(shown));
        PageJumpInput.Watermark = "阅读页码";
        PageJumpInput.Width = 78;
        if (!PageJumpInput.IsFocused) PageJumpInput.Text = shown.First?.ToString() ?? "";
    }
    private async void JumpEpubChapter()
    {
        if (EpubView.TotalPages is not { } total||!int.TryParse(PageJumpInput.Text, out var page) || page < 1 || page > total)
        { PageJumpError.Text = "请输入有效的阅读页码。"; PageJumpError.IsVisible = true; return; }
        PageJumpError.IsVisible=false;
        await RunReaderCommandAsync(()=>EpubView.JumpBookPageAsync(page-1));
    }
    private bool HandleEpubKey(KeyEventArgs e)
    {
        if(!IsEpub||e.Handled||EpubView.KeyboardInputAllowed?.Invoke()==false||e.KeyModifiers!=KeyModifiers.None)return false;
        if(e.Source is Visual source&&source.GetVisualAncestors().Prepend(source)
            .Any(control=>control is TextBox or ComboBox or MenuItem or TreeView or ListBox))return false;
        if (!EpubView.Scrolls && Controls.EpubReaderView.IsTurnArrow(e.Key))
            EpubView.TurnKeyDown(e.Key, repeat:false, physical:true);
        else if (e.Key == Key.Left) _ = EpubView.TurnPhysicalAsync(-1);
        else if (e.Key == Key.Right) _ = EpubView.TurnPhysicalAsync(1);
        else if(e.Key is Key.Up or Key.Down) EpubView.ScrollBy((e.Key==Key.Up?-1:1)*(double)EpubView.Appearance.Size*1.6);
        else if(e.Key is Key.PageUp or Key.PageDown) EpubView.ScrollBy((e.Key==Key.PageUp?-1:1)*EpubView.ScrollViewportLength*.85);
        else if (e.Key == Key.Home) _ = EpubView.FirstPageAsync();
        else if (e.Key == Key.End) _ = EpubView.LastPageAsync();
        else return false;
        e.Handled = true; return true;
    }
}
