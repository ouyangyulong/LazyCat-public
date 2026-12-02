using Avalonia.Interactivity;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private async void BookmarkManagerClick(object? sender, RoutedEventArgs e)
    {
        if (!ReaderInteraction.CanNavigate || sidebarSettingsWindow is not null) return;
        PausePlayback();
        CancelReadingPan();
        var dialog = new BookmarkManagerWindow();
        var directory = ReadingBookmarkStorage.DirectoryPath;
        dialog.SetDirectory(directory);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(windowCancellation.Token);
        using var positionWork = new LatestOperationScope();
        using var locationWork = new LatestOperationScope();
        var token = lifetime.Token;
        var currentBook = officeOriginal?.FilePath;
        var associating = false;

        void RefreshEpubProgress()
        {
            if (!token.IsCancellationRequested && dialog.BooksList.SelectedItem is BookmarkManagerBook book
                && FileOrdering.PathComparer.Equals(book.Path, epubBookmarksDocument?.Path))
                dialog.ShowEpubProgress(book, epubProgressSaved);
        }

        dialog.Closed += (_, _) => lifetime.Cancel();
        dialog.Activated += async (_, _) => await RefreshLocationsAsync();
        dialog.AssociateBookButton.Click += async (_, _) =>
        {
            if (associating || dialog.BooksList.SelectedItem is not BookmarkManagerBook { CanAssociate: true } book) return;
            associating = true;
            locationWork.Cancel();
            dialog.SetAssociationBusy(true);
            dialog.ShowNotice(null);
            try
            {
                var path = await PickBookmarkBookAsync(dialog, book.Path, token);
                if (path is null || token.IsCancellationRequested) return;
                dialog.ShowNotice("正在核对书籍与书签位置…");
                var associated = FileFormats.Classify(book.Path) switch
                {
                    FileFamily.Ebook => await BookmarkAssociation.AssociateAsync(epubBookmarks, book.Path, path, token),
                    FileFamily.Text => await BookmarkAssociation.AssociateAsync(textBookmarks, book.Path, path, token),
                    FileFamily.Pdf => await BookmarkAssociation.AssociateAsync(pdfBookmarks, book.Path, path,
                        (file, cancellation) => OpenPdfWithPasswordAsync(ContentLocation.Local(file), cancellation, dialog),
                        (details, cancellation) => ConfirmPdfBookmarkAssociationAsync(dialog, details, cancellation), token),
                    _ => false
                };
                if (token.IsCancellationRequested) return;
                dialog.ShowNotice(null);
                if (associated)
                {
                    var active = officeOriginal?.FilePath;
                    if (FileOrdering.PathComparer.Equals(active, book.Path) || FileOrdering.PathComparer.Equals(active, path))
                    {
                        if (IsEpub) await LoadEpubBookmarksAsync();
                        else if (IsText) await LoadTextBookmarksAsync();
                        else if (IsPdf) await LoadPdfBookmarksAsync();
                    }
                    await LoadBooksAsync(path);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException
                or UnauthorizedAccessException or InvalidOperationException or System.Xml.XmlException or System.Text.Json.JsonException)
            {
                if (!token.IsCancellationRequested)
                    dialog.ShowNotice(error is InvalidDataException or IOException ? error.Message : "无法核对所选书籍，请重新选择。");
            }
            finally
            {
                associating = false;
                if (!token.IsCancellationRequested)
                {
                    dialog.SetAssociationBusy(false);
                    await RefreshLocationsAsync();
                }
            }
        };
        dialog.BookmarkDirectoryButton.Click += async (_, _) =>
        {
            try { await OpenStorageDirectoryAsync(directory, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
                or InvalidOperationException or System.ComponentModel.Win32Exception)
            { if (!token.IsCancellationRequested) dialog.ShowNotice("无法打开书签文件夹。"); }
        };
        dialog.BooksList.SelectionChanged += async (_, _) =>
        {
            var book = dialog.BooksList.SelectedItem as BookmarkManagerBook;
            dialog.ShowRows(book);
            RefreshEpubProgress();
            positionWork.Cancel();
            if (book is null || !book.Rows.Any(row => row.PdfAnchor is not null)) return;

            var operation = positionWork.Begin(token);
            try
            {
                var (source, count) = await ReadBookmarkPdfPageCountAsync(book, operation.Token);
                if (positionWork.CanPublish(operation) && count > 0) dialog.ShowRows(book, count, source);
            }
            catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PdfPasswordException
                or InvalidDataException or NotSupportedException or ResourceLimitException)
            { System.Diagnostics.Trace.WriteLine("Bookmark PDF page count: " + error.Message); }
            finally { positionWork.Complete(operation); }
        };
        dialog.Opened += async (_, _) => await LoadBooksAsync(currentBook);
        EpubProgressSaved += RefreshEpubProgress;
        try { await ShowFileDetailsDialogAsync(dialog); }
        finally { EpubProgressSaved -= RefreshEpubProgress; }

        async Task RefreshLocationsAsync()
        {
            if (associating || token.IsCancellationRequested || dialog.BooksList.Items.Count == 0) return;
            var books = dialog.BooksList.Items.OfType<BookmarkManagerBook>().ToArray();
            var operation = locationWork.Begin(token);
            try
            {
                var updated = await ProbeLocationsAsync(books, operation.Token);
                if (locationWork.CanPublish(operation) && !updated.SequenceEqual(books))
                    dialog.ShowBooks(updated, (dialog.BooksList.SelectedItem as BookmarkManagerBook)?.Path);
            }
            catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { }
            finally { locationWork.Complete(operation); }
        }

        async Task LoadBooksAsync(string? selectedBook)
        {
            var books = new List<BookmarkManagerBook>();
            var failures = new List<string>();
            await AppendAsync(textBookmarks, "TXT", bookmark => bookmark.Anchor.Percent);
            await AppendAsync(epubBookmarks, "电子书", bookmark => bookmark.Anchor.RecordedPercent());
            await AppendAsync(pdfBookmarks, "PDF", bookmark => bookmark.Anchor.PercentAt(),
                bookmark => bookmark.Anchor.PageCount == 0 ? bookmark.Anchor : null);
            if (token.IsCancellationRequested) return;
            BookmarkManagerBook[] available;
            try
            {
                var ordered = books.OrderBy(book => book.Name, Comparer<string>.Create(FileOrdering.CompareNames))
                    .ThenBy(book => book.Path, FileOrdering.PathComparer).ToArray();
                available = await ProbeLocationsAsync(ordered, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            if (token.IsCancellationRequested) return;
            dialog.ShowRows(null);
            dialog.ShowBooks(available, selectedBook);
            if (failures.Count > 0) dialog.ShowNotice($"无法读取{string.Join("、", failures)}书签。");

            async Task AppendAsync<TBookmark, TAnchor>(ReadingBookmarksStore<TBookmark, TAnchor> store, string format,
                Func<TBookmark, double?> percent, Func<TBookmark, PdfBookmarkAnchor?>? legacyPdf = null)
                where TBookmark : ReadingBookmark<TAnchor>
            {
                try
                {
                    books.AddRange(await store.ReadBooksAsync((path, saved) => new BookmarkManagerBook(path,
                        saved.Select((bookmark, index) => new BookmarkManagerRow(bookmark.Id, index + 1, bookmark.Name,
                            percent(bookmark), legacyPdf?.Invoke(bookmark))).ToArray()), token));
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                    or InvalidDataException or NotSupportedException or ResourceLimitException)
                { failures.Add(format); System.Diagnostics.Trace.WriteLine("Bookmark directory: " + error.Message); }
            }
        }
    }

    private static Task<BookmarkManagerBook[]> ProbeLocationsAsync(BookmarkManagerBook[] books,CancellationToken token) => Task.Run(() =>
        books.Select(book => book with { LocationStatus = BookmarkBookLocation.Probe(book.Path, token) }).ToArray(), token);

    protected virtual async Task<string?> PickBookmarkBookAsync(Window owner,string oldPath,CancellationToken token)
    {
        var start = await pickerSession.GetStartLocationAsync(owner.StorageProvider);
        token.ThrowIfCancellationRequested();
        var format = FileFormats.Classify(oldPath) switch
        {
            FileFamily.Text => new FilePickerFileType("TXT") { Patterns = ["*.txt"] },
            FileFamily.Pdf => new FilePickerFileType("PDF") { Patterns = ["*.pdf"] },
            _ => new FilePickerFileType("电子书") { Patterns = ["*.epub", "*.mobi", "*.azw3"] }
        };
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "关联书籍",
            AllowMultiple = false,
            SuggestedStartLocation = start,
            FileTypeFilter = [format]
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private static async Task<bool> ConfirmPdfBookmarkAssociationAsync(Window owner,PdfAssociationDetails details,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var cancel = new Button { Content = "取消", IsCancel = true, IsDefault = true };
        var accept = new Button { Name = "ConfirmPdfAssociationButton", Content = "关联书籍" };
        var dialog = new Window
        {
            Title = "确认关联 PDF", Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Avalonia.Thickness(20), Spacing = 10, Children =
            {
                new TextBlock { Text = $"所选 PDF 有 {details.PageCount} 页，{details.BookmarkCount} 条书签的页码均可用。请确认这是原来的文件。", TextWrapping = TextWrapping.Wrap },
                new SelectableTextBlock { Text = $"原路径\n{details.OldPath}", TextWrapping = TextWrapping.Wrap },
                new SelectableTextBlock { Text = $"新路径\n{details.NewPath}", TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10, Children = { cancel, accept } }
            } }
        };
        if (OperatingSystem.IsMacOS()) dialog.Classes.Add("mac");
        accept.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => cancel.Focus();
        using var cancellation = token.Register(() => Dispatcher.UIThread.Post(() => dialog.Close(false)));
        return await dialog.ShowDialog<bool>(owner);
    }

    private Task<(SourceVersion Source, int Count)> ReadBookmarkPdfPageCountAsync(BookmarkManagerBook book, CancellationToken token)
    {
        if (IsPdf && officePages is { } current && FileOrdering.PathComparer.Equals(current.SourcePath, book.Path))
            return Task.FromResult((pdfBookmarkSource, current.OriginalPageCount));
        return Task.Run(async () =>
        {
            using var backgroundRead = BackgroundFileRead.Enter();
            var source = SourceVersion.Capture(book.Path);
            if (!source.Exists || !book.Rows.Any(row => row.PdfAnchor?.Source == source)
                || !FileAvailability.CanPreviewPath(book.Path)) return (source, 0);
            await using var pdf = await OfficeDocumentPages.OpenPdfAsync(book.Path, null, token, coverOnly: true).ConfigureAwait(false);
            return (source, SourceVersion.Capture(book.Path) == source ? pdf.OriginalPageCount : 0);
        }, token);
    }
}
