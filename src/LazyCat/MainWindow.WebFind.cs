using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private readonly ReadingFindBar webFindBar = new("Web") { Width = 384 };
    private readonly Popup webFindPopup = new()
    {
        Placement = PlacementMode.Top,
        IsLightDismissEnabled = false,
        ShouldUseOverlayLayer = false
    };
    private readonly LatestWorkQueue webFindWork = new();
    private object? webFindSource;
    private int webFindRevision;
    private ResourceLease<int[]>? webFindCounts;
    private (int Chapter, int Occurrence)? webFindMatch;
    private bool webFindBusy;

    private object? CurrentWebFindSource => IsEpub ? EpubView.Document : IsMarkdown ? MarkdownView.FindIdentity : null;
    private bool CanUseWebFind => IsEpub ? EpubView.CanFindText : IsMarkdown && MarkdownView.CanFindText;

    private void InitializeWebReaderFind()
    {
        var anchor = new Border
        {
            Width = 1, Height = 10, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom
        };
        ReaderArea.Children.Add(anchor);
        webFindPopup.PlacementTarget = anchor;
        webFindPopup.Child = webFindBar;
        ReaderArea.Children.Add(webFindPopup);
        WindowsPopupOrder.FollowOwner(webFindPopup);
        ReaderArea.SizeChanged += (_, _) => webFindBar.Width = Math.Min(384, Math.Max(1, ReaderArea.Bounds.Width - 48));
        webFindPopup.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (webFindPopup.IsOpen && webFindBar.Input.Focus()) webFindBar.Input.SelectAll();
        }, DispatcherPriority.Background);
        webFindPopup.Closed += (_, _) => { if (webFindSource is not null) CloseWebFind(restoreFocus: false); };
        webFindBar.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            CloseWebFind();
        }, RoutingStrategies.Tunnel);
        webFindBar.Requested += previous => _ = FindInWebReaderAsync(previous);
        webFindBar.Input.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            ResetWebFindQuery();
            if (webFindSource is not null) _ = SetWebFindOpenAsync(true);
        };
        EpubView.ViewChanged += UpdateWebFindButtons;
        MarkdownView.HostPointer += (phase, point, button) =>
        {
            if (IsMarkdown) HandleNativeReadingPointer(phase, MarkdownView.TranslatePoint(point, ReaderArea) ?? point, button);
        };
    }

    private void ShowWebFind()
    {
        if (!CanUseWebFind || CurrentWebFindSource is not { } source) return;
        if (!ReferenceEquals(webFindSource, source))
        {
            ResetWebFindQuery();
            webFindSource = source;
            _ = SetWebFindOpenAsync(true);
        }
        UpdateWebFindButtons();
        if (webFindPopup.IsOpen) { webFindBar.Input.Focus(); webFindBar.Input.SelectAll(); }
        else webFindPopup.IsOpen = true;
    }

    private void ResetWebFindQuery()
    {
        webFindRevision++;
        webFindWork.Cancel();
        webFindCounts?.Dispose();
        webFindCounts = null;
        webFindMatch = null;
        webFindBusy = false;
        webFindBar.Result = null;
        UpdateWebFindButtons();
    }

    private void CloseWebFind(bool restoreFocus = true)
    {
        var ownsReader = webFindSource is not null && ReferenceEquals(webFindSource, CurrentWebFindSource);
        webFindSource = null;
        ResetWebFindQuery();
        webFindPopup.IsOpen = false;
        if (!restoreFocus) webFindBar.Input.Text = "";
        if (!ownsReader) return;
        _ = SetWebFindOpenAsync(false);
        if (restoreFocus) FocusWebFindReader();
    }

    private void FocusWebFindReader()
    {
        if (IsEpub) EpubView.FocusReading();
        else if (IsMarkdown) MarkdownView.FocusReading();
    }

    private bool HandleWebFindKey(KeyEventArgs e)
    {
        if (!webFindPopup.IsOpen || CurrentWebFindSource is null) return false;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseWebFind();
            return true;
        }
        if (e.Source is Visual source && (ReferenceEquals(source, webFindBar) || source.GetVisualAncestors().Contains(webFindBar)))
            return true;
        return e.Source is NativeWebView or EpubReaderView or MarkdownReaderView && webFindBar.TryHandleKey(e);
    }

    private async Task SetWebFindOpenAsync(bool open)
    {
        try
        {
            if (IsEpub) await EpubView.ResetFindAsync(open);
            else if (IsMarkdown) await MarkdownView.ResetFindAsync(open);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine("Reader search display: " + error.Message); }
    }

    private void UpdateWebFindButtons() => webFindBar.SetNavigationAvailable(webFindSource is not null
        && CanUseWebFind && !webFindBusy && !string.IsNullOrEmpty(webFindBar.Input.Text));

    private async Task FindInWebReaderAsync(bool previous)
    {
        if (!webFindPopup.IsOpen || !CanUseWebFind || webFindBusy || webFindBar.Input.Text is not { Length: > 0 } query
            || webFindSource is not { } source || !ReferenceEquals(CurrentWebFindSource, source)) return;
        var revision = webFindRevision;
        var book = IsEpub;
        webFindBusy = true;
        UpdateWebFindButtons();
        try
        {
            await webFindWork.Replace(async token =>
            {
                var currentChapter = book ? EpubView.ChapterIndex : 0;
                var counts = webFindCounts?.Value;
                var before = 0;
                var currentCount = 0;
                var initialShown = false;
                if (webFindMatch is null)
                {
                    var here = book ? await EpubView.FindStartAsync(query, token) : await MarkdownView.FindStartAsync(query, token);
                    before = here.Before;
                    currentCount = here.Count;
                    var candidate = before + (previous ? -1 : 0);
                    if (counts is null && candidate >= 0 && candidate < currentCount)
                    {
                        initialShown = await PresentAsync(currentChapter, candidate);
                        token.ThrowIfCancellationRequested();
                        if (!ReferenceEquals(source, CurrentWebFindSource) || revision != webFindRevision) return;
                        if (initialShown)
                        {
                            webFindMatch = (currentChapter, candidate);
                            FocusWebFindReader();
                        }
                    }
                }
                if (counts is null)
                {
                    webFindBar.Result = "统计中…";
                    ResourceLease<int[]>? prepared = null;
                    try
                    {
                        if (book) prepared = await EpubView.CountFindChaptersAsync(query, token);
                        else
                        {
                            var count = await MarkdownView.CountFindAsync(query, token);
                            prepared = ResourceLease<int[]>.Create(() => [count], _ => { }, "markdown-find-counts", 64);
                        }
                        token.ThrowIfCancellationRequested();
                        if (!ReferenceEquals(source, CurrentWebFindSource) || revision != webFindRevision) return;
                        webFindCounts = prepared;
                        counts = prepared.Value;
                        prepared = null;
                    }
                    finally { prepared?.Dispose(); }
                }
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(source, CurrentWebFindSource) || revision != webFindRevision) return;
                var start = webFindMatch ?? (currentChapter, before);
                var ordinal = 0L;
                for (var i = 0; i < start.Chapter; i++) ordinal += counts[i];
                ordinal += start.Occurrence;
                var total = counts.Sum(count => (long)count);
                if (initialShown)
                {
                    webFindBar.Result = $"{ordinal + 1}/{total}";
                    StatusText.Text = "";
                    return;
                }
                ordinal += previous ? -1 : webFindMatch is null ? 0 : 1;
                if (ordinal < 0 || ordinal >= total)
                {
                    if (webFindMatch is null) webFindBar.Result = $"0/{total}";
                    StatusText.Text = previous ? "前方未找到" : "后方未找到";
                    return;
                }
                var remaining = ordinal;
                var chapter = 0;
                while (remaining >= counts[chapter]) remaining -= counts[chapter++];
                var occurrence = (int)remaining;
                var shown = await PresentAsync(chapter, occurrence);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(source, CurrentWebFindSource) || revision != webFindRevision) return;
                if (!shown)
                {
                    if (webFindMatch is null) webFindBar.Result = $"0/{total}";
                    StatusText.Text = "无法定位匹配文字";
                    return;
                }
                webFindMatch = (chapter, occurrence);
                webFindBar.Result = $"{ordinal + 1}/{total}";
                StatusText.Text = "";
                FocusWebFindReader();

                Task<bool> PresentAsync(int targetChapter, int targetOccurrence) => book
                    ? EpubView.ShowFindMatchAsync(query, targetChapter, targetOccurrence, previous ? -1 : 1, token)
                    : MarkdownView.ShowFindMatchAsync(query, targetOccurrence, previous ? -1 : 1, token);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (revision == webFindRevision && ReferenceEquals(source, CurrentWebFindSource))
            {
                if (webFindMatch is null) webFindBar.Result = null;
                StatusText.Text = "无法查找：" + error.Message;
            }
        }
        finally
        {
            if (revision == webFindRevision)
            {
                webFindBusy = false;
                UpdateWebFindButtons();
            }
        }
    }
}
