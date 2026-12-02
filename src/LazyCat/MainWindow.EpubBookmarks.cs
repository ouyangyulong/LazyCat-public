using Avalonia.Controls;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private readonly EpubBookmarksStore epubBookmarks;
    private readonly ReadingBookmarksPanel<EpubBookmark> epubBookmarksPanel=new();
    private readonly LatestOperationScope epubBookmarkOperations=new();
    private readonly LatestOperationScope epubProgressWork=new();
    private readonly Dictionary<Guid,EpubBookmarkAnchor> epubProgressAttempted=[];
    private readonly Dictionary<Guid,double> epubProgressSaved=[];
    private bool epubProgressSaving;
    private event Action? EpubProgressSaved;
    private EpubDocument? epubBookmarksDocument;
    private bool epubBookmarksLoaded,epubBookmarksBusy;
    private SourceVersion EpubBookmarkSource=>EpubView.Document is { } doc?new(true,doc.SourceLength,doc.SourceModifiedUtc):default;
    private bool CanOpenEpubBookmark(EpubBookmark bookmark)=>EpubView.Document is { } doc&&
        (bookmark.Anchor.Position.PackagePath is not { } package ? doc.IsDefaultPackage : package==doc.PackagePath
            || bookmark.Anchor.Source!=EpubBookmarkSource&&!doc.IsAlternatePackage(package));
    private void InitializeEpubBookmarks()
    {
        epubBookmarksPanel.PageNumber=b=>b.Anchor.Source==EpubBookmarkSource&&CanOpenEpubBookmark(b)?EpubView.PageNumberForBookmark(b.Id):null;
        epubBookmarksPanel.PageUnavailable=b=>b.Anchor.Source!=EpubBookmarkSource||!CanOpenEpubBookmark(b)||EpubView.BookPageCountError is not null;
        epubBookmarksPanel.CanDeleteWithKey=b=>CanDeleteBookmarkWithKey(epubBookmarksPanel.Items,b,epubBookmarksPanel.PageNumber);
        epubBookmarksPanel.Notice+=message=>StatusText.Text=message;
        epubBookmarksPanel.JumpRequested+=b=>_=RunReaderCommandAsync(()=>RunEpubBookmarkAsync(async token=>
        {
            if(!CanOpenEpubBookmark(b)){epubBookmarksPanel.SetNotice("此书签属于书内的其他版本，原记录已保留。");return;}
            if(b.Anchor.Source!=EpubBookmarkSource)
            {
                var document=epubBookmarksDocument!;
                var position=await document.MigrateBookmarkAsync(b.Anchor.Position,token);
                token.ThrowIfCancellationRequested();
                if(!ReferenceEquals(document,epubBookmarksDocument)||!EpubView.EnsureSourceCurrent())return;
                if(position is null){epubBookmarksPanel.SetNotice("无法唯一确认改版后的书签位置，原记录已保留。");return;}
                if(!await EpubView.TryRestorePositionAsync(position,token)){epubBookmarksPanel.SetNotice("无法确认改版后的位置，原书签已保留。");return;}
                token.ThrowIfCancellationRequested();
                if(!ReferenceEquals(document,epubBookmarksDocument)||EpubView.CapturePosition()?.ChapterPath!=position.ChapterPath)return;
                var restored=EpubView.CapturePosition();if(restored?.DomPath is null||!EpubView.EnsureSourceCurrent())return;
                await epubBookmarks.UpdateAnchorAsync(document.Path,b.Id,b.Anchor with{Position=restored,Source=EpubBookmarkSource},token);
                await ReadEpubBookmarksAsync(token,b.Id);return;
            }
            await EpubView.RestorePositionAsync(b.Anchor.Position,token);
            token.ThrowIfCancellationRequested();
            if(b.Anchor.Position.Cfi is null&&await EpubView.CaptureDetailedPositionAsync(token) is {Cfi:not null} enriched&&EpubView.Document==epubBookmarksDocument
                &&enriched.ChapterPath==b.Anchor.Position.ChapterPath&&enriched.DomPath==b.Anchor.Position.DomPath&&enriched.CharacterOffset==b.Anchor.Position.CharacterOffset)
            {
                await epubBookmarks.UpdateAnchorAsync(epubBookmarksDocument!.Path,b.Id,b.Anchor with{Position=enriched},token);
                await ReadEpubBookmarksAsync(token,b.Id);
            }
        }));
        epubBookmarksPanel.RenameRequested+=(b,name)=>_=RunEpubBookmarkAsync(async token=>
        {await epubBookmarks.RenameAsync(epubBookmarksDocument!.Path,b.Id,name,token);await ReadEpubBookmarksAsync(token,b.Id);});
        epubBookmarksPanel.DeleteRequested+=b=>_=RunEpubBookmarkAsync(async token=>
        {await epubBookmarks.DeleteAsync(epubBookmarksDocument!.Path,b.Id,token);await ReadEpubBookmarksAsync(token);});
    }
    private static bool CanDeleteBookmarkWithKey<T>(IEnumerable<T> items,T selected,Func<T,int?> page) where T:class
    {
        var number=page(selected);return number is not null&&items.Count(b=>page(b)==number)==1;
    }
    private IEnumerable<EpubBookmark> VisibleEpubBookmarks()
    {
        if (EpubView.Continuous)
            return epubBookmarksPanel.Items.Where(bookmark => bookmark.Anchor.Source == EpubBookmarkSource
                && CanOpenEpubBookmark(bookmark) && EpubView.VisibleScrollBookmarks.Contains(bookmark.Id));
        var shown=EpubView.DisplayPageNumbers;
        return epubBookmarksPanel.Items.Where(b=>b.Anchor.Source==EpubBookmarkSource&&epubBookmarksPanel.PageNumber(b) is { } page
            &&page>=shown.First&&page<=shown.Last);
    }
    private void UpdateEpubBookmarks()
    {
        var doc=IsEpub&&!fileOperationBusy?EpubView.Document:null;
        if(!ReferenceEquals(doc,epubBookmarksDocument))
        {
            epubBookmarkOperations.Cancel();epubBookmarksDocument=doc;epubBookmarksLoaded=epubBookmarksBusy=false;epubBookmarksPanel.Clear();
            epubProgressWork.Cancel();epubProgressAttempted.Clear();epubProgressSaved.Clear();epubProgressSaving=false;
            if(doc is not null)_=LoadEpubBookmarksAsync();
        }
        if(!IsEpub)return;
        DocumentBookmarksPanel.Child=epubBookmarksPanel;
        TextBookmarkButton.IsVisible=true;
        TextBookmarkButton.IsEnabled=doc is not null&&epubBookmarksLoaded&&!epubBookmarksBusy&&EpubView.CanBookmark;
        TextBookmarkGlyph.Classes.Set("bookmarked",VisibleEpubBookmarks().Any());
        epubBookmarksPanel.RefreshPageNumbers();
        BackfillEpubBookmarkProgress();
    }
    private Task LoadEpubBookmarksAsync()=>RunEpubBookmarkAsync(token=>ReadEpubBookmarksAsync(token));
    private async Task ReadEpubBookmarksAsync(CancellationToken token,Guid? selected=null,Guid? captured=null)
    {
        var doc=epubBookmarksDocument!;
        var items=await epubBookmarks.ReadAsync(doc.Path,token);token.ThrowIfCancellationRequested();
        if(!ReferenceEquals(doc,epubBookmarksDocument))return;
        epubBookmarksPanel.SetItems(items,selected);epubBookmarksLoaded=true;
        EpubView.SetBookmarkPositions(items.Where(b=>b.Anchor.Source==EpubBookmarkSource&&CanOpenEpubBookmark(b)).Select(b=>(b.Id,b.Anchor.Position)),captured);
    }
    private async Task ToggleEpubBookmarkAsync()
    {
        if(!ReaderInteraction.CanNavigate)return;
        if(epubBookmarksBusy||!epubBookmarksLoaded||epubBookmarksDocument is not { } doc||!EpubView.CanBookmark||!EpubView.EnsureSourceCurrent())return;
        await RunEpubBookmarkAsync(async token=>
        {
            if (EpubView.Continuous && !await EpubView.RefreshContinuousBookmarksAsync(token)) return;
            token.ThrowIfCancellationRequested();
            var visible = VisibleEpubBookmarks().Take(2).ToArray();
            if (visible.Length > 1)
            {
                SidebarSectionClick(SidebarBookmarksButton, new Avalonia.Interactivity.RoutedEventArgs());
                return;
            }
            if(visible.Length==1){await epubBookmarks.DeleteAsync(doc.Path,visible[0].Id,token);await ReadEpubBookmarksAsync(token);return;}
            if(await EpubView.CaptureDetailedPositionAsync(token) is not { } position)return;
            var percent = EpubView.BookmarkPercentAt(EpubView.CurrentBookPage);
            var name = percent is { } progress ? $"{progress:0.##}%" : "书签";
            var added=await epubBookmarks.AddAsync(doc.Path,new(position,EpubBookmarkSource,name,percent),token);
            await ReadEpubBookmarksAsync(token,added.Bookmark.Id,added.Bookmark.Id);
        });
    }
    private async void BackfillEpubBookmarkProgress()
    {
        if (epubProgressSaving || epubBookmarksBusy || !epubBookmarksLoaded || EpubView.TotalPages is not > 0
            || epubBookmarksDocument is not { } document || officeCancellation is not { } lifetime) return;
        var source = EpubBookmarkSource;
        Dictionary<Guid,(EpubBookmarkAnchor Expected,EpubBookmarkAnchor Updated)>? changes = null;
        foreach (var bookmark in epubBookmarksPanel.Items)
        {
            if (epubProgressAttempted.GetValueOrDefault(bookmark.Id) == bookmark.Anchor || bookmark.Anchor.Source != source
                || bookmark.Anchor.RecordedPercent() is not null || !CanOpenEpubBookmark(bookmark)) continue;
            if (EpubView.BookmarkPercentAt(EpubView.PageNumberForBookmark(bookmark.Id)) is { } progress)
                (changes ??= []).Add(bookmark.Id,(bookmark.Anchor, bookmark.Anchor with { Percent = progress }));
        }
        if (changes is null || !EpubView.EnsureSourceCurrent()) return;
        foreach (var (id, change) in changes) epubProgressAttempted[id]=change.Expected;
        var operation=epubProgressWork.Begin(lifetime.Token);
        epubProgressSaving=true;
        try
        {
            var updated = await epubBookmarks.SaveProgressAsync(document.Path,changes,operation.Token);
            if (!epubProgressWork.CanPublish(operation) || updated.Length == 0) return;
            foreach (var id in updated)
                if (changes[id].Updated.Percent is { } progress) epubProgressSaved[id]=progress;
            EpubProgressSaved?.Invoke();
        }
        catch (OperationCanceledException) when (operation.Token.IsCancellationRequested) { }
        catch (Exception error) { System.Diagnostics.Trace.WriteLine("Bookmark progress: "+error.Message); }
        finally
        {
            var current = epubProgressWork.IsCurrent(operation);
            epubProgressWork.Complete(operation);
            if (current) { epubProgressSaving=false; BackfillEpubBookmarkProgress(); }
        }
    }

    private async Task RunEpubBookmarkAsync(Func<CancellationToken,Task> work)
    {
        if(epubBookmarksBusy||epubBookmarksDocument is not { } doc)return;
        var operation=epubBookmarkOperations.Begin(officeCancellation?.Token??default);epubBookmarksBusy=true;epubBookmarksPanel.SetBusy(true);
        try{await work(operation.Token);}
        catch(OperationCanceledException){}
        catch(Exception error){if(epubBookmarkOperations.CanPublish(operation))epubBookmarksPanel.SetNotice("书签操作未完成，原记录已保留："+error.Message);}
        finally
        {
            if(epubBookmarkOperations.IsCurrent(operation)&&ReferenceEquals(doc,epubBookmarksDocument))
            {epubBookmarksBusy=false;epubBookmarksPanel.SetBusy(false);UpdateEpubBookmarks();}
            epubBookmarkOperations.Complete(operation);
        }
    }
}
