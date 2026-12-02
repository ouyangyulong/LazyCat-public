using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckTextPaperPageNumbers(string fixture)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var file=Path.Combine(fixture,"paper-numbers.txt");
        File.WriteAllText(file,string.Concat(Enumerable.Range(0,400).Select(i=>$"第{i}段 中文 English 正文连续阅读，不让页码覆盖最后一行。\n")));
        var view=new TextReaderView{TurnAnimationEnabled=false};
        using var host=new TestWindow(view);Layout(host.Window,1100,820);
        var surface=view.Surface;surface.EnablePageNumbers();
        string?[] Labels()
        {
            var spread=typeof(TextReadingSurface).GetField("pagedSpread",flags)!.GetValue(surface);
            if(spread is null)return [null,null];
            return new[]{"Left","Right"}.Select(side=>
            {
                var page=spread.GetType().GetProperty(side)!.GetValue(spread);
                return page is null?null:(string?)typeof(TextReadingSurface).GetMethod("PaperPageNumber",flags)!.Invoke(surface,[page]);
            }).ToArray();
        }
        void Ready()=>WaitUntil(()=>surface.TotalPages is not null&&!surface.IsLoading,60000);
        void Open(string path,bool wide)
        {
            var opening=TextDocument.OpenAsync(path,"auto",default);Pump(opening);
            Pump(view.OpenAsync(opening.Result,wide,0,default));Ready();
        }
        Rect? FooterInk(Rect paper,string? snapshot=null,double scale=1)
        {
            using var image=new RenderTargetBitmap(PixelSize.FromSize(surface.Bounds.Size,scale),new Vector(96,96));
            using(var context=image.CreateDrawingContext())
            using(context.PushTransform(Matrix.CreateScale(scale,scale)))surface.Render(context);
            if(snapshot is not null)image.Save(Path.Combine(fixture,snapshot));
            var width=image.PixelSize.Width;var pixels=new byte[width*image.PixelSize.Height*4];
            var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
            try{image.CopyPixels(new PixelRect(image.PixelSize),pin.AddrOfPinnedObject(),pixels.Length,width*4);}
            finally{pin.Free();}
            var bottom=Math.Min(image.PixelSize.Height,(int)(paper.Bottom*scale));
            var start=(int)((paper.Bottom-(double)surface.Appearance.PageMargin)*scale)+1;
            var first=(bottom-1)*width*4+(int)((paper.Left+2)*scale)*4;
            int? minX=null,minY=null;var maxX=0;var maxY=0;
            for(var y=start;y<bottom;y++)for(var x=(int)(paper.Left*scale)+1;x<(int)(paper.Right*scale)-1;x++)
            {
                var offset=(y*width+x)*4;
                if(!Enumerable.Range(0,3).Any(c=>Math.Abs(pixels[offset+c]-pixels[first+c])>20))continue;
                minX=Math.Min(minX??x,x);minY=Math.Min(minY??y,y);maxX=Math.Max(maxX,x);maxY=Math.Max(maxY,y);
            }
            return minX is null?null:new Rect(minX.Value/scale,minY!.Value/scale,(maxX-minX.Value+1)/scale,(maxY-minY.Value+1)/scale);
        }
        Open(file,false);
        Check(Labels() is ["— 01 —",null],"TXT starts with an Arabic 1 on its first body page");
        var single=FooterInk(surface.LeftPaper,"txt-paper-number-single.png");
        Check(single is { } s&&s.Left>surface.LeftPaper.Width/2&&s.Top>surface.LeftPaper.Bottom-24+ReadingPageChrome.Clearance&&s.Bottom<surface.LeftPaper.Bottom-ReadingPageChrome.Clearance,
            "Single-page number is drawn at bottom right with clearance above and below");
        var scaled=FooterInk(surface.LeftPaper,scale:2);
        Check(scaled is { } dpi&&Math.Abs(dpi.Top-single!.Value.Top)<2&&Math.Abs(dpi.Height-single.Value.Height)<2,
            "Page-number geometry remains in logical pixels when rendered at double DPI");
        Pump(view.JumpToPageAsync(3));Ready();Check(Labels() is ["— 03 —",null],"Page jumps update the paper label to match the displayed body");
        view.SetAppearance(surface.Appearance with{Size=27,PageMargin=0});
        Check(surface.Appearance.PageMargin==24&&Labels().All(label=>label is null),
            "TXT clamps the margin and hides obsolete labels while typography is being recomputed");
        Ready();Check(Labels()[0]==new ReadingPageChrome(true).Label(surface.CurrentPage),"Reflow publishes a number from the new body's page table");
        view.SetWide(true);Layout(host.Window,1100,820);Ready();Pump(view.JumpToPageAsync(1));Ready();
        Check(Labels() is ["— 01 —","— 02 —"],"A double-page spread labels each real page independently");
        var left=FooterInk(surface.LeftPaper,"txt-paper-number-double.png");var right=FooterInk(surface.RightPaper);
        Check(left is { } l&&right is { } r&&l.Right<surface.LeftPaper.Width/2&&r.Left>surface.RightPaper.Left+surface.RightPaper.Width/2,
            "Double-page numbers occupy the outer bottom corners");
        host.Window.RequestedThemeVariant=ThemeVariant.Dark;Pump(Task.Delay(50));
        Check(FooterInk(surface.LeftPaper,"txt-paper-number-dark.png") is not null&&Labels() is ["— 01 —","— 02 —"],
            "Dark paper retains readable page numbers and unchanged numbering");
        var small=Path.Combine(fixture,"paper-short.txt");File.WriteAllText(small,"只有一页正文。");Open(small,true);
        Check(Labels() is ["— 01 —",null]&&FooterInk(surface.RightPaper) is null,"A short book's unused right paper has no invented page number");
        var empty=Path.Combine(fixture,"paper-empty.txt");File.WriteAllText(empty,"");Open(empty,false);
        Check(Labels().All(label=>label is null)&&FooterInk(surface.LeftPaper) is null,"An empty TXT has no paper number");
        var store=new TextAppearanceSettingsStore(Path.Combine(fixture,"old-margin.json"));
        File.WriteAllText(Path.Combine(fixture,"old-margin.json"),"{\"PageMargin\":0}");
        Check(store.Load().PageMargin==24,"Older saved TXT margins are raised to the reserved minimum");
        File.WriteAllText(Path.Combine(fixture,"old-margin.json"),"{\"Size\":8,\"PageMargin\":24}");
        Check(store.Load().Size==TextAppearanceSettings.MinimumFontSize,"Older small typography preferences obey the current platform minimum");
        var txtPanel=new TextAppearancePanel(new(),minimumPageMargin:TextAppearanceSettings.MinimumTextPageMargin);
        var epubPanel=new TextAppearancePanel(new(PageMargin:0));
        Check(txtPanel.FindControl<NumericUpDown>("PageMarginChoice")!.Minimum==24
            &&epubPanel.FindControl<NumericUpDown>("PageMarginChoice")!.Minimum==0,
            "The TXT settings minimum does not change the EPUB settings range");
        view.Clear();Check(Labels().All(label=>label is null),"Clearing the source also clears paper labels");
    }
}
