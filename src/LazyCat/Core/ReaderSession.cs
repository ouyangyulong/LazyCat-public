namespace LazyCat.Core;

[Flags]
public enum ReaderCapabilities
{
    None=0, PageNavigation=1, DoublePage=2, ReadingDirection=4, FitZoom=8,
    TextSize=16, Rotation=32, AutoPlay=64, Search=128, Contents=256,
    Bookmarks=512, TextAppearance=1024, SurfaceZoom=2048, FitWindow=4096, TextSelection=8192
}
public enum ReaderNavigationUnit { Page, Chapter, Sheet, Canvas }

// Format adapters supply live state and commands. No layout engine, UI control
// or universal page/character position is imposed by this contract.
public interface IReaderSession
{
    ContentLocation? Source { get; }
    ReaderCapabilities Capabilities { get; }
    ReaderNavigationUnit NavigationUnit { get; }
    bool CanPrevious { get; }
    bool CanNext { get; }
    bool HasPendingPageTurn => false;
    ReaderInteractionState Interaction=>default;
    ReadingDirectionPolicy? Direction=>null;
    ReadingPageSettings PageSettings=>new(ReadingSettingsKind.Unavailable);
    bool VerticalText=>false;
    void Move(int direction);
    void MoveFromPointer(int direction)=>Move(direction);
    void First();
    void Last();
    Task WaitForLayoutAsync(CancellationToken token=default)=>Task.CompletedTask;
    void Focus();
    void Close();
}

public sealed class ReaderSessionAdapter(Func<ContentLocation?> source,Func<ReaderCapabilities> capabilities,
    ReaderNavigationUnit unit,Func<bool> canPrevious,Func<bool> canNext,Action<int> move,
    Action first,Action last,Action focus,Action close,Action<int>? pointerMove=null,Func<ReaderInteractionState>? interaction=null,Func<ReadingDirectionPolicy?>? directionPolicy=null,Func<bool>? verticalText=null,Func<CancellationToken,Task>? waitForLayout=null,
    Func<bool>? hasPendingPageTurn=null, Func<ReadingPageSettings>? pageSettings=null) : IReaderSession
{
    public ContentLocation? Source=>source();
    public ReaderCapabilities Capabilities=>capabilities();
    public ReaderNavigationUnit NavigationUnit=>unit;
    public bool CanPrevious=>Interaction.CanTurn&&canPrevious();
    public bool CanNext=>Interaction.CanTurn&&canNext();
    public bool HasPendingPageTurn=>hasPendingPageTurn?.Invoke()??false;
    public ReaderInteractionState Interaction=>interaction?.Invoke()??default;
    public ReadingDirectionPolicy? Direction=>directionPolicy?.Invoke();
    public ReadingPageSettings PageSettings=>pageSettings?.Invoke()??new(ReadingSettingsKind.Unavailable);
    public bool VerticalText=>verticalText?.Invoke()??false;
    public void Move(int direction) { if(direction!=0&&Interaction.CanTurn)move(direction); }
    public void MoveFromPointer(int direction) { if(direction!=0&&Interaction.CanTurn)(pointerMove??move)(direction); }
    public void First(){if(Interaction.CanNavigate)first();}
    public void Last(){if(Interaction.CanNavigate)last();}
    public Task WaitForLayoutAsync(CancellationToken token=default)=>waitForLayout?.Invoke(token)??Task.CompletedTask;
    public void Focus()=>focus();
    // User leave admission belongs to the host. Forced lifecycle cleanup must run.
    public void Close()=>close();
}
