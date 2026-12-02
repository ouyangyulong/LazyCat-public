using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckGlobalContentScheduling(string fixture)
    {
        var scheduler=ContentWorkScheduler.Shared;
        var unknown=Path.Combine(fixture,"unknown.lazycat-scheduling-test");File.WriteAllText(unknown,"not a supported book");
        var icon1=scheduler.EnterAsync(ContentWorkLane.Icons).AsTask().GetAwaiter().GetResult();
        var icon2=scheduler.EnterAsync(ContentWorkLane.Icons).AsTask().GetAwaiter().GetResult();
        try
        {
            using var cancel=new CancellationTokenSource();
            var placeholder=new ImagePageDecoder(new ContentSources()).DecodeAsync(ContentLocation.Local(unknown),cancel.Token);
            WaitUntil(()=>scheduler.Snapshot().Single(s=>s.Lane=="icons").Waiting>0);
            Check(!placeholder.IsCompleted,"Unsupported content reaches global icon admission through the existing placeholder path");
            cancel.Cancel();try{Pump(placeholder);throw new Exception("Cancelled placeholder was published");}catch(OperationCanceledException){}
            Check(scheduler.Snapshot().Single(s=>s.Lane=="icons").Waiting==0,"Cancelling an unsupported target removes its icon request");
        }
        finally{icon1.Dispose();icon2.Dispose();}
        var text=Path.Combine(fixture,"scheduling.txt");
        File.WriteAllText(text,string.Concat(Enumerable.Range(0,1300).Select(i=>$"第{i:D4}段：调度顺序与分页测试，保留真实原文字节位置。English words and punctuation.\n")),new UTF8Encoding(false));
        var open=TextDocument.OpenAsync(text,"auto",default);Pump(open);var document=open.Result;
        var held1=scheduler.EnterAsync(ContentWorkLane.Text).AsTask().GetAwaiter().GetResult();
        var held2=scheduler.EnterAsync(ContentWorkLane.Text).AsTask().GetAwaiter().GetResult();
        try
        {
            var read=document.ReadPageWindowAsync(0,1024,false,default);
            Check(!read.IsCompleted,"TXT window reads share the global bounded text lane");
            document.Dispose();
            // Lifetime cancellation must also cancel admission, before opening a file.
            try{Pump(read,3000);throw new Exception("Closed TXT still waited for admission");}catch(OperationCanceledException){}
            Check(scheduler.Snapshot().Single(s=>s.Lane=="text").Waiting==0,"Closing TXT cancels an admission wait without borrowing another resource");
        }
        finally{document.Dispose();held1.Dispose();held2.Dispose();}

        using(var held=scheduler.EnterAsync(ContentWorkLane.Document).AsTask().GetAwaiter().GetResult())
        {
            foreach(var extension in new[]{".docx",".pptx",".xlsx",".csv"})
            {
                using var cancel=new CancellationTokenSource();
                var path=Path.Combine(fixture,"queued"+extension);
                Task pending=extension is ".docx" or ".pptx"?OfficeDocumentPages.OpenAsync(path,cancel.Token)
                    :Task.Run(()=>SpreadsheetDocument.Read(path,cancel.Token));
                WaitUntil(()=>scheduler.Snapshot().Single(s=>s.Lane=="document").Waiting>0);
                Check(!pending.IsCompleted,extension+": Office opening waits in the shared document lane before conversion/parsing");
                cancel.Cancel();try{Pump(pending);throw new Exception("Cancelled Office opened");}catch(OperationCanceledException){}
            }
        }
        var workerPermits=Enumerable.Range(0,3).Select(_=>scheduler.EnterAsync(ContentWorkLane.DocumentWorker).AsTask().GetAwaiter().GetResult()).ToArray();
        try
        {
            using var cancel=new CancellationTokenSource();
            var path=Path.Combine(fixture,"queued.pdf");File.WriteAllBytes(path,MakeNativeTextPdf());
            var pdf=OfficeDocumentPages.OpenPdfAsync(path,null,cancel.Token);
            WaitUntil(()=>scheduler.Snapshot().Single(s=>s.Lane=="document-worker").Waiting>0);
            Check(!pdf.IsCompleted,"PDF opening joins the same bounded worker admission as converted Office documents");
            cancel.Cancel();try{Pump(pdf);throw new Exception("Cancelled PDF opened");}catch(OperationCanceledException){}
            Check(scheduler.Snapshot().Single(s=>s.Lane=="document-worker").Waiting==0,"Cancelled PDF worker admission cannot start a late process");
        }
        finally{foreach(var permit in workerPermits)permit.Dispose();}

        if(OperatingSystem.IsMacOS())
        {
            var movie=Path.Combine(fixture,"queued.mov");File.WriteAllBytes(movie,[0,1,2,3]);
            using(var one=scheduler.EnterAsync(ContentWorkLane.NativePreview).AsTask().GetAwaiter().GetResult())
            using(var two=scheduler.EnterAsync(ContentWorkLane.NativePreview).AsTask().GetAwaiter().GetResult())
            using(var cancel=new CancellationTokenSource())
            {
                var media=MacMediaSupport.ReadAsync(ContentLocation.Local(movie),cancel.Token);
                Check(!media.IsCompleted,"macOS media probing shares native-preview admission");
                cancel.Cancel();try{Pump(media);throw new Exception("Cancelled media was probed");}catch(OperationCanceledException){}
                Check(scheduler.Snapshot().Single(s=>s.Lane=="native-preview").Waiting==0,"Cancelled native probing leaves no queued producer");
            }
            using(var one=scheduler.EnterAsync(ContentWorkLane.Thumbnails).AsTask().GetAwaiter().GetResult())
            using(var two=scheduler.EnterAsync(ContentWorkLane.Thumbnails).AsTask().GetAwaiter().GetResult())
            using(var cancel=new CancellationTokenSource())
            {
                var thumbnail=new MacSystemThumbnailProvider().ReadAsync(ContentLocation.Local(movie),96,cancel.Token);
                Check(!thumbnail.IsCompleted,"System thumbnail generation shares global thumbnail admission");
                cancel.Cancel();try{Pump(thumbnail);throw new Exception("Cancelled thumbnail was generated");}catch(OperationCanceledException){}
            }
        }

        var window=new MainWindow(new RecentFilesStore(Path.Combine(fixture,"recent.json")),new SortSettingsStore(Path.Combine(fixture,"sort.json")));
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        object? Call(string name,params object[] args)=>typeof(MainWindow).GetMethod(name,flags)!.Invoke(window,args);
        window.Opacity=0;window.Show();Layout(window,1200,900);
        try
        {
            if(OperatingSystem.IsMacOS())
            {
                using var preview=new MacQuickLookPreview(window);
                using var one=scheduler.EnterAsync(ContentWorkLane.NativePreview).AsTask().GetAwaiter().GetResult();
                using var two=scheduler.EnterAsync(ContentWorkLane.NativePreview).AsTask().GetAwaiter().GetResult();
                var queued=preview.ToggleAsync([ContentLocation.Local(unknown)]);
                Check(!queued.IsCompleted,"Quick Look opening uses the same native-preview admission as media probing");
                preview.Close();try{Pump(queued);throw new Exception("Closed Quick Look opened late");}catch(OperationCanceledException){}
                Check(!preview.IsVisible&&preview.ItemCount==0,"Closing queued Quick Look prevents a late system panel");
            }
            Pump((Task)Call("OpenFilePath",text)!,30000);
            var reader=window.FindControl<TextReaderView>("TextView")!;
            reader.SetWide(false);Layout(window,1200,900);
            WaitUntil(()=>reader.Surface.TotalPages is >20&&!reader.Surface.IsLoading,30000);
            reader.TurnAnimationEnabled=false;Pump(reader.JumpToPageAsync(1));
            var turns=Enumerable.Range(0,7).Select(_=>reader.TurnAsync(1)).ToArray();Pump(Task.WhenAll(turns),30000);
            Check(reader.Surface.CurrentPage==8,"Seven accepted TXT inputs settle seven pages ahead through the shared command queue");
            Pump(reader.JumpToPageAsync(1));reader.TurnAnimationEnabled=true;
            var shown=new List<int>();void Record(){if(reader.Surface.CurrentPage is { } p&&(shown.Count==0||shown[^1]!=p))shown.Add(p);}
            reader.Surface.ViewChanged+=Record;
            async Task Burst()
            {
                var moves=new List<Task>();
                for(var i=0;i<12;i++){moves.Add(reader.TurnAsync(1));await Task.Delay(50);}
                await Task.WhenAll(moves);
            }
            Pump(Burst(),30000);reader.Surface.ViewChanged-=Record;
            Check(reader.Surface.CurrentPage==13&&shown.Distinct().Count()<=3,
                $"Held TXT input prepares the final target after quiet without loading every intermediate page (positions={string.Join(',',shown)})");
            reader.TurnAnimationEnabled=false;
            Pump(reader.JumpToPageAsync(reader.Surface.TotalPages!.Value));
            var end=reader.Surface.CurrentPage;
            turns=[reader.TurnAsync(1),reader.TurnAsync(1),reader.TurnAsync(-1)];Pump(Task.WhenAll(turns),30000);
            Check(reader.Surface.CurrentPage==end-1,"At the last page, forward/forward/back preserves the final back command");

            Pump(reader.JumpToPageAsync(1));reader.TurnAnimationEnabled=true;
            var originalAppearance=reader.Surface.Appearance;
            var initial=reader.TurnAsync(1);
            WaitUntil(()=>reader.IsTurning&&reader.Surface.Position>reader.Document!.PreambleBytes);
            reader.SetAppearance(reader.Surface.Appearance with{Size=22,LineSpacing=1.7m});
            Layout(window,1050,850);
            var firstTarget=reader.Surface.PageRanges!.Value.RightEnd;
            var forwardStarts=new List<long>();var furthest=reader.Surface.Position;
            var turnErrors=new List<string>();void Notice(string message){if(message.StartsWith("翻页准备失败：",StringComparison.Ordinal))turnErrors.Add(message);}
            void Committed(){if(reader.Surface.Position>furthest){furthest=reader.Surface.Position;forwardStarts.Add(furthest);}}
            reader.Notice+=Notice;reader.Surface.ViewChanged+=Committed;
            var pending=reader.TurnAsync(1);WaitUntil(()=>reader.IsTurning);
            var more=reader.TurnAsync(1);
            reader.SetAppearance(reader.Surface.Appearance with{Size=25,LineSpacing=1.9m,PageMargin=30});
            Layout(window,1300,950);
            Pump(Task.WhenAll(initial,pending,more),30000);
            WaitUntil(()=>!reader.Surface.IsLoading&&reader.Surface.TotalPages is not null,30000);
            reader.Surface.ViewChanged-=Committed;reader.Notice-=Notice;
            var finalRange=reader.Surface.PageRanges!.Value;
            Check(reader.Surface.Appearance==originalAppearance,
                "TXT rejects typography changes while the accepted turn queue is active");
            Check(forwardStarts.Count==2&&forwardStarts[0]==firstTarget&&finalRange.LeftStart<=forwardStarts[^1]&&forwardStarts[^1]<finalRange.RightEnd,
                $"Pending TXT turns commit each source target once across reflow (targets={string.Join(',',forwardStarts)}, final={finalRange.LeftStart}..{finalRange.RightEnd})");
            Check(turnErrors.Count==0,"Reflowed TXT turns never measure disposed snapshots or abort their remaining queue");

            reader.TurnAnimationEnabled=false;
            var beforeTurns=reader.Surface.CurrentPage;
            var old=reader.TurnAsync(1);_=reader.TurnAsync(1);_=reader.TurnAsync(1);
            var jump=reader.JumpToPageAsync(3);Pump(Task.WhenAll(old,jump),30000);WaitUntil(()=>!reader.Surface.IsLoading);
            Check(reader.Surface.CurrentPage==beforeTurns+3,"An explicit jump is rejected while accepted relative moves finish");
            reader.TurnAnimationEnabled=false;
            var obsoleteTarget=reader.JumpToPageAsync(2);var latestTarget=reader.JumpToPageAsync(5);
            var followingTurn=reader.TurnAsync(1);
            Pump(Task.WhenAll(obsoleteTarget,latestTarget,followingTurn),30000);
            Check(reader.Surface.CurrentPage==6,"TXT relative input received during explicit navigation follows only the latest target");
            reader.SetAppearance(reader.Surface.Appearance with{Size=27});_=reader.TurnAsync(1);
            Call("ShowFolderView");
            Check(reader.Document is not null,"TXT rejects leaving during typography preparation");
            WaitUntil(()=>!reader.Interaction.Formatting&&!reader.Surface.IsLoading,30000);
            Call("ShowFolderView");Pump(Task.Delay(150));
            Check(reader.Document is null&&!reader.IsTurning&&reader.Interaction.CanLeave,"TXT leaves normally after visible typography finishes");
        }
        finally{window.Close();}
        Pump(Task.Delay(200));
        File.WriteAllText(Path.Combine(fixture,"scheduler.json"),System.Text.Json.JsonSerializer.Serialize(scheduler.Snapshot(),new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
        Check(scheduler.Snapshot().All(s=>s.Active==0&&s.Waiting==0),"Global resource lanes return to idle after closing mixed work");
    }
}
