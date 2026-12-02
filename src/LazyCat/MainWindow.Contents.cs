using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LazyCat.Services;
using LazyCat.Core;

namespace LazyCat;

public partial class MainWindow
{
    private OfficeDocumentPages? contentsDocument;
    private readonly ReadingLoadState contentsOperations = new();
    private Task? contentsLoading;
    private bool contentsLoaded;
    private ResourceLease<DocumentContentsItem[]>? contentsItems;
    private EpubDocument? contentsEpubDocument;
    private DocumentContentsItem? currentChapterItem;
    private (int Chapter, int? Page, int Revision, string? Target)? chapterMarkerPosition;
    private bool epubContentsVisible;

    // UI adapter: the shared tree has no dependency on PDF or EPUB parsers.
    public sealed class DocumentContentsItem : System.ComponentModel.INotifyPropertyChanged
    {
        private readonly ReadingNavigationNode<ReadingDestination> node;
        private DocumentContentsItem(ReadingNavigationNode<ReadingDestination> node)
        {this.node=node;Children=node.Children.Select(child=>new DocumentContentsItem(child)).ToArray();}
        public DocumentContentsItem(PdfChapter chapter):this(FromPdf(chapter)){}
        private static ReadingNavigationNode<ReadingDestination> FromPdf(PdfChapter chapter)=>new(chapter.Title,
            chapter.PageIndex is { } page?new ReadingDestination.Page(page):null,chapter.Children.Select(FromPdf).ToArray());
        private static ReadingNavigationNode<ReadingDestination> EpubNode(EpubChapter chapter)=>new(chapter.Title,
            string.IsNullOrEmpty(chapter.Target)?null:new ReadingDestination.Resource(chapter.Target),[]);
        private DocumentContentsItem(EpubChapter chapter)
        {node=EpubNode(chapter);sourcePage=chapter.SourcePageLabel;sourcePageEntry=chapter.SourcePageLabel is not null;Children=chapter.Children.Select(FromEpub).ToArray();}
        public static DocumentContentsItem FromEpub(EpubChapter chapter)=>new(chapter);
        public static DocumentContentsItem FromNode(ReadingNavigationNode<ReadingDestination> node) => new(node);
        public ReadingDestination? Target=>node.Target;
        public int? PageIndex=>(Target as ReadingDestination.Page)?.Index;
        public string Title=>node.Title;
        private string? dynamicPage;
        private string? sourcePage;
        private readonly bool sourcePageEntry;
        private ReadingTargetStatus status;
        public ReadingTargetStatus Status=>status;
        public void SetStatus(ReadingTargetStatus value)
        {if(status==value)return;status=value;PropertyChanged?.Invoke(this,new(nameof(Status)));PropertyChanged?.Invoke(this,new(nameof(Description)));}
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        // The source-page list already uses the authored label as its title. Its
        // right column maps that label to reading order instead of repeating it.
        public string PageNumber=>(sourcePageEntry?null:sourcePage)??dynamicPage??(PageIndex is { } page?(page+1).ToString():"");
        public void SetSourcePage(string? value)
        {if(sourcePage==value)return;sourcePage=value;PropertyChanged?.Invoke(this,new(nameof(PageNumber)));PropertyChanged?.Invoke(this,new(nameof(Description)));}
        public void SetPageNumber(string value)
        {if(dynamicPage==value)return;dynamicPage=value;PropertyChanged?.Invoke(this,new(nameof(PageNumber)));PropertyChanged?.Invoke(this,new(nameof(Description)));}
        public string Description=>Status!=ReadingTargetStatus.None?Title:PageIndex is { } page?$"{Title} · 第 {page+1} 页":sourcePage is not null?$"{Title} · 原书 {sourcePage} · 阅读页码 {dynamicPage}":Title;
        public IReadOnlyList<DocumentContentsItem> Children {get;}
        public bool IsExpanded
        {
            get => node.IsExpanded;
            set
            {
                if (node.IsExpanded == value) return;
                node.IsExpanded = value;
                PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
            }
        }
        internal bool IsSourcePageEntry => sourcePageEntry;
        private bool isCurrentChapter;
        public bool IsCurrentChapter
        {
            get => isCurrentChapter;
            internal set
            {
                if (isCurrentChapter == value) return;
                isCurrentChapter = value;
                PropertyChanged?.Invoke(this, new(nameof(IsCurrentChapter)));
            }
        }
    }

    private object? contentsPageIdentity;
    private int contentsPageRevision=int.MinValue;
    private void RefreshContentsPageNumbers()
    {
        if(!IsEpub||contentsItems is null)return;
        var identity=EpubView.PageNumbersIdentity;var revision=EpubView.PageNumbersRevision;
        if(ReferenceEquals(identity,contentsPageIdentity)&&revision==contentsPageRevision)return;
        contentsPageIdentity=identity;contentsPageRevision=revision;
        void Update(IEnumerable<DocumentContentsItem> items)
        {
            foreach(var item in items)
            {
                if(item.Target is ReadingDestination.Resource target)
                {
                    item.SetStatus(EpubView.StatusForTarget(target.Path));
                    item.SetSourcePage(EpubView.SourcePageLabelForTarget(target.Path));
                    item.SetPageNumber(EpubView.BookPageCountError is not null&&EpubView.CanNumberTarget(target.Path)?"—":ReadingPageNumbers.Label(EpubView.PageNumberForTarget(target.Path),EpubView.CanNumberTarget(target.Path)&&(identity is null||EpubView.ReferencePagesPending(target.Path))));
                }
                Update(item.Children);
            }
        }
        Update(contentsItems.Value);
    }
    private void RefreshCurrentEpubChapter(bool reveal = false)
    {
        if (!IsEpub || EpubView.Document is not { } document || EpubView.IsTurning || EpubView.IsRestoringPosition)
            return;
        if (contentsEpubDocument is not null && !ReferenceEquals(contentsEpubDocument, document))
        {
            ClearDocumentContents();
            _ = EnsureDocumentContentsAsync();
            return;
        }
        if (contentsItems is null || !ReferenceEquals(contentsEpubDocument, document)) return;

        var chapter = EpubView.ChapterIndex;
        var page = EpubView.DisplayPageNumbers.First;
        var contentsTarget = EpubView.ContinuousContentsTarget;
        var position = (chapter, page, EpubView.PageNumbersRevision, contentsTarget);
        if (!reveal && chapterMarkerPosition == position) return;
        chapterMarkerPosition = position;

        DocumentContentsItem? match = null;
        var ancestors = new List<DocumentContentsItem>();
        DocumentContentsItem[] path = [];
        var bestChapter = -1;
        var bestPage = -1;
        bool Match(IEnumerable<DocumentContentsItem> items)
        {
            foreach (var item in items)
            {
                if (item.IsSourcePageEntry) continue;
                if (item.Status != ReadingTargetStatus.Invalid && item.Target is ReadingDestination.Resource target)
                {
                    if (contentsTarget is not null && target.Path == contentsTarget)
                    {
                        match = item;
                        path = ancestors.ToArray();
                        return true;
                    }
                    var candidateChapter = document.IndexOf(target.Path);
                    var candidatePage = EpubView.PageNumberForTarget(target.Path);
                    if (candidateChapter >= 0 && candidateChapter <= chapter
                        && (candidateChapter < chapter || page is null || candidatePage is null || candidatePage <= page))
                    {
                        var rank = candidatePage ?? -1;
                        if (match is null || candidateChapter > bestChapter || candidateChapter == bestChapter && rank > bestPage)
                        {
                            match = item;
                            bestChapter = candidateChapter;
                            bestPage = rank;
                            path = ancestors.ToArray();
                        }
                    }
                }
                ancestors.Add(item);
                var foundTarget = Match(item.Children);
                ancestors.RemoveAt(ancestors.Count - 1);
                if (foundTarget) return true;
            }
            return false;
        }
        Match(contentsItems.Value);
        var changed = !ReferenceEquals(currentChapterItem, match);
        if (changed)
        {
            if (currentChapterItem is not null) currentChapterItem.IsCurrentChapter = false;
            currentChapterItem = match;
            if (match is not null) match.IsCurrentChapter = true;
        }
        if (match is null || !epubContentsVisible || !(changed || reveal)) return;
        foreach (var parent in path) parent.IsExpanded = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!epubContentsVisible || !ReferenceEquals(currentChapterItem, match)) return;
            DocumentContentsTree.GetVisualDescendants().OfType<TreeViewItem>()
                .FirstOrDefault(row => ReferenceEquals(row.DataContext, match))?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void ClearDocumentContents()
    {
        contentsOperations.Cancel();contentsPageIdentity=null;contentsPageRevision=int.MinValue;
        contentsEpubDocument = null; currentChapterItem = null; chapterMarkerPosition = null;
        contentsDocument = null; contentsLoading = null; contentsLoaded = false;
        DocumentContentsTree.ItemsSource = null; DocumentContentsTree.IsVisible = false;
        contentsItems?.Dispose();contentsItems=null;
        DocumentContentsNotice.IsVisible = false;
    }

    private Task EnsureDocumentContentsAsync()
    {
        if (IsMarkdown) return LoadMarkdownContentsAsync();
        if (IsEpub && EpubView.Document is { } epub)
        {
            if(DocumentContentsTree.ItemsSource is null)
            {
                var epubOperation=contentsOperations.Begin(officeCancellation?.Token??default,()=>IsEpub&&ReferenceEquals(EpubView.Document,epub),"正在读取目录…");
                ResourceLease<DocumentContentsItem[]>? prepared=null;
                try
                {
                    prepared=BuildContents(epub.Navigation,c=>c.Title,c=>c.Children,DocumentContentsItem.FromEpub,epubOperation.Token);
                    contentsOperations.Ready(epubOperation,epub.Navigation.Count==0?"此 EPUB 没有内置目录":"",()=>
                    {
                        contentsEpubDocument = epub;
                        contentsItems=prepared;prepared=null;DocumentContentsTree.ItemsSource=contentsItems!.Value;
                        DocumentContentsTree.IsVisible=epub.Navigation.Count>0;contentsPageRevision=int.MinValue;RefreshContentsPageNumbers();
                        RefreshCurrentEpubChapter();
                        DocumentContentsNotice.Text="此 EPUB 没有内置目录";DocumentContentsNotice.IsVisible=epub.Navigation.Count==0;
                    });
                }
                catch(Exception error)when(error is not OperationCanceledException)
                {contentsOperations.Failed(epubOperation,"目录暂不可用，切换标签后可重试。",true,()=>
                    {DocumentContentsNotice.Text=contentsOperations.Status.Message;DocumentContentsNotice.IsVisible=true;});
                    System.Diagnostics.Trace.WriteLine("EPUB contents: "+error.Message);}
                catch(OperationCanceledException){}
                finally{prepared?.Dispose();contentsOperations.Complete(epubOperation);}
            }
            return Task.CompletedTask;
        }
        if (!sidebarVisible || SidebarTabs.SelectedIndex != 1 || officePages is not { HasContents: true } pages)
            return Task.CompletedTask;
        if (ReferenceEquals(contentsDocument, pages))
        {
            if (contentsLoading is { IsCompleted: false } pending) return pending;
            if (contentsLoaded) return Task.CompletedTask;
        }
        contentsDocument = pages;
        var operation = contentsOperations.Begin(officeCancellation!.Token,()=>ReferenceEquals(officePages,pages),"正在读取目录…");
        contentsLoading = LoadDocumentContentsAsync(pages, operation);
        return contentsLoading;
    }

    private static ResourceLease<DocumentContentsItem[]> BuildContents<T>(IReadOnlyList<T> roots,Func<T,string> title,
        Func<T,IReadOnlyList<T>> children,Func<T,DocumentContentsItem> adapt,CancellationToken token)
    {
        long bytes=checked(64L+roots.Count*8L);
        var pending=new Stack<T>(roots);
        while(pending.TryPop(out var item))
        {
            token.ThrowIfCancellationRequested();
            var nested=children(item);bytes=checked(bytes+384L+title(item).Length*4L+nested.Count*24L);
            foreach(var child in nested)pending.Push(child);
        }
        token.ThrowIfCancellationRequested();
        return ResourceLease<DocumentContentsItem[]>.Create(()=>roots.Select(adapt).ToArray(),_=>{},"reading-contents",bytes);
    }

    private async Task LoadDocumentContentsAsync(OfficeDocumentPages pages, LatestOperationScope.Operation operation)
    {
        var token = operation.Token;
        var commit = new ReadingResultCommit(()=>contentsOperations.CanPublish(operation)&&ReferenceEquals(officePages,pages),token);
        DocumentContentsNotice.Text = contentsOperations.Status.Message; DocumentContentsNotice.IsVisible = true;
        ResourceLease<DocumentContentsItem[]>? prepared=null;
        try
        {
            prepared = await Task.Run(() => BuildContents(pages.ReadChapters(token),c=>c.Title,c=>c.Children,c=>new DocumentContentsItem(c),token), token);
            var items=prepared.Value;
            contentsOperations.Ready(operation,items.Length==0?(pages.IsPdf?"此 PDF 没有目录":"此文档没有目录"):"",()=>
            {
                var previous=contentsItems;contentsItems=prepared;prepared=null;
                DocumentContentsTree.ItemsSource = items;previous?.Dispose();
                DocumentContentsTree.IsVisible = items.Length > 0;
                DocumentContentsNotice.Text = pages.IsPdf ? "此 PDF 没有目录" : "此文档没有目录";
                DocumentContentsNotice.IsVisible = items.Length == 0;
                contentsLoaded = true;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!commit.CanCommit) return;
            contentsOperations.Failed(operation,"目录读取失败，切换标签后可重试。",true,()=>
            {DocumentContentsNotice.Text=contentsOperations.Status.Message;DocumentContentsNotice.IsVisible=true;});
            System.Diagnostics.Trace.WriteLine($"PDF contents: {error.Message}");
        }
        finally
        {
            prepared?.Dispose();
            if (contentsOperations.IsCurrent(operation)) contentsLoading = null;
            contentsOperations.Complete(operation);
        }
    }

    private void ContentsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, DocumentContentsTree) && DocumentContentsTree.SelectedItem is DocumentContentsItem item)
            NavigateToContentsItem(item);
    }

    private void ContentsRowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left && sender is Control { DataContext: DocumentContentsItem item })
            NavigateToContentsItem(item);
    }

    private void NavigateToContentsItem(DocumentContentsItem item)
    {
        if(!ReaderInteraction.CanNavigate)return;
        switch(item.Target)
        {
            case ReadingDestination.Resource target when IsEpub:
                _=RunReaderCommandAsync(()=>EpubView.NavigateTargetAsync(target.Path));break;
            case ReadingDestination.Resource target when IsMarkdown:
                _ = RunReaderCommandAsync(() => MarkdownView.NavigateAsync(target.Path, officeCancellation?.Token ?? default)); break;
            case ReadingDestination.Page target when !IsEpub && officePages is {HasContents:true}
                && target.Index>=0 && target.Index<reading.Pages.Count && target.Index!=reading.Index && ImageViewer.IsVisible:
                GoToReadingPage(target.Index);break;
        }
    }
}
