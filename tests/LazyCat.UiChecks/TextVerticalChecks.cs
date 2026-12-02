using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckTextVertical(string fixture)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var baseline=ResourceBudget.Shared.Used;
        CheckVerticalPunctuation(fixture);
        var policy=ReadingDirectionPolicy.ForFlow(true);
        Check(policy.SpineRight&&policy.IsLocked&&policy.LogicalFromPhysical(-1)==1&&!policy.TurnsLeft(1),"Vertical locks right spine and turns forward from left to right");
        Check(!ReadingDirectionPolicy.ForFlow(false).SpineRight&&!ReadingDirectionPolicy.ForFlow(false).IsLocked,"Horizontal restores ordinary direction");
        var spec=new TextPageLayout(100,100,18,30,"系统默认",0,true);
        using(var layout=new TextVerticalLayout("天地玄黄宇宙洪荒。甲乙（丙丁）戊己\r\n\r\n𠮷😀e\u0301",spec))
        {
            Check(layout.Columns.SelectMany(c=>c.Cells).All(c=>c.Length>0),"Vertical preserves text-element boundaries");
            Check(layout.Columns.Zip(layout.Columns.Skip(1)).All(p=>p.First.End==p.Second.Start),"Columns preserve continuous source ranges including blank lines");
            var boxes=layout.Cells(0,2,new Rect(0,0,100,100)).ToArray();
            Check(boxes[1].Bounds.Y>boxes[0].Bounds.Y&&boxes.First(x=>x.Cell.Start>=layout.Columns[1].Start).Bounds.X<boxes[0].Bounds.X,"Glyphs proceed downward, columns proceed right to left");
        }
        var store=new TextAppearanceSettingsStore(Path.Combine(fixture,"appearance.json"));
        Pump(store.SaveAsync(new(Vertical:true)));
        Check(store.Load().Vertical,"Local settings retain vertical mode");
        File.WriteAllText(Path.Combine(fixture,"appearance.json"),"{\"Size\":20}");
        Check(!store.Load().Vertical,"Older settings default to horizontal");
        var panel=new TextAppearancePanel(new(Vertical:true));
        TextAppearanceSettings? changed=null;panel.AppearanceChanged+=value=>changed=value;
        panel.FindControl<Avalonia.Controls.NumericUpDown>("SizeChoice")!.Value=21;
        Check(changed?.Vertical==true&&panel.FindControl<ComboBox>("WritingModeChoice") is null,"Appearance editing preserves direction without retaining the old switch");
        var view=new TextReaderView{TurnAnimationEnabled=false};
        using var host=new TestWindow(view);
        host.Window.Width=1200;host.Window.Height=900;Layout(host.Window,1200,900);
        var surface=view.Surface;
        void Settle(){Pump(Task.Delay(30));WaitUntil(()=>!surface.IsLoading&&view.Interaction.CanNavigate,30000);}
        var source=string.Concat(Enumerable.Range(0,90).Select(i=>$"第{i:D3}段　天地玄黄，宇宙洪荒。日月盈昃，辰宿列张。「中文」与（标点）；𠮷😀e\u0301\r\n\r\n"))+"末尾没有换行。";
        foreach(var encoding in new Encoding[]{new UTF8Encoding(true),Encoding.Unicode,Encoding.GetEncoding("gb18030")})
        foreach(var wide in new[]{false,true})
        {
            var path=Path.Combine(fixture,$"vertical-{encoding.WebName}.txt");File.WriteAllText(path,source,encoding);
            var hash=SHA256.HashData(File.ReadAllBytes(path));
            view.SetAppearance(new(Vertical:true));
            var open=TextDocument.OpenAsync(path,encoding.WebName,default);Pump(open);Pump(view.OpenAsync(open.Result,wide,0,default));Settle();
            surface.EnablePageNumbers();WaitUntil(()=>surface.TotalPages is >0&&!surface.IsLoading,60000);
            var first=surface.PageRanges;var collected=new StringBuilder();var spreads=0;
            do
            {
                collected.Append(surface.LeftPageText).Append(surface.RightPageText);spreads++;
                if(!surface.CanTurnNext)break;
                Pump(view.TurnPhysicalAsync(-1));if(spreads>200)throw new Exception("Vertical pagination made no progress");
            }while(true);
            Check(collected.ToString()==source&&spreads>2,"Vertical front pages and background index preserve exact source: "+encoding.WebName+" wide="+wide);
            Check(surface.CurrentPage<=surface.LastVisiblePage&&surface.LastVisiblePage==surface.TotalPages,"Visible logical range ends at total page count");
            Pump(view.JumpAsync(0));Settle();
            Check(surface.PageRanges==first&&surface.FirstPaper==(wide?surface.RightPaper:surface.LeftPaper),"Right sheet contains the earlier page in vertical spreads");
            Pump(view.TurnPhysicalAsync(-1));var next=surface.PageRanges;Pump(view.TurnPhysicalAsync(1));
            Check(surface.PageRanges==first&&next!=first,"Physical left/right commands map to next/previous in vertical mode");
            Pump(view.JumpAsync(42));Settle();var anchor=surface.Position;
            var capture=view.Document!.CaptureBookmarkAsync(anchor);Pump(capture);
            view.SetAppearance(surface.Appearance with{Vertical=false});Settle();
            Check(surface.PageRanges is { } horizontal&&horizontal.LeftStart<=anchor&&horizontal.RightEnd>anchor&&!view.Direction.SpineRight,"Switch to horizontal retains source anchor and restores direction");
            var horizontalAnchor=surface.Position;view.SetAppearance(surface.Appearance with{Vertical=true,Size=22});Settle();
            Check(surface.PageRanges is { } vertical&&vertical.LeftStart<=horizontalAnchor&&vertical.RightEnd>horizontalAnchor,"Vertical reflow retains source anchor");
            var resolve=view.Document.ResolveBookmarkAsync(capture.Result!);Pump(resolve);
            Check(resolve.Result.Position==anchor,"Source bookmark remains exact after horizontal/vertical reflow");
            var resizeAnchor=surface.Position;
            host.Window.Width=1000;Layout(host.Window,1000,900);Settle();
            Check(surface.PageRanges is { } resized&&resized.LeftStart<=resizeAnchor&&resized.RightEnd>resizeAnchor,"Vertical window resize retains visible source content");
            host.Window.Width=1200;Layout(host.Window,1200,900);Settle();
            if(encoding.WebName=="utf-8")
            {
                WaitUntil(()=>surface.TotalPages is >0&&!surface.IsLoading,60000);Pump(view.JumpAsync(0));Settle();
                using(var bitmap=new RenderTargetBitmap(PixelSize.FromSize(surface.Bounds.Size,1)))
                {bitmap.Render(surface);bitmap.Save(Path.Combine(fixture,wide?"vertical-double.png":"vertical-single.png"));}
                var overlay=(PageTurnOverlay)typeof(TextReaderView).GetField("textTurn",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(view)!;
                view.TurnAnimationEnabled=true;var move=view.TurnAsync(1);
                WaitUntil(()=>overlay.IsVisible||move.IsCompleted,30000);
                Check(overlay.IsVisible&&!overlay.TurnsLeft&&overlay.RightBound&&(wide||Math.Abs(overlay.Spine-surface.LeftPaper.Right)<.01),"Vertical forward animation moves from left to right");Pump(move);view.TurnAnimationEnabled=false;
                if(wide)
                {
                    var saved=surface.Appearance;var savedPosition=surface.Position;
                    using(ResourceBudget.Shared.Reserve("vertical-check-pressure",ResourceBudget.Shared.Limit-ResourceBudget.Shared.Used-1024))
                    {
                        view.SetAppearance(saved with{Size=saved.Size+1});Settle();
                        var error=typeof(TextReadingSurface).GetField("resourceError",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(surface);
                        Check(error is string&&surface.Position==savedPosition&&view.Interaction.CanNavigate,"Vertical budget rejection preserves source position and releases the interaction lock");
                    }
                    view.SetAppearance(saved);Settle();
                    Check(surface.PageRanges is { } recovered&&recovered.LeftStart<=savedPosition&&recovered.RightEnd>savedPosition,"Vertical layout recovers after budget becomes available");
                }
            }
            view.Clear();Check(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(hash),"Vertical reading never writes the source");
        }
        var empty=Path.Combine(fixture,"empty.txt");File.WriteAllText(empty,"");
        var emptyOpen=TextDocument.OpenAsync(empty,"auto",default);Pump(emptyOpen);Pump(view.OpenAsync(emptyOpen.Result,true,0,default));Settle();
        Check(surface.LeftPageText==""&&surface.RightPageText==""&&!surface.CanTurnNext&&!surface.CanTurnPrevious,"Empty vertical TXT keeps blank leaves without outward turns");
        view.SetAppearance(surface.Appearance with{Size=26});view.Clear();Pump(Task.Delay(400));
        view.Clear();Check(ResourceBudget.Shared.Used==baseline,"Vertical layouts, page tables and animation frames release their budgets");
    }

    private static void CheckVerticalPunctuation(string fixture)
    {
        var display=typeof(TextVerticalLayout).GetMethod("Display",BindingFlags.Static|BindingFlags.NonPublic)!;
        Check(new[]{"“","‘","「","『","﹃"}.All(s=>(string)display.Invoke(null,[s])! == "﹁")
            &&new[]{"”","’","」","』","﹄"}.All(s=>(string)display.Invoke(null,[s])! == "﹂"),
            "All vertical quotation marks use solid corner forms without altering source text");
        foreach(var font in new[]{"系统默认","楷体","宋体"})
        {
            foreach(var mark in new[]{"，","。","“","”"})
            {
                using var layout=new TextVerticalLayout(mark,new(100,100,36,54,font,0,true));
                using var image=new RenderTargetBitmap(new PixelSize(100,100));
                using(var context=image.CreateDrawingContext())
                {context.FillRectangle(Brushes.White,new Rect(0,0,100,100));layout.Draw(context,mark,0,1,new Rect(0,0,100,100),Brushes.Black,-1,0,Brushes.Yellow);}
                var pixels=new byte[100*100*4];var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
                try{image.CopyPixels(new PixelRect(0,0,100,100),pin.AddrOfPinnedObject(),pixels.Length,400);}
                finally{pin.Free();}
                var points=new List<(int X,int Y)>();
                for(var y=0;y<100;y++)for(var x=0;x<100;x++)
                {var index=(y*100+x)*4;if(pixels[index]<128&&pixels[index+1]<128&&pixels[index+2]<128)points.Add((x,y));}
                Check(points.Count>0&&points.All(p=>p.Y>=0&&p.Y<36)
                    &&(mark is "，" or "。"?points.All(p=>p.X>73&&p.Y<18):mark=="“"?points.Min(p=>p.Y)>12:points.Max(p=>p.Y)<24),
                    "Punctuation ink stays in its cell with correct top-right/opening/closing placement: "+font+mark);
            }
            const string sample="有百余人，都是灵动期弟子。\n传入耳朵里。\n“看见了吗，那小子就是没……”\n“哼，长得也不怎么样！”\n“谁说不是呢？听说他很努力。”\n一层。”\n（括号）《书名》：分号；顿号、破折号——。";
            using var page=new TextVerticalLayout(sample,new(540,650,30,48,font,2,true));
            using var bitmap=new RenderTargetBitmap(new PixelSize(588,698));
            using(var context=bitmap.CreateDrawingContext())
            {context.FillRectangle(Brushes.White,new Rect(0,0,588,698));page.Draw(context,sample,0,11,new Rect(24,24,540,650),Brushes.Black,-1,0,Brushes.Yellow);}
            bitmap.Save(Path.Combine(fixture,"punctuation-"+font+".png"));
        }
    }
}
