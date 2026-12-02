using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using LazyCat.Core;

namespace LazyCat;

public partial class MainWindow
{
    private readonly LatestOperationScope readerFocusWork=new();
    private sealed record ReaderFocusRequest(IReaderSession Session,ContentLocation? Source,object? Document,
        IInputElement? Origin,LatestOperationScope.Operation Operation);
    private object? ReaderFocusDocument => IsEpub ? EpubView.Document : IsText ? TextView.Document : officePages;
    private ReaderFocusRequest? CaptureReaderFocus()=>ActiveReaderSession is { } session
        ?new(session,session.Source,ReaderFocusDocument,FocusManager?.GetFocusedElement(),readerFocusWork.Begin(windowCancellation.Token)):null;
    private async Task RunReaderCommandAsync(Func<Task> command, Control? focusBeforeDisabling = null)
    {
        var request=CaptureReaderFocus();
        try
        {
            // Disabling the focused launcher can send focus to another toolbar
            // control before the command completes. Hand off focus first.
            if (request is not null && IsActive && focusBeforeDisabling?.IsFocused == true)
                request.Session.Focus();
            await command();
        }
        finally{await RestoreReaderFocusAsync(request);}
    }
    private async Task ShowFileDetailsDialogAsync(Window dialog)
    {
        var request = CaptureReaderFocus();
        try { await dialog.ShowDialog(this); }
        finally { await RestoreReaderFocusAsync(request, afterDialog: true); }
    }

    private void FocusReturnedFileList()
    {
        var previous = FocusManager?.GetFocusedElement();
        var request = directoryRequest;
        FocusFileList();
        // Hiding the reader and updating its footer can defer focus restoration.
        // Retry after layout if focus is still at the old target or was lost.
        Dispatcher.UIThread.Post(() =>
        {
            if (windowCancellation.IsCancellationRequested || request != directoryRequest || ImageViewer.IsVisible
                || !FileList.IsEffectivelyVisible || PlaybackMenuOpen) return;
            var current = FocusManager?.GetFocusedElement();
            if (FileList.IsKeyboardFocusWithin || current is null || ReferenceEquals(current, previous)
                || current is Control { IsEffectivelyVisible: false }) FocusFileList();
        }, DispatcherPriority.Loaded);

        void FocusFileList()
        {
            RestoreWindowKeyboardFocus();
            FileList.Focus();
        }
    }

    private void RestoreWindowKeyboardFocus()
    {
        // A native preview can still own Win32 keyboard focus even when
        // Avalonia reports that its managed file grid has focus.
        if (OperatingSystem.IsWindows() && TryGetPlatformHandle() is { Handle: var window }
            && window != IntPtr.Zero && (GetForegroundWindow() == window || GetActiveWindow() == window) && GetFocus() != window)
            SetFocus(window);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr window);

    private async Task RestoreReaderFocusAsync(ReaderFocusRequest? request, bool afterDialog = false)
    {
        if(request is null)return;
        var operation=request.Operation;
        try
        {
            await request.Session.WaitForLayoutAsync(operation.Token);
            // Popup close/focus restoration runs after its Click handler. Wait
            // for that handoff, rather than racing it with a synchronous Focus.
            await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background,operation.Token);
            readerFocusWork.ThrowIfNotCurrent(operation);
            if (!CanRestore() || !CanMoveFocus()) return;
            if (!IsActive)
            {
                // Settings and other owned windows can close before the reader
                // becomes active again. Keep the pending handoff without stealing focus.
                var activation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OwnerActivated(object? sender, EventArgs args) => activation.TrySetResult();
                Activated += OwnerActivated;
                try
                {
                    if (afterDialog) Activate();
                    if (!IsActive) await activation.Task.WaitAsync(operation.Token);
                }
                finally { Activated -= OwnerActivated; }
                await Dispatcher.UIThread.InvokeAsync(()=>{},DispatcherPriority.Background,operation.Token);
                readerFocusWork.ThrowIfNotCurrent(operation);
            }
            if (IsActive && CanRestore() && CanMoveFocus()) request.Session.Focus();
        }
        catch(OperationCanceledException){}
        catch(Exception error){System.Diagnostics.Trace.WriteLine("Reader focus handoff: "+error.Message);}
        finally{readerFocusWork.Complete(operation);}

        bool CanRestore() => IsVisible && !PlaybackMenuOpen && !fileOperationBusy && !fileOperationDialogOpen
            && pagePress is null && sidebarSettingsWindow is not { IsVisible: true }
            && ReferenceEquals(ActiveReaderSession, request.Session) && request.Session.Source == request.Source
            && ReferenceEquals(ReaderFocusDocument, request.Document) && (afterDialog || request.Session.Interaction.CanNavigate);

        // Preserve focus when the user moves to an editor during reflow.
        bool CanMoveFocus() => afterDialog || FocusManager?.GetFocusedElement() is not { } current
            || ReferenceEquals(current, request.Origin) || ReaderArea.IsKeyboardFocusWithin;
    }
}
