using LazyCat.Core;
using LazyCat.Services;

namespace LazyCat;

public partial class MainWindow
{
    private IReaderSession? textSession,epubSession,sheetSession,pageSession,markdownSession;
    private IReaderSession TextSession=>textSession??=new ReaderSessionAdapter(()=>officeOriginal,
        ()=>ReaderCapabilities.PageNavigation|ReaderCapabilities.TextSize|ReaderCapabilities.Search|ReaderCapabilities.Bookmarks|ReaderCapabilities.TextAppearance|ReaderCapabilities.TextSelection
            |(TextView.Continuous ? ReaderCapabilities.None : ReaderCapabilities.DoublePage),
        ReaderNavigationUnit.Page,()=>TextView.Surface.CanTurnPrevious,()=>TextView.Surface.CanTurnNext,
        direction=>{_=TextView.TurnAsync(direction);},()=>{_=TextView.JumpAsync(0);},()=>{_=TextView.JumpAsync(100);},
        ()=>{TextView.Surface.Focus();},()=>{TextView.IsVisible=false;TextView.Clear();},pointerMove:direction=>{_=TextView.TurnPhysicalAsync(direction);},interaction:()=>TextView.Interaction,directionPolicy:()=>TextView.Direction,
        verticalText:()=>!TextView.Continuous&&TextView.Surface.Appearance.Vertical,waitForLayout:TextView.WaitForLayoutAsync,
        hasPendingPageTurn:()=>TextView.HasPendingPageTurn,
        pageSettings:()=>new(ReadingSettingsKind.FlowingText));
    private IReaderSession EpubSession=>epubSession??=new ReaderSessionAdapter(()=>officeOriginal,
        ()=>ReaderCapabilities.PageNavigation|ReaderCapabilities.Contents|ReaderCapabilities.TextAppearance|ReaderCapabilities.Search|ReaderCapabilities.TextSelection
            |(!EpubView.Continuous&&EpubView.CanUseDouble?ReaderCapabilities.DoublePage:ReaderCapabilities.None),
        ReaderNavigationUnit.Page,()=>EpubView.CanTurnPrevious,
        ()=>EpubView.CanTurnNext,
        direction=>{_=EpubView.TurnAsync(direction);},
        ()=>{_=EpubView.FirstPageAsync();},()=>{_=EpubView.LastPageAsync();},
        ()=>{EpubView.FocusReading();},()=>{CloseWebFind(restoreFocus:false);EpubView.IsVisible=false;EpubView.Clear();},direction=>{_=EpubView.TurnFromPointerAsync(EpubView.Direction.LogicalFromPhysical(direction));},()=>EpubView.Interaction,directionPolicy:()=>EpubView.Direction,verticalText:()=>!EpubView.Continuous&&EpubView.Appearance.Vertical,
        waitForLayout:EpubView.WaitForLayoutAsync,
        hasPendingPageTurn:()=>EpubView.HasPendingPageTurn,
        pageSettings:()=>EpubView.Document is { } document ? EpubPageSettings(document) : new(ReadingSettingsKind.Unavailable));
    private IReaderSession SheetSession=>sheetSession??=new ReaderSessionAdapter(()=>officeOriginal,
        ()=>ReaderCapabilities.SurfaceZoom|ReaderCapabilities.TextSelection,ReaderNavigationUnit.Sheet,()=>false,()=>false,_=>{},()=>{},()=>{},
        ()=>{SpreadsheetView.Surface.Focus();},()=>{SpreadsheetView.IsVisible=false;SpreadsheetView.Clear();});
    private IReaderSession PageSession=>pageSession??=new ReaderSessionAdapter(()=>officeOriginal??reading.Current?.Location,
        ()=>IsFixedPageStrip ? ReaderCapabilities.PageNavigation|ReaderCapabilities.DoublePage|ReaderCapabilities.ReadingDirection
            |(IsPdf ? ReaderCapabilities.Bookmarks : ReaderCapabilities.None)
            |(CanSelectPageText ? ReaderCapabilities.TextSelection : ReaderCapabilities.None)
            : IsStaticMediaReading?ReaderCapabilities.PageNavigation|ReaderCapabilities.ReadingDirection|ReaderCapabilities.FitWindow
            :IsMediaReading?ReaderCapabilities.PageNavigation|ReaderCapabilities.DoublePage|ReaderCapabilities.ReadingDirection
            :ReaderCapabilities.PageNavigation|ReaderCapabilities.DoublePage
            |ReaderCapabilities.ReadingDirection|ReaderCapabilities.FitZoom|ReaderCapabilities.Rotation
            |(PlaybackImageView?ReaderCapabilities.AutoPlay:ReaderCapabilities.None)
            |(IsPdf ? ReaderCapabilities.Bookmarks : ReaderCapabilities.None)
            |(CanSelectPageText ? ReaderCapabilities.TextSelection : ReaderCapabilities.None),
        ReaderNavigationUnit.Page,()=>reading.CanMovePrevious,()=>reading.CanMoveNext,
        MoveImagePages,()=>GoToReadingPage(0),()=>GoToReadingPage(reading.Pages.Count-1),
        ()=>{ReaderArea.Focus();},CancelPageLoad,MovePhysical,()=>new(HasPendingImageTurn, archiveMemberEditInProgress),
        hasPendingPageTurn:()=>HasPendingImageTurn,
        pageSettings:()=>new(!IsMediaReading && !IsStaticMediaReading && reading.Current is { } page && CanUsePageStrip(page)
            ? ReadingSettingsKind.FixedPages : ReadingSettingsKind.Unavailable));
    private bool HasPendingImageTurn=>pageTurnPending||turnWaitingForQuiet||PageTurnEffect.IsVisible;
    private IReaderSession MarkdownSession => markdownSession ??= new ReaderSessionAdapter(() => officeOriginal,
        () => ReaderCapabilities.Contents | ReaderCapabilities.DoublePage | ReaderCapabilities.Search | ReaderCapabilities.TextSelection, ReaderNavigationUnit.Canvas, () => false, () => false, _ => { },
        () => { }, () => { }, MarkdownView.FocusReading, () => { CloseWebFind(restoreFocus: false); MarkdownView.IsVisible = false; MarkdownView.Clear(); });
    private IReaderSession? ActiveReaderSession=>IsEpub?EpubSession:IsText?TextSession:IsSpreadsheet?SheetSession:IsMarkdown?MarkdownSession
        :ImageViewer.IsVisible?PageSession:null;
    private static ReadingPageSettings EpubPageSettings(EpubDocument document) => new(
        document.HasReflowableReadingContent ? ReadingSettingsKind.FlowingText : ReadingSettingsKind.FixedBook,
        document.PageList.Any(marker => !string.IsNullOrWhiteSpace(marker.SourcePageLabel)));

    private void UpdateReadingConstraint(IReaderSession? session)
    {
        const string semanticNotice = "若书籍未使用规范化语义标记，可能会影响部分内容的阅读体验";
        var document = IsEpub ? EpubView.Document : null;
        var notice = document?.ReadingConstraintNotice;
        if (document?.HasReflowableReadingContent == true)
            notice = string.IsNullOrEmpty(notice) ? semanticNotice : notice + "\n" + semanticNotice;

        PropertiesPanel.SetReadingConstraint(session?.Source, notice);
    }

    // Common capability-to-menu mapping. Format-specific state, labels and
    // page/section counters remain in their adapters.
    private void ApplyReaderCapabilities(IReaderSession session)
    {
        var features=session.Capabilities;
        PreviousPageMenu.IsEnabled=FirstPageButton.IsEnabled=session.CanPrevious;
        NextPageMenu.IsEnabled=LastPageButton.IsEnabled=session.CanNext;
        PageLayoutButton.IsEnabled=PageLayoutMenu.IsEnabled=features.HasFlag(ReaderCapabilities.DoublePage);
        ReadingDirectionMenu.IsEnabled=features.HasFlag(ReaderCapabilities.ReadingDirection);
        if(session.Direction is { } direction)
        {
            ReadingDirectionMenu.IsEnabled&=!direction.IsLocked;
            NextShortcutText.Text=direction.SpineRight?"← / 鼠标右键":"→ / 鼠标左键";
            PreviousShortcutText.Text=direction.SpineRight?"→ / 鼠标左键":"← / 鼠标右键";
        }
        FitHeightMenu.IsEnabled=FitWidthMenu.IsEnabled=FitMenu.IsEnabled=ActualSizeMenu.IsEnabled=features.HasFlag(ReaderCapabilities.FitZoom);
        FitMenu.IsEnabled|=features.HasFlag(ReaderCapabilities.FitWindow);
        var rotate=features.HasFlag(ReaderCapabilities.Rotation);
        RotateLeftMenu.IsEnabled=RotateRightMenu.IsEnabled=RotateHalfMenu.IsEnabled=rotate;
        RotateLeftButton.IsEnabled=RotateRightButton.IsEnabled=FlipHorizontalMenu.IsEnabled=FlipVerticalMenu.IsEnabled=ResetRotationMenu.IsEnabled=rotate;
    }
}
