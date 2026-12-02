using Avalonia.Controls;
using Avalonia.Input;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    public Func<bool>? FocusRestoreAllowed {get;set;}
    public void FocusReading()
    {
        // Keep both managed focus tracking and the native responder current;
        // the latter can be lost when a focused native leaf is temporarily hidden.
        var leaves=VisibleLeaves();
        var target=leaves.Select(leaf=>leaf.Web).FirstOrDefault(web=>web.IsKeyboardFocusWithin)??engine?.Value;
        if(ready&&target is not null&&!Services.MacWebPageSnapshot.IsContentHidden(target))
        {
            try{if(Services.ReadingWebViewEnvironment.FocusReading(target))return;}
            catch(Exception error){System.Diagnostics.Trace.WriteLine("Native reading focus: "+error.Message);}
        }
        Focus();
    }
    private IInputElement? ReaderFocusOrigin()=>IsKeyboardFocusWithin?TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement():null;
    private void RestoreTurnFocus(IInputElement? origin)
    {
        if(origin is null||Document is null||TopLevel.GetTopLevel(this) is not Window {IsActive:true} window
            ||KeyboardInputAllowed?.Invoke()==false||FocusRestoreAllowed?.Invoke()==false)return;
        var current=window.FocusManager?.GetFocusedElement();
        if(current is null||ReferenceEquals(current,origin)||IsKeyboardFocusWithin)FocusReading();
    }
}
