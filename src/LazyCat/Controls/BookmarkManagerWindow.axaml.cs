using Avalonia.Controls;
using Avalonia.Input;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat.Controls;

internal sealed record BookmarkManagerRow(Guid Id, int Number, string Name, double? Percent, PdfBookmarkAnchor? PdfAnchor = null)
{
    public string Position => Percent is { } value && value is >= 0 and <= 100 ? $"{value:0.##}%" : "—";
}

internal sealed record BookmarkManagerBook(string Path, BookmarkManagerRow[] Rows, ReadingTargetStatus LocationStatus = ReadingTargetStatus.None)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public bool HasLocationWarning => LocationStatus != ReadingTargetStatus.None;
    public bool CanAssociate => LocationStatus == ReadingTargetStatus.Invalid
        && FileFormats.Classify(Name) is FileFamily.Ebook or FileFamily.Text or FileFamily.Pdf;
    public string LocationTip => LocationStatus switch
    {
        ReadingTargetStatus.Invalid => $"原位置找不到书籍\n{Path}",
        ReadingTargetStatus.Unavailable => $"书籍暂时无法访问\n{Path}",
        _ => Path
    };
}

public partial class BookmarkManagerWindow : Window
{
    public BookmarkManagerWindow()
    {
        InitializeComponent();
        if (OperatingSystem.IsMacOS()) Classes.Add("mac");
    }

    internal void SetDirectory(string path)
    {
        BookmarkDirectoryText.Text = path;
        ToolTip.SetTip(BookmarkDirectoryButton, path);
    }

    internal void ShowBooks(BookmarkManagerBook[] books, string? currentBook)
    {
        BooksList.ItemsSource = books;
        EmptyMessage.IsVisible = books.Length == 0;
        EmptyMessage.Text = "没有书签";
        BooksList.SelectedItem = books.FirstOrDefault(book => Core.FileOrdering.PathComparer.Equals(book.Path, currentBook))
            ?? books.FirstOrDefault();
        if (BooksList.SelectedItem is not null) BooksList.ScrollIntoView(BooksList.SelectedItem);
    }

    internal void ShowRows(BookmarkManagerBook? book, int pageCount = 0, Core.SourceVersion source = default)
    {
        BookmarkCount.Text = $"共 {book?.Rows.Length ?? 0} 个书签";
        AssociateBookButton.IsVisible = book?.CanAssociate == true;
        BookmarksList.ItemsSource = pageCount > 0 && book is not null
            ? book.Rows.Select(row => row.PdfAnchor is { } anchor && anchor.Source == source
                ? row with { Percent = anchor.PercentAt(pageCount) } : row).ToArray()
            : book?.Rows;
    }

    internal void SetAssociationBusy(bool busy)
    {
        AssociateBookButton.IsEnabled = !busy;
        BooksList.IsEnabled = !busy;
    }

    internal void ShowEpubProgress(BookmarkManagerBook book, IReadOnlyDictionary<Guid,double> progress)
    {
        if (!book.Rows.Any(row => row.Percent is null && progress.ContainsKey(row.Id))) return;
        var selected = BookmarksList.SelectedIndex;
        BookmarksList.ItemsSource = book.Rows.Select(row => row.Percent is null && progress.TryGetValue(row.Id, out var percent)
            ? row with { Percent = percent } : row).ToArray();
        BookmarksList.SelectedIndex = selected;
    }

    internal void ShowNotice(string? message)
    {
        Notice.Text = message;
        Notice.IsVisible = !string.IsNullOrEmpty(message);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }
}
