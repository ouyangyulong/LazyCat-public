using LazyCat.Core;
using Avalonia.Threading;

namespace LazyCat;

public partial class MainWindow
{
    private readonly Dictionary<Avalonia.Controls.Control,bool> unlockedReadingButtons=new();
    private DispatcherTimer? turnNoticeTimer;
    private ReaderInteractionState ReaderInteraction => archiveMemberEditInProgress
        ? new(Turning: true, Formatting: true) : ActiveReaderSession?.Interaction ?? default;
    internal bool CanLeaveReader=>ReaderInteraction.CanLeave;
    private bool CanCloseReaderWindow=>CanLeaveReader||ActiveReaderSession?.HasPendingPageTurn==true;
    private void UpdateDirectTurnNotice()
    {
        var reader = ActiveReaderSession;
        var readingDirectly = !IsContinuousReader && !pageTurnAnimationEnabled && reader?.NavigationUnit == ReaderNavigationUnit.Page;
        if (!readingDirectly)
        {
            turnNoticeTimer?.Stop();
            SetTurnNoticeVisible(false);
            return;
        }
        var turning = reader?.HasPendingPageTurn == true;
        if (!turning)
        {
            if (turnNoticeTimer?.IsEnabled != true) SetTurnNoticeVisible(false);
            return;
        }
        if (LazyCatTurnNotice.IsVisible) return;
        SetTurnNoticeVisible(true);
        if (turnNoticeTimer is null)
        {
            turnNoticeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
            turnNoticeTimer.Tick += (_, _) =>
            {
                turnNoticeTimer.Stop();
                UpdateDirectTurnNotice();
            };
        }
        turnNoticeTimer.Start();
    }

    private void SetTurnNoticeVisible(bool visible)
    {
        if (LazyCatTurnNotice.IsVisible == visible) return;
        LazyCatTurnNotice.IsVisible = visible;
        UpdateSearchStatusVisibility();
    }

    private void UpdateReaderInteraction()
    {
        var state=ReaderInteraction;
        UpdateDirectTurnNotice();
        foreach (var entry in new Avalonia.Controls.Control[] { SidebarFilesButton, SidebarContentsButton, SidebarBookmarksButton, SidebarPropertiesButton, SidebarThemeButton, SidebarSettingsButton, SidebarExpandButton, SidebarPinButton, PropertiesPinButton })
            entry.IsHitTestVisible = state.CanChangeLayout;
        OpenFileMenu.IsEnabled=OpenFolderMenu.IsEnabled=RecentFilesMenu.IsEnabled=state.CanLeave;
        OpenFileButton.IsHitTestVisible=state.CanLeave;
        ExitMenu.IsEnabled=CanCloseReaderWindow;
        DocumentContentsTree.IsHitTestVisible=state.CanNavigate;
        BookmarkManagerMenu.IsEnabled = state.CanNavigate;
        textBookmarksPanel.IsHitTestVisible=epubBookmarksPanel.IsHitTestVisible=pdfBookmarksPanel.IsHitTestVisible=state.CanNavigate;
        TextBookmarkButton.IsHitTestVisible=state.CanNavigate;
        FolderTree.IsHitTestVisible=FileList.IsHitTestVisible=CurrentPath.IsHitTestVisible=state.CanLeave;
        FolderViewMenu.IsEnabled&=state.CanLeave;
        ParentFolderButton.IsHitTestVisible=BackFolderButton.IsHitTestVisible=ForwardFolderButton.IsHitTestVisible=state.CanLeave;
        RefreshFolderButton.IsHitTestVisible=state.CanLeave;RefreshMenu.IsEnabled&=state.CanLeave;
        PageLayoutButton.IsHitTestVisible=state.CanChangeLayout;PageLayoutMenu.IsEnabled&=state.CanChangeLayout;
        PageJumpInput.IsReadOnly=!state.CanNavigate;PageJumpInput.IsHitTestVisible=state.CanNavigate;PageJumpButton.IsHitTestVisible=state.CanNavigate;
        FirstPageButton.IsHitTestVisible=LastPageButton.IsHitTestVisible=state.CanNavigate;
        PreviousPageMenu.IsEnabled&=state.CanTurn;NextPageMenu.IsEnabled&=state.CanTurn;
        ZoomPercentInput.IsReadOnly=!state.CanChangeLayout;ZoomPercentInput.IsHitTestVisible=state.CanChangeLayout;ZoomPresetButton.IsHitTestVisible=state.CanChangeLayout;
        // Keep genuine unavailable controls dimmed and available controls normal.
        // Input admission is independent; never brighten an already disabled
        // first-page button merely because the reader has acquired a lock.
        foreach(var button in new Avalonia.Controls.Control[]{TextBookmarkButton,PageLayoutButton,
            FirstPageButton,LastPageButton,PageJumpButton,OpenFileButton,ParentFolderButton,BackFolderButton,ForwardFolderButton,RefreshFolderButton,ZoomPresetButton})
        {
            if(state.Turning||state.Formatting)
            {if(unlockedReadingButtons.TryGetValue(button,out var enabled))button.IsEnabled=enabled;}
            else unlockedReadingButtons[button]=button.IsEnabled;
        }
    }
}
