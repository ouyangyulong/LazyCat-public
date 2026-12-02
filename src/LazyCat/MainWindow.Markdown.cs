using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private async Task OpenMarkdownAsync(ContentLocation location, int request, CancellationToken token)
    {
        var prepared = await MarkdownDocument.OpenAsync(location.FilePath, token);
        if (token.IsCancellationRequested || request != directoryRequest)
        {
            prepared.Dispose();
            return;
        }

        var version = prepared.Value.Version;
        officeOriginal = location;
        var item = currentEntries.FirstOrDefault(entry => entry.Location.Matches(location))?.Item
            ?? new ContentItem(location, Path.GetFileName(location.FilePath), false, null);
        reading.Open(currentDirectory ?? location, [item], location, includeUnsupported: true);
        MarkdownView.SetWide(reading.DoublePage);
        MarkdownView.IsVisible = true;
        UpdateMenuState();
        await MarkdownView.OpenAsync(prepared, token);

        token.ThrowIfCancellationRequested();
        if (request != directoryRequest) return;
        if (SourceVersion.Capture(location.FilePath) != version) throw new ContentSourceChangedException();
        ReadingLoadingIndicator.IsVisible = false;
        StatusText.Text = string.Empty;
        _ = PropertiesPanel.SelectAsync(item, reading: true);
        await EnsureDocumentContentsAsync();
        UpdateMenuState();
        MarkdownView.FocusReading();
    }

    private Task LoadMarkdownContentsAsync()
    {
        if (MarkdownView.Contents is not { } roots || DocumentContentsTree.ItemsSource is not null
            || !sidebarVisible || SidebarTabs.SelectedIndex != 1)
            return Task.CompletedTask;
        var operation = contentsOperations.Begin(officeCancellation?.Token ?? default,
            () => IsMarkdown && ReferenceEquals(MarkdownView.Contents, roots), "正在读取目录…");
        ResourceLease<DocumentContentsItem[]>? prepared = null;
        try
        {
            prepared = BuildContents(roots, entry => entry.Title, entry => entry.Children,
                DocumentContentsItem.FromNode, operation.Token);
            contentsOperations.Ready(operation, publish: () =>
            {
                contentsItems = prepared;
                prepared = null;
                DocumentContentsTree.ItemsSource = contentsItems!.Value;
                DocumentContentsTree.IsVisible = roots.Count != 0;
                DocumentContentsNotice.Text = "此 Markdown 文档没有标题。";
                DocumentContentsNotice.IsVisible = roots.Count == 0;
            });
        }
        catch (OperationCanceledException) { }
        catch (ResourceLimitException error)
        {
            contentsOperations.Failed(operation, error.Message, true, () =>
            {
                DocumentContentsNotice.Text = error.Message;
                DocumentContentsNotice.IsVisible = true;
            });
        }
        finally
        {
            prepared?.Dispose();
            contentsOperations.Complete(operation);
        }
        return Task.CompletedTask;
    }
}
