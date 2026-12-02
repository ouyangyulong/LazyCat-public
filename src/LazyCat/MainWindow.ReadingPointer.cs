using Avalonia;
using Avalonia.Input;
using LazyCat.Controls;
using LazyCat.Core;

namespace LazyCat;

public partial class MainWindow
{
    private IReaderSession? pressedReader;
    private ContentLocation? pressedReaderSource;
    private bool ReadingPointerIsCurrent=>pressedReader is not null&&ReferenceEquals(ActiveReaderSession,pressedReader)
        &&pressedReader.Source==pressedReaderSource&&pressedPageRequest==pageRequest;

    private bool BeginReadingPointer(Point position,MouseButton button,bool focus=true)
    {
        CancelReadingPan();
        if(DismissReadingContextMenu()||fileOperationBusy||fileOperationDialogOpen||windowCancellation.IsCancellationRequested
            ||sidebarSettingsWindow is {IsVisible:true}||button is not (MouseButton.Left or MouseButton.Right)
            ||IsContinuousReader&&(button!=MouseButton.Right||IsFixedPageStrip&&!HasEditableArchivePageStrip&&!CanSelectPageText)||ActiveReaderSession is not { } session||(!session.Capabilities.HasFlag(ReaderCapabilities.PageNavigation)&&!IsMarkdown)||!session.Interaction.CanTurn)return false;
        if (!session.Interaction.CanNavigate && IsContinuousReader) return false;
        pressedReader=session;pressedReaderSource=session.Source;
        // Native controls already own the OS focus. Moving it to their Avalonia
        // host emits blur and cancels the native press before its release arrives.
        if(focus)session.Focus();pagePress=position;pageButton=button;pressedPageRequest=pageRequest;
        pagePressTimestamp=System.Diagnostics.Stopwatch.GetTimestamp();
        if(button==MouseButton.Right)
        {
            pageHoldCancellation=CancellationTokenSource.CreateLinkedTokenSource(windowCancellation.Token);
            _=OpenReadingContextAfterHoldAsync(pageHoldCancellation.Token,pressedPageRequest);
        }
        return true;
    }
    private void MoveReadingPointer(Point position)
    {
        if(pagePress is not { } start||!PagePointerMoved(start,position))return;
        pageDragged=true;pageHoldCancellation?.Cancel();HideReadingHoldFeedback();
    }
    private bool EndReadingPointer(Point position,MouseButton button,bool eligible=true)
    {
        var start=pagePress;
        var valid=eligible&&start is not null&&button==pageButton&&!pageDragged&&ReadingPointerIsCurrent
            &&!PagePointerMoved(start.Value,position)&&new Rect(ReaderArea.Bounds.Size).Contains(position);
        var held=button==MouseButton.Right&&System.Diagnostics.Stopwatch.GetElapsedTime(pagePressTimestamp).TotalMilliseconds>=ReadingContextHoldMilliseconds;
        CancelReadingPan();
        if(!valid)return start is not null;
        if(held)
        {
            if(ReadingOperationTarget(start) is { } target)ShowFileContextMenuAt(ReaderArea,target,start);
        }
        else if (!IsContinuousReader)
        {
            // The session adapter maps physical buttons through its effective direction.
            ActiveReaderSession!.MoveFromPointer(button==MouseButton.Left?1:-1);
        }
        return true;
    }
    private void HandleNativeReadingPointer(ReadingPointerPhase phase,Point position,MouseButton button)
    {
        if (sidebarSettingsWindow is { IsVisible: true })
        {
            if (phase == ReadingPointerPhase.Pressed) ShowSettingsCloseHint();
            return;
        }
        if(phase==ReadingPointerPhase.Canceled){CancelReadingPan();return;}
        if(phase==ReadingPointerPhase.Pressed)BeginReadingPointer(position,button,focus:false);
        else if(phase==ReadingPointerPhase.Moved)MoveReadingPointer(position);
        else if(phase==ReadingPointerPhase.Released)EndReadingPointer(position,button);
    }
}
