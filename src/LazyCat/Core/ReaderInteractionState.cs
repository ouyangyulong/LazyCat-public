namespace LazyCat.Core;

// A snapshot of existing foreground work, not another scheduler. Repeated page
// turns and appearance edits retain their own queues; conflicting input is rejected.
public readonly record struct ReaderInteractionState(bool Turning=false,bool Formatting=false)
{
    public bool CanTurn=>!Formatting;
    public bool CanAdjustAppearance=>!Turning;
    public bool CanNavigate=>!Turning&&!Formatting;
    public bool CanChangeLayout=>CanNavigate;
    public bool CanLeave=>CanNavigate;
}
