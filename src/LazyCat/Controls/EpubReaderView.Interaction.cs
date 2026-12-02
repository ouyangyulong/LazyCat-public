using LazyCat.Core;

namespace LazyCat.Controls;

public sealed partial class EpubReaderView
{
    private bool editingAppearance,formatting;
    private object? navigationInputOwner;
    private bool navigationExecuting;
    private int formatRevision;
    public ReaderInteractionState Interaction=>new(turnCompletion is not null||turnBusy||navigationInputOwner is not null,editingAppearance||formatting||navigationInputOwner is not null);
    public Task WaitForLayoutAsync(CancellationToken token=default)=>layoutTransition.WaitAsync(token);
    public void BeginAppearanceEdit()
    {if(Interaction.CanNavigate){editingAppearance=true;ViewChanged?.Invoke();}}
    public void EndAppearanceEdit()
    {if(editingAppearance){editingAppearance=false;ViewChanged?.Invoke();}}
    private async Task SettleFormattingAsync(Task work,int revision)
    {
        try{await work;}
        finally{if(revision==formatRevision){formatting=false;ScheduleBookPrefetch();ViewChanged?.Invoke();}}
    }
    private void ResetInteraction(){formatRevision++;formatting=false;editingAppearance=false;navigationInputOwner=null;navigationExecuting=false;}
}
