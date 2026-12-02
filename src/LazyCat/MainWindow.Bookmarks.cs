using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Automation;
using Avalonia.VisualTree;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private readonly TextBookmarksStore textBookmarks;
    private readonly TextBookmarksPanel textBookmarksPanel=new();
    private TextDocument? bookmarksDocument;
    private CancellationTokenSource? bookmarksCancellation;
    private int bookmarksGeneration;
    private bool bookmarksBusy,bookmarksLoaded;
    private void InitializeTextBookmarks()
    {
        DocumentBookmarksPanel.Child=textBookmarksPanel;
        textBookmarksPanel.PageNumber=bookmark=>bookmarksDocument is { } document
            &&bookmark.Anchor.CodePage==document.Encoding.CodePage&&bookmark.Anchor.SourceLength==document.Length
            &&bookmark.Anchor.ModifiedTicks==document.ModifiedTicks?TextView.Surface.PageNumberAt(bookmark.Anchor.Position):null;
        TextBookmarkButton.Click += async (_, _) => await RunReaderCommandAsync(
            IsEpub ? ToggleEpubBookmarkAsync : IsPdf ? TogglePdfBookmarkAsync : ToggleTextBookmarkAsync,
            focusBeforeDisabling: TextBookmarkButton);
        textBookmarksPanel.CanDeleteWithKey=b=>CanDeleteBookmarkWithKey(textBookmarksPanel.Items,b,textBookmarksPanel.PageNumber);
        InitializeEpubBookmarks();
        InitializePdfBookmarks();
        Closed+=(_,_)=>{ClearTextBookmarks();epubBookmarkOperations.Cancel();epubBookmarksPanel.Clear();};
        textBookmarksPanel.Notice+=message=>StatusText.Text=message;
        textBookmarksPanel.JumpRequested+=bookmark=>_=JumpTextBookmarkAsync(bookmark);
        textBookmarksPanel.RenameRequested+=(bookmark,name)=>_=RenameTextBookmarkAsync(bookmark,name);
        textBookmarksPanel.DeleteRequested+=bookmark=>_=DeleteTextBookmarkAsync(bookmark);
    }
    private bool IsTextBookmarkKey(KeyEventArgs e)
    {
        if(e.Key is Key.F5 or Key.F11)return false;
        if((e.KeyModifiers&(OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control))!=0&&e.Key is Key.O or Key.D)return false;
        if(bookmarksBusy&&textBookmarksPanel.IsEffectivelyVisible&&e.Key is Key.Delete or Key.F2)
        {e.Handled=true;return true;}
        return e.Source is Avalonia.Visual visual&&visual.GetVisualAncestors().Prepend(visual).Any(v=>ReferenceEquals(v,textBookmarksPanel)||ReferenceEquals(v,epubBookmarksPanel)||ReferenceEquals(v,pdfBookmarksPanel));
    }
    private void ClearTextBookmarks()
    {
        bookmarksGeneration++;bookmarksCancellation?.Cancel();bookmarksCancellation?.Dispose();bookmarksCancellation=null;
        bookmarksDocument=null;bookmarksBusy=bookmarksLoaded=false;textBookmarksPanel.SetBusy(false);textBookmarksPanel.Clear();
        TextBookmarkButton.IsVisible=TextBookmarkButton.IsEnabled=false;
    }
    private void UpdateTextBookmarks()
    {
        var document=IsText&&!fileOperationBusy?TextView.Document:null;
        if(!ReferenceEquals(document,bookmarksDocument))
        {
            ClearTextBookmarks();bookmarksDocument=document;
            if(document is not null)
            {
                bookmarksCancellation=CancellationTokenSource.CreateLinkedTokenSource(windowCancellation.Token);
                _=LoadTextBookmarksAsync();
            }
        }
        UpdateEpubBookmarks();UpdatePdfBookmarks();if(IsEpub||IsPdf)return;
        DocumentBookmarksPanel.Child=textBookmarksPanel;
        TextBookmarkButton.IsVisible=IsText;
        TextBookmarkButton.IsEnabled=!bookmarksBusy&&bookmarksLoaded&&document is {BodyLength:>0}
            &&TextView.Surface.HasReadablePage&&TextView.Surface.TotalPages!=0&&!TextView.Surface.IsLoading&&!TextView.IsTurning;
        var visibleCount=VisibleTextBookmarks().Take(2).Count();var marked=visibleCount>0;
        TextBookmarkGlyph.Classes.Set("bookmarked",marked);
        textBookmarksPanel.RefreshPageNumbers();
        var label=visibleCount>1?"在书签列表中删除指定书签":marked?"取消书签":"添加书签";
        ToolTip.SetTip(TextBookmarkButton,null);AutomationProperties.SetName(TextBookmarkButton,label);
    }
    private TextBookmark? CurrentTextBookmark()
        =>ReadingBookmarkSelection.Unique(VisibleTextBookmarks(),_=>true);
    private IEnumerable<TextBookmark> VisibleTextBookmarks()
    {
        // Reflow can put a saved anchor inside either visible page. Verify the
        // source version before showing its position on the current spread.
        if(bookmarksDocument is not { } document||TextView.Surface.VisibleSourceRange is not { } pages)return [];
        return textBookmarksPanel.Items.Where(b=>b.Anchor.CodePage==document.Encoding.CodePage
            &&b.Anchor.SourceLength==document.Length&&b.Anchor.ModifiedTicks==document.ModifiedTicks
            &&b.Anchor.Position>=pages.Start&&b.Anchor.Position<pages.End);
    }
    private async Task LoadTextBookmarksAsync(Guid? selected=null)
    {
        if(bookmarksDocument is not { } document||bookmarksCancellation is null||bookmarksBusy)return;
        var generation=bookmarksGeneration;var token=bookmarksCancellation.Token;
        bookmarksBusy=true;textBookmarksPanel.SetBusy(true);TextBookmarkButton.IsEnabled=false;
        try
        {
            var items=await textBookmarks.ReadAsync(document.SourcePath,token);
            if(token.IsCancellationRequested||generation!=bookmarksGeneration)return;
            bookmarksLoaded=true;textBookmarksPanel.SetItems(items,selected);
        }
        catch(OperationCanceledException){}
        catch(Exception error)
        {
            System.Diagnostics.Trace.WriteLine("Bookmarks: "+error);
            if(generation==bookmarksGeneration)textBookmarksPanel.SetNotice("书签读取失败，原记录已保留。切换标签可重试。");
        }
        finally{if(generation==bookmarksGeneration){bookmarksBusy=false;textBookmarksPanel.SetBusy(false);UpdateTextBookmarks();}}
    }
    private async Task ToggleTextBookmarkAsync()
    {
        if(!ReaderInteraction.CanNavigate)return;
        if(bookmarksBusy||!bookmarksLoaded||bookmarksDocument is not {BodyLength:>0} document||bookmarksCancellation is null
            ||!TextView.Surface.HasReadablePage||TextView.Surface.IsLoading||TextView.IsTurning)return;
        if(VisibleTextBookmarks().Skip(1).Any())
        {textBookmarksPanel.SetNotice("当前显示范围有多个书签，请在列表中右键删除指定书签。");return;}
        if(CurrentTextBookmark() is { } existing)
        {await DeleteTextBookmarkAsync(existing, restoreListFocus: false);return;}
        var position=TextView.Surface.Position;
        await WithTextBookmarkAsync(async token=>
        {
            var anchor=await document.CaptureBookmarkAsync(position,token);
            if(anchor is null){textBookmarksPanel.SetNotice("当前页没有可添加书签的文字");return;}
            var added=await textBookmarks.AddAsync(document.SourcePath,anchor,token);
            var items=await textBookmarks.ReadAsync(document.SourcePath,token);token.ThrowIfCancellationRequested();
            textBookmarksPanel.SetItems(items,added.Bookmark.Id);textBookmarksPanel.SetNotice(added.Added?"已添加书签":"当前位置已有书签");
        }, restoreListFocus: false);
    }
    private async Task RenameTextBookmarkAsync(TextBookmark bookmark,string name)
    {
        if(bookmarksDocument is not { } document)return;
        await WithTextBookmarkAsync(async token=>
        {
            if(!await textBookmarks.RenameAsync(document.SourcePath,bookmark.Id,name,token))throw new InvalidOperationException("此书签已不存在，请重新打开书签栏。");
            var items=await textBookmarks.ReadAsync(document.SourcePath,token);token.ThrowIfCancellationRequested();
            textBookmarksPanel.SetItems(items,bookmark.Id);textBookmarksPanel.SetNotice("已重命名书签");
        });
    }
    private async Task DeleteTextBookmarkAsync(TextBookmark bookmark, bool restoreListFocus = true)
    {
        if(bookmarksDocument is not { } document)return;
        await WithTextBookmarkAsync(async token=>
        {
            await textBookmarks.DeleteAsync(document.SourcePath,bookmark.Id,token);
            var items=await textBookmarks.ReadAsync(document.SourcePath,token);token.ThrowIfCancellationRequested();
            textBookmarksPanel.SetItems(items);textBookmarksPanel.SetNotice("已删除书签");
        }, restoreListFocus);
    }
    private async Task JumpTextBookmarkAsync(TextBookmark bookmark)
    {
        if(bookmarksDocument is not { } document)return;
        var jumped=false;
        await WithTextBookmarkAsync(async token=>
        {
            textBookmarksPanel.SetNotice("正在定位书签…");
            var result=await document.ResolveBookmarkAsync(bookmark.Anchor,token);token.ThrowIfCancellationRequested();
            if(result.Position is not { } position)
            {
                textBookmarksPanel.SetNotice(result.Ambiguous?"找到多处相同内容，无法确定书签位置":"未找到书签内容，原文或编码可能已改变");return;
            }
            await TextView.JumpToSourceAsync(position,token);token.ThrowIfCancellationRequested();
            if(!TextView.Surface.HasReadablePage||TextView.Surface.VisibleSourceRange is not { } visible||position<visible.Start||position>=visible.End)
                throw new InvalidOperationException("书签页未能显示，请刷新或调整文字设置后重试。");
            jumped=true;
            var notice="已跳转到书签";
            if(result.Searched&&await document.CaptureBookmarkAsync(position,token) is { } anchor)
            {
                try
                {
                    await textBookmarks.UpdateAnchorAsync(document.SourcePath,bookmark.Id,anchor,token);
                    var items=await textBookmarks.ReadAsync(document.SourcePath,token);token.ThrowIfCancellationRequested();
                    textBookmarksPanel.SetItems(items,bookmark.Id);
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {System.Diagnostics.Trace.WriteLine("Bookmark relocation persistence: "+error);notice="已跳转，书签位置更新暂未保存";}
            }
            token.ThrowIfCancellationRequested();
            textBookmarksPanel.SetNotice(notice);
        });
        if(jumped&&ReferenceEquals(bookmarksDocument,document)&&IsText&&sidebarSettingsWindow is not {IsVisible:true})
            TextView.Surface.Focus();
    }
    private void FocusTextBookmarks(TextDocument document)
    {
        if(ReferenceEquals(bookmarksDocument,document)&&IsText&&textBookmarksPanel.IsEffectivelyVisible&&sidebarSettingsWindow is not {IsVisible:true})
            textBookmarksPanel.List.Focus();
    }
    private async Task WithTextBookmarkAsync(Func<CancellationToken,Task> action, bool restoreListFocus = true)
    {
        if(bookmarksBusy||bookmarksCancellation is null)return;
        var document=bookmarksDocument;
        var generation=bookmarksGeneration;var token=bookmarksCancellation.Token;
        bookmarksBusy=true;textBookmarksPanel.SetBusy(true);TextBookmarkButton.IsEnabled=false;
        try{await action(token);}
        catch(OperationCanceledException){}
        catch(Exception error)
        {
            System.Diagnostics.Trace.WriteLine("Bookmark action: "+error);
            var message=error switch
            {
                ContentSourceChangedException=>error.Message,
                System.Text.Json.JsonException=>"本机书签文件无法读取，原记录已保留。",
                InvalidDataException=>error.Message,
                UnauthorizedAccessException=>"没有权限读取或保存书签，请检查本机存储。",
                IOException=>"书签操作未完成，请检查原文和本机存储后重试。",
                _=>error.Message
            };
            if(generation==bookmarksGeneration)textBookmarksPanel.SetNotice(message);
        }
        finally
        {
            if(generation==bookmarksGeneration)
            {
                bookmarksBusy=false;textBookmarksPanel.SetBusy(false);UpdateTextBookmarks();
                if(restoreListFocus&&document is not null)FocusTextBookmarks(document);
            }
        }
    }
    private async Task MigrateTextBookmarksAsync(FileChange change)
    {
        try{await textBookmarks.ApplyPathChangeAsync(change.Before,change.After,change.IsDirectory);await epubBookmarks.ApplyPathChangeAsync(change.Before,change.After,change.IsDirectory);await pdfBookmarks.ApplyPathChangeAsync(change.Before,change.After,change.IsDirectory);}
        catch(Exception error)
        {
            System.Diagnostics.Trace.WriteLine("Bookmark path migration: "+error);
            if(IsVisible)textBookmarksPanel.SetNotice("文件位置已改变，但书签路径未能保存。");
        }
    }
}
