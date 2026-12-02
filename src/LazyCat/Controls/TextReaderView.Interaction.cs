using LazyCat.Core;

namespace LazyCat.Controls;

public sealed partial class TextReaderView
{
    private bool editingAppearance,formatting;
    private int formatRevision;
    private Task layoutTransition=Task.CompletedTask;
    public Task WaitForLayoutAsync(CancellationToken token=default)=>layoutTransition.WaitAsync(token);
    public ReaderInteractionState Interaction=>new(textTurnCompletion is not null,editingAppearance||formatting);
    public void BeginAppearanceEdit()
    {
        if(!Interaction.CanNavigate)return;
        editingAppearance=true;Surface.BeginAppearanceEdit();ViewChanged?.Invoke();
    }
    public void EndAppearanceEdit()
    {
        if(!editingAppearance)return;
        Surface.EndAppearanceEdit();editingAppearance=false;TrackFormatting();
    }
    private void TrackFormatting(Task? preceding = null)
    {
        if(Document is null)return;
        formatting=true;var revision=++formatRevision;var document=Document;
        layoutTransition=SettleFormattingAsync(document,revision,preceding);ViewChanged?.Invoke();
    }
    private async Task SettleFormattingAsync(LazyCat.Services.TextDocument document,int revision,Task? preceding)
    {
        try
        {
            if (preceding is not null) await preceding;
            if (ReferenceEquals(Document,document)) await Surface.PreparePagesAsync();
        }
        catch(OperationCanceledException){}
        catch(Exception error){if(revision==formatRevision&&ReferenceEquals(Document,document))Notice?.Invoke("文字排版未完成："+error.Message);}
        finally{if(revision==formatRevision&&ReferenceEquals(Document,document)){formatting=false;ViewChanged?.Invoke();}}
    }
    private void ResetInteraction(){formatRevision++;formatting=false;editingAppearance=false;}
}
