using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private bool IsFixedPageStrip => PageStrip.IsVisible && ImageViewer.IsVisible && PageStrip.Sequence == reading.SequenceVersion;

    private bool HasEditableArchivePageStrip => IsFixedPageStrip
        && currentDirectory is { IsLocal: false } directory && ArchiveMemberDeletion.Supports(directory.FilePath);

    private void InitializePageStrip()
    {
        PageStrip.PositionChanged += index =>
        {
            if (!IsFixedPageStrip || index < 0 || index >= reading.Pages.Count) return;
            reading.MoveTo(index);
            if (reading.Current is not { } page) return;
            UpdateReadingProperties(page, reading.GetSpreadPages());
            displayedPageNumbers = (reading.Index, reading.SpreadStart, reading.SpreadEnd, reading.Pages.Count);
            if (!fileOperationBusy) readingArchiveLock.Set(page.Location);
            SelectReadingEntry(page, updateBrowsing: false);
            PageJumpError.IsVisible = false;
            if (!PageJumpInput.IsFocused) PageJumpInput.Text = (index + 1).ToString();
            UpdateMenuState();
        };
    }

    private bool CanShowPageStrip(ContentItem page) => readingPreferences.FixedPagesScroll && CanUsePageStrip(page);

    private bool CanUsePageStrip(ContentItem page) => IsFixedPageStrip || page.Location.DocumentPageIndex is not null
        || !page.Location.IsLocal || FileFormats.CanReadInternally(page.Name);

    private void ShowPageStrip(ContentItem page, bool preservePage)
    {
        var alreadyVisible = IsFixedPageStrip;
        if (!alreadyVisible)
        {
            CancelPageLoad();
            resolutionCancellation?.Cancel();
            pageCache?.PauseNavigationReads();
            PageImage.Source = SecondPageImage.Source = null;
            bitmapLease?.Dispose();
            secondBitmapLease?.Dispose();
            bitmapLease = secondBitmapLease = null;
            bitmap = secondBitmap = null;
            ClearAnimatedFrames();
        }
        if (!fileOperationBusy) readingArchiveLock.Set(page.Location);
        if (!alreadyVisible || !preservePage)
            SelectReadingEntry(page, updateBrowsing: !alreadyVisible);
        FileList.IsVisible = WelcomePanel.IsVisible = PageSpread.IsVisible = false;
        thumbnailLoader.Clear();
        ImageViewer.IsVisible = PageStrip.IsVisible = true;
        ReadingLoadingIndicator.IsVisible = false;
        StatusText.Text = "阅读中";
        PageStrip.Open(reading, sources, pageCache, ReadStripPageAsync, readingPreferences.ScrollHorizontally,
            readingPreferences.HorizontalLeft);
        UpdateMenuState();
        if (!alreadyVisible) FocusPreview();
    }

    private void ClosePageStrip()
    {
        if (!PageStrip.IsVisible) return;
        PageStrip.IsVisible = false;
        PageStrip.Clear();
        PageSpread.IsVisible = true;
    }

    private Task<PageBitmapLease> ReadStripPageAsync(ContentItem page, PageDecodeSize size, CancellationToken token) =>
        Task.Run(async () =>
        {
            try
            {
                var cache = pageCache;
                return cache is null
                    ? PageBitmapLease.Own(await decoder.DecodeAsync(page.Location,token,size))
                    : await cache.ReadAsync(page.Location,size,token);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                return PageBitmapLease.Own(await FilePlaceholderPages.FromFailureAsync(page.Location,error,token));
            }
        },token);

    private bool HandlePageStripKey(KeyEventArgs e)
    {
        if (!IsFixedPageStrip || e.KeyModifiers != KeyModifiers.None) return false;
        if (e.Source is Visual source && source.GetVisualAncestors().Prepend(source)
            .Any(control => control is TextBox or ComboBox or MenuItem or TreeView or ListBox)) return false;
        var distance = e.Key switch
        {
            Key.Up => -48,
            Key.Down => 48,
            Key.PageUp => -PageStrip.ViewportLength * .85,
            Key.PageDown or Key.Space => PageStrip.ViewportLength * .85,
            _ => 0
        };
        if (distance == 0) return false;
        PageStrip.ScrollPixels(distance);
        e.Handled = true;
        return true;
    }
}
