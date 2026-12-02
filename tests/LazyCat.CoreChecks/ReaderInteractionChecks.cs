using LazyCat.Core;

internal static class ReaderInteractionChecks
{
    public static void Run()
    {
        ReaderInteractionState state=new(Turning:true);var turns=0;var jumps=0;
        IReaderSession session=new ReaderSessionAdapter(()=>null,()=>ReaderCapabilities.PageNavigation,ReaderNavigationUnit.Page,
            ()=>true,()=>true,_=>turns++,()=>jumps++,()=>jumps++,()=>{},()=>{},interaction:()=>state);
        session.Move(1);session.MoveFromPointer(-1);session.First();session.Last();
        Require(turns==2&&jumps==0&&!state.CanAdjustAppearance&&!state.CanChangeLayout&&!state.CanLeave,
            "Continuous turns accept more relative commands while rejecting layout, appearance, absolute navigation and leave");
        state=new(Formatting:true);session.Move(1);session.MoveFromPointer(-1);session.First();session.Last();
        Require(turns==2&&jumps==0&&!session.CanPrevious&&!session.CanNext&&state.CanAdjustAppearance&&!state.CanLeave,
            "Appearance editing accepts further edits without accepting page or leave commands");
        state=default;session.Move(1);session.First();session.Last();
        Require(turns==3&&jumps==2&&state.CanLeave&&state.CanChangeLayout,
            "Completing foreground work restores commands without replaying rejected input");
    }
    private static void Require(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
}
