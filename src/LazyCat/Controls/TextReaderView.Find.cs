using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

public sealed partial class TextReaderView
{
    private readonly LatestOperationScope findWork = new();
    private readonly LatestOperationScope countWork = new();
    private long? findMatch;
    private (string Query, bool MatchCase, long? Anchor)? countRequest;
    private (long Ordinal, long Total)? findCounts;
    private long findOrdinalOffset;
    private readonly ReadingFindBar findPanel = new("Text")
    {
        IsVisible = false, Margin = new Thickness(24, 0, 24, 10), VerticalAlignment = VerticalAlignment.Bottom
    };
    private string? findStatus;
    public TextBox FindInput => findPanel.Input;
    public bool FindVisible => findPanel.IsVisible;
    public bool MatchCase { get; set; }
    public bool WrapSearch { get; set; }
    internal bool CanFind => Document is not null && Interaction.CanNavigate;

    private void InitializeFind()
    {
        Children.Add(findPanel);
        findPanel.Requested += previous => _ = FindAsync(previous);
        FindInput.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            ResetFind();
            UpdateButtons();
        };
        void UpdateButtons() => findPanel.SetNavigationAvailable(CanFind && !string.IsNullOrEmpty(FindInput.Text));
        ViewChanged += UpdateButtons;
        UpdateButtons();
    }

    internal bool IsFindSource(object? source) => source is Visual visual && FindVisible
        && (ReferenceEquals(visual, findPanel) || visual.GetVisualAncestors().Contains(findPanel));

    internal bool TryHandleFindKey(KeyEventArgs e) => FindVisible && findPanel.TryHandleKey(e);

    public void ShowFind()
    {
        if (!CanFind || !IsVisible) return;
        findPanel.IsVisible = true;
        var document = Document;
        // The context menu can restore its own focus after running the command.
        Dispatcher.UIThread.Post(() =>
        {
            if (!FindVisible || !IsVisible || !ReferenceEquals(Document, document)) return;
            if (FindInput.Focus()) FindInput.SelectAll();
        }, DispatcherPriority.Background);
    }

    public void HideFind()
    {
        findPanel.IsVisible = false;
        ResetFind();
        Surface.Focus();
    }

    private void ResetFind()
    {
        findWork.Cancel();
        ResetFindCount();
        findMatch = null;
        Surface.HighlightText = null;
        Surface.Highlight = null;
        if (!Surface.TextSelectionActive) Surface.ClearFindSelection();
        ShowFindStatus(null);
    }

    private void ResetFindCount()
    {
        countWork.Cancel();
        countRequest = null;
        findCounts = null;
        findOrdinalOffset = 0;
        findPanel.Result = null;
    }

    private async Task CountFindResultsAsync(TextDocument document, string query, bool matchCase, long? anchor)
    {
        if (!FindVisible || countRequest is { } request && request.Query == query && request.MatchCase == matchCase
            && (request.Anchor is not null || anchor is null)) return;
        var operation = countWork.Begin();
        countRequest = (query, matchCase, anchor);
        findCounts = null;
        findOrdinalOffset = 0;
        findPanel.Result = "统计中…";
        try
        {
            using var priority = ContentWorkScheduler.Use(ContentWorkPriority.Background);
            var counts = await document.CountMatchesAsync(query, anchor, operation.Token, matchCase);
            if (countWork.CanPublish(operation) && ReferenceEquals(document, Document))
            {
                findCounts = counts;
                UpdateFindResultPosition();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!countWork.CanPublish(operation)) return;
            countRequest = null;
            findPanel.Result = "统计失败";
        }
        finally { countWork.Complete(operation); }
    }

    private void UpdateFindResultPosition()
    {
        if (findCounts is not { } counts) return;
        long ordinal = 0;
        if (counts is { Ordinal: > 0, Total: > 0 })
        {
            // The initial hit sets the absolute ordinal. Each confirmed move is one match away.
            var index = (counts.Ordinal - 1 + findOrdinalOffset) % counts.Total;
            ordinal = (index < 0 ? index + counts.Total : index) + 1;
        }
        findPanel.Result = $"{ordinal}/{counts.Total}";
    }

    private void ShowFindStatus(string? status)
    {
        if (findStatus == status) return;
        findStatus = status;
        Notice?.Invoke(status ?? "");
    }

    public async Task FindAsync(bool previous)
    {
        if (Document is not { } document || !CanFind || FindInput.Text is not { Length: > 0 } query) return;
        var matchCase = MatchCase;
        var operation = findWork.Begin();
        var token = operation.Token;
        ShowFindStatus("查找中…");
        try
        {
            var from = findMatch is { } match ? (previous ? match : match + 1) : Surface.Position;
            var result = await document.FindAsync(query, from, previous, token, matchCase);
            if (result is null && WrapSearch)
                result = await document.FindAsync(query, previous ? document.Length + 1 : document.PreambleBytes, previous, token, matchCase);
            findWork.ThrowIfNotCurrent(operation);
            if (!ReferenceEquals(document, Document)) return;
            if (result is not { } target)
            {
                _ = CountFindResultsAsync(document, query, matchCase, findMatch);
                ShowFindStatus(previous ? "前方未找到" : "后方未找到");
                return;
            }

            var end = await document.ByteAfterAsync(target, query.Length, token);
            findWork.ThrowIfNotCurrent(operation);
            await NavigateTextAsync(async (currentDocument, pending) =>
            {
                await Surface.NavigateAsync(target, false, pending);
                pending.ThrowIfCancellationRequested();
                if (Surface.ReadError is { } error) { ShowFindStatus(error); return; }
                if (Surface.VisibleSourceRange is not { } visible || target < visible.Start || target >= visible.End)
                { ShowFindStatus("无法定位匹配文字"); return; }
                Surface.HighlightText = query;
                Surface.SetSearchHighlight(target, query.Length, end);
                if (findMatch is not null) findOrdinalOffset += previous ? -1 : 1;
                findMatch = target;
                _ = CountFindResultsAsync(currentDocument, query, matchCase, target);
                UpdateFindResultPosition();
                if (FindVisible)
                {
                    Surface.EnableFindSelection(target, previous ? -1 : 1);
                    if (IsFindSource(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement())) Surface.Focus();
                }
                ShowFindStatus(null);
            }, token);
        }
        catch (OperationCanceledException) { }
        catch (ContentSourceChangedException error) when (findWork.CanPublish(operation))
        { ResetFindCount(); ShowFindStatus(error.Message); }
        catch (Exception error) { if (findWork.CanPublish(operation)) ShowFindStatus(error.Message); }
        finally
        {
            if (findWork.CanPublish(operation) && findStatus == "查找中…") ShowFindStatus(null);
            findWork.Complete(operation);
        }
    }

}
