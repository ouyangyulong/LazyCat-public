using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LazyCat.Core;

namespace LazyCat.Controls;

public sealed partial class TextReaderView
{
    private readonly PageTurnOverlay textTurn=new(){IsVisible=false,IsHitTestVisible=false};
    private readonly Image textTurnUnderlay=new(){IsVisible=false,IsHitTestVisible=false,Stretch=Stretch.Fill};
    // A Canvas does not contribute snapshot dimensions to the paper's measurement.
    private readonly Canvas textTurnLayer=new(){IsHitTestVisible=false,ClipToBounds=true,UseLayoutRounding=false};
    private readonly PageTurnController textTurns = new();
    private readonly ReadingTurnQueue textTurnRequests=new();
    private TaskCompletionSource<bool>? textTurnCompletion;
    private int textTurnEpoch;
    public bool TurnAnimationEnabled {get;set;}=true;
    public bool IsTurning=>textTurn.IsVisible;
    internal bool HasPendingPageTurn => textTurnCompletion is not null;
    private void InitializeTextTurns()
    {
        textTurnLayer.Children.Add(textTurnUnderlay);textTurnLayer.Children.Add(textTurn);
        Surface.PageTurnRequested+=direction=>_=TurnAsync(direction);
        Surface.SizeChanged+=(_,_)=>
        {
            CancelTextTurn();SizeTextTurnLayer();
        };
    }
    private void SizeTextTurnLayer()
    {
        textTurn.Width=textTurnUnderlay.Width=Surface.Bounds.Width;
        textTurn.Height=textTurnUnderlay.Height=Surface.Bounds.Height;
    }
    private sealed class Frame(ResourceLease<RenderTargetBitmap> lease,Size logicalSize,Action<IImage> detach):IDisposable
    {
        public RenderTargetBitmap Image=>lease.Value;
        public Rect Region(Rect bounds)=>new(bounds.X*Image.Size.Width/logicalSize.Width,bounds.Y*Image.Size.Height/logicalSize.Height,
            bounds.Width*Image.Size.Width/logicalSize.Width,bounds.Height*Image.Size.Height/logicalSize.Height);
        private bool disposed;
        public void Dispose()
        {
            if(disposed)return;disposed=true;
            try{detach(lease.Value);}finally{lease.Dispose();}
        }
    }
    private Frame CaptureTextFrame()
    {
        var scale=Math.Min(2,2048d/Math.Max(1,Math.Max(Surface.Bounds.Width,Surface.Bounds.Height)));
        scale=Math.Min(scale,TopLevel.GetTopLevel(this)?.RenderScaling??1);
        var size=PixelSize.FromSize(Surface.Bounds.Size,scale);
        var lease=ResourceLease<RenderTargetBitmap>.Create(()=>new RenderTargetBitmap(size,new Vector(96,96)),
            bitmap=>bitmap.Dispose(),"turn-snapshot",checked((long)size.Width*size.Height*4));
        try
        {
            var bitmap=lease.Value;
            using(var context=bitmap.CreateDrawingContext())
            using(context.PushTransform(Matrix.CreateScale(size.Width/Surface.Bounds.Width,size.Height/Surface.Bounds.Height)))
                Surface.Render(context);
            return new(lease,Surface.Bounds.Size,DetachTextFrame);
        }
        catch{lease.Dispose();throw;}
    }

    private void DetachTextFrame(IImage image)
    {
        // A cancelled preview may no longer own the animation controller, while
        // its bitmap is still borrowed by an Image pending measurement.
        if(ReferenceEquals(textTurnUnderlay.Source,image))
        {textTurnUnderlay.Source=null;textTurnUnderlay.IsVisible=false;}
        if(ReferenceEquals(textTurn.CurrentLeft.Image,image)||ReferenceEquals(textTurn.CurrentRight?.Image,image)
            ||ReferenceEquals(textTurn.IncomingLeft,image)||ReferenceEquals(textTurn.IncomingRight,image))
        {textTurn.IsVisible=false;textTurn.ClearImages();}
    }

    private void CancelTextTurn()
    {
        var wasTurning=textTurn.IsVisible||pagePresentation.IsHeld;
        textTurns.Cancel();
        pagePresentation.Reset();
        textTurn.IsVisible=false;textTurn.ClearImages();textTurnUnderlay.IsVisible=false;textTurnUnderlay.Source=null;
        if(wasTurning)ViewChanged?.Invoke();
    }
    private void ClearTextTurnRequests()
    {
        textTurnRequests.Clear();textTurnEpoch++;textTurnCompletion=null;
    }
    public Task TurnAsync(int direction)
    {
        if(Document is null||direction==0||!Interaction.CanTurn)return Task.CompletedTask;
        if (Continuous) { Scroll(Math.Sign(direction) * Surface.Bounds.Height * .85); return Task.CompletedTask; }
        if (Surface.ScrollPages) return Surface.ScrollPagedAsync(direction * Surface.ScrollStride);
        textTurnRequests.Enqueue(direction);
        if(textTurnCompletion is { } running)return running.Task;
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        textTurnCompletion=completion;ViewChanged?.Invoke();_=DrainTextTurnsAsync(completion,textTurnEpoch);
        return completion.Task;
    }
    private async Task DrainTextTurnsAsync(TaskCompletionSource<bool> completion,int epoch)
    {
        var continuing=false;
        try
        {
            while(epoch==textTurnEpoch&&textTurnRequests.HasPending&&Document is not null)
            {
                Frame? preview=null;
                try
                {
                    await textNavigation.WhenIdle;
                    paper.UpdateLayout();await Surface.PreparePagesAsync();
                    if(epoch!=textTurnEpoch)break;
                    textTurnRequests.SkipUnavailable(Surface.CanTurnPrevious,Surface.CanTurnNext);
                    if(!textTurnRequests.HasPending)break;
                    if(continuing)preview=await PreviewTextBurstAsync();
                    await TurnOnceAsync(textTurnRequests.TakeAll(),preview);
                    continuing=true;
                }
                finally{preview?.Dispose();}
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error){if(epoch==textTurnEpoch)Notice?.Invoke("翻页准备失败："+error.Message);}
        finally
        {
            if(ReferenceEquals(textTurnCompletion,completion)){textTurnCompletion=null;ViewChanged?.Invoke();}
            completion.TrySetResult(true);
        }
    }
    private async Task<Frame?> PreviewTextBurstAsync()
    {
        var owner=textTurns.Begin();Frame? frame=null;var transferred=false;
        try
        {
            var quiet=textTurnRequests.WaitForQuietAsync(owner.Token);
            if(quiet.IsCompleted||!TurnAnimationEnabled){await quiet;return null;}
            SizeTextTurnLayer();frame=CaptureTextFrame();
            textTurnUnderlay.Source=frame.Image;textTurnUnderlay.IsVisible=true;
            var left=Surface.LeftPaper;var right=Surface.RightPaper;
            textTurn.CurrentLeft=new(frame.Image,left,frame.Region(left));
            textTurn.CurrentRight=Wide?new PageTurnSurface(frame.Image,right,frame.Region(right)):null;
            textTurn.RightBound=Direction.SpineRight;textTurn.FixedGeometry=true;textTurn.Spine=Wide?(left.Right+right.Left)/2:Direction.SpineRight?left.Right:left.Left;
            textTurn.PageBackground=(Parent as Panel)?.Background??Brushes.Gray;
            textTurn.ContentReady=false;textTurn.UseCurrentImageForPreview=false;textTurn.IsVisible=true;
            ViewChanged?.Invoke();
            await textTurns.RunUntilReadyAsync(owner,quiet,(_,progress)=>
            {textTurn.TurnsLeft=Direction.TurnsLeft(textTurnRequests.Direction);textTurn.Progress=progress;});
            transferred=true;return frame;
        }
        catch(OperationCanceledException){return null;}
        catch(ResourceLimitException)
        {try{await textTurnRequests.WaitForQuietAsync(owner.Token);}catch(OperationCanceledException){}return null;}
        catch(Exception error){Notice?.Invoke("连续翻页预览不可用："+error.Message);return null;}
        finally
        {
            if(!transferred){if(textTurns.IsCurrent(owner))CancelTextTurn();frame?.Dispose();}
            textTurns.Complete(owner);
        }
    }
    private async Task TurnOnceAsync(IReadOnlyList<int> batches,Frame? preview=null)
    {
        using var previewOwner=preview;
        if(batches.Count==0)return;
        var document=Document;var wide=Wide;
        if(document is null)return;
        paper.UpdateLayout();
        await Surface.PreparePagesAsync();
        if(!ReferenceEquals(Document,document))return;
        wide=Wide;
        CancelTextTurn();
        batches=batches.SkipWhile(move=>move>0?!Surface.CanTurnNext:!Surface.CanTurnPrevious).ToArray();
        if(batches.Count==0)return;
        var direction=batches[0];
        if(!TurnAnimationEnabled||Surface.Bounds.Width<=1||Surface.Bounds.Height<=1)
        {await Surface.TurnBatchesAsync(batches);return;}
        var owner=textTurns.Begin();var token=owner.Token;
        using var presented=pagePresentation.Hold(new(Surface.CurrentPage,Surface.LastVisiblePage,Surface.TotalPages));
        Frame? old=null;Frame? incoming=null;var turnStarted=false;
        try
        {
            SizeTextTurnLayer();
            old=preview??CaptureTextFrame();
            // The source pages publish before the animation ends. Keep page 1 under the turning 2/3 leaf until it is covered.
            textTurnUnderlay.Source=old.Image;textTurnUnderlay.IsVisible=true;
            var left=Surface.LeftPaper;var right=Surface.RightPaper;
            textTurn.CurrentLeft=new(old.Image,left,old.Region(left));textTurn.CurrentRight=Wide?new PageTurnSurface(old.Image,right,old.Region(right)):null;
            textTurn.RightBound=Direction.SpineRight;textTurn.FixedGeometry=true;textTurn.Spine=Wide?(left.Right+right.Left)/2:Direction.SpineRight?left.Right:left.Left;textTurn.TurnsLeft=Direction.TurnsLeft(direction);
            textTurn.PageBackground=(Parent as Panel)?.Background??Brushes.Gray;
            textTurn.UseCurrentImageForPreview=true;textTurn.ContentReady=false;textTurn.IsVisible=true;
            ViewChanged?.Invoke();
            turnStarted=true;
            await Surface.TurnBatchesAsync(batches).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            incoming=CaptureTextFrame();
            textTurn.IncomingLeft=incoming.Image;textTurn.IncomingRight=Wide?incoming.Image:null;
            textTurn.IncomingLeftBounds=left;textTurn.IncomingRightBounds=right;
            textTurn.IncomingLeftRegion=incoming.Region(left);textTurn.IncomingRightRegion=Wide?incoming.Region(right):null;
            textTurn.IncomingTwoLeaves=Wide;textTurn.ContentReady=true;textTurn.InvalidateVisual();
            paper.UpdateLayout();
            if(preview is null)await textTurns.RunAsync(owner,(_,eased)=>textTurn.Progress=eased);
        }
        catch(OperationCanceledException){}
        catch(ResourceLimitException){if(!turnStarted)await Surface.TurnBatchesAsync(batches);}
        catch(Exception error)
        {
            Notice?.Invoke("翻页动画不可用："+error.Message);
            if(!turnStarted)await Surface.TurnBatchesAsync(batches);
        }
        finally
        {
            if(textTurns.IsCurrent(owner))CancelTextTurn();
            textTurns.Complete(owner);old?.Dispose();incoming?.Dispose();
        }
    }
}
