using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media.TextFormatting;
using Avalonia.Media.Imaging;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static TextLayout[] TextPageLayouts(TextReadingSurface surface)
    {
        var spread=typeof(TextReadingSurface).GetField("pagedSpread",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(surface);
        if(spread is null)return [];
        var owners=(System.Collections.IEnumerable)spread.GetType().GetProperty("Owners")!.GetValue(spread)!;
        return owners.Cast<object>().Select(o=>(TextLayout)o.GetType().GetProperty("Layout")!.GetValue(o)!).ToArray();
    }
    private static void CheckTextPagination(string fixture,string? realBook)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var baseline=ResourceBudget.Shared.Used;
        var view=new TextReaderView{TurnAnimationEnabled=false};
        using var host=new TestWindow(view);
        host.Window.Width=1200;host.Window.Height=900;Layout(host.Window,1200,900);
        var surface=view.Surface;
        void Settle(){Pump(Task.Delay(20));WaitUntil(()=>!surface.IsLoading,30000);}
        void Open(string path,string encoding="auto",bool wide=true)
        {
            var task=TextDocument.OpenAsync(path,encoding,default);Pump(task,30000);
            Pump(view.OpenAsync(task.Result,wide,0,default),30000);Settle();
        }
        void Save(string name)
        {
            using var bitmap=new RenderTargetBitmap(PixelSize.FromSize(surface.Bounds.Size,1));
            bitmap.Render(surface);bitmap.Save(Path.Combine(fixture,name));
        }
        var source=string.Concat(Enumerable.Range(0,185).Select(i=>$"第{i:D4}行 中文与 English 😀𠮷；保留空白  和标点。\r\n\r\n"))+"最后没有换行 END";
        foreach(var wide in new[]{false,true})
        foreach(var encoding in new Encoding[]{new UTF8Encoding(false),new UTF8Encoding(true),Encoding.Unicode,Encoding.BigEndianUnicode,
            new UTF32Encoding(false,true),new UTF32Encoding(true,true),Encoding.GetEncoding("gb18030")})
        {
            var path=Path.Combine(fixture,$"pages-{encoding.WebName}-{encoding.GetPreamble().Length}.txt");
            File.WriteAllText(path,source,encoding);Open(path,wide:wide);
            var left=surface.LeftPaper;var right=surface.RightPaper;
            Check(Math.Abs(left.Width/left.Height-210d/297)<.005&&(wide?left.Size==right.Size&&right.Left>left.Right:right==default&&surface.RightPageText==""),
                (wide?"Two equal A4 sheets: ":"One A4 sheet: ")+encoding.WebName);
            var collected=new StringBuilder();long end=view.Document!.PreambleBytes;var spreads=0;
            (long LeftStart,long LeftEnd,long RightStart,long RightEnd)? first=surface.PageRanges;
            while(true)
            {
                var range=surface.PageRanges!.Value;
                if(range.LeftStart!=end||range.LeftEnd!=range.RightStart)throw new Exception("Discontinuous source ranges");
                var text=surface.LeftPageText+surface.RightPageText;
                if(text.Length>0&&(char.IsLowSurrogate(text[0])||char.IsHighSurrogate(text[^1])))throw new Exception("Surrogate split");
                if(range.RightEnd-range.LeftStart!=encoding.GetByteCount(text))throw new Exception("Byte/UTF16 range mismatch");
                collected.Append(text);end=range.RightEnd;spreads++;
                if(!surface.CanTurnNext)break;
                if(spreads>200)throw new Exception("Pagination made no progress");
                Pump(view.TurnAsync(1));
            }
            Check(collected.ToString()==source&&end==view.Document.Length&&spreads>2,
                "Forward pages preserve all text, CRLF, blank lines and supplementary characters: "+encoding.WebName);
            Pump(view.TurnAsync(1));Check(!surface.CanTurnNext&&view.Percent==100,"End of book stops forward turns: "+encoding.WebName);
            for(var i=1;i<spreads;i++)Pump(view.TurnAsync(-1));
            Check(surface.PageRanges==first&&!surface.CanTurnPrevious,"Backward turns restore the exact first spread: "+encoding.WebName);
            Pump(view.JumpAsync(61.23));var jumped=surface.PageRanges!.Value;
            Pump(view.TurnAsync(-1));var preceding=surface.PageRanges!.Value;
            Pump(view.TurnAsync(1));
            Check(preceding.RightEnd==jumped.LeftStart&&surface.PageRanges==jumped,
                "Previous/next remain continuous after a percentage jump: "+encoding.WebName);
            Pump(view.JumpAsync(100));
            Check(surface.PageRanges!.Value.RightEnd==view.Document.Length&&view.Percent==100,
                "Last-page jump reaches the real end: "+encoding.WebName);
        }
        var dense=Path.Combine(fixture,"dense.txt");var denseText=string.Concat(Enumerable.Repeat("甲乙丙丁😀英文abcdef",10000));
        File.WriteAllText(dense,denseText,new UTF8Encoding(false));
        view.SetAppearance(new(){Size=8,LineSpacing=1});
        host.Window.Width=1800;host.Window.Height=1300;Layout(host.Window,1800,1300);Open(dense);
        var visible=surface.LeftPageText+surface.RightPageText;
        Check(visible.Length>8192&&denseText.StartsWith(visible,StringComparison.Ordinal)&&surface.RetainedCharacters<=131072,
            "Dense pages cross the old 8192-character window without truncation or a whole-book layout");
        var original=surface.PageRanges!.Value;Pump(view.TurnAsync(1));
        Check(surface.PageRanges!.Value.LeftStart==original.RightEnd,"Dense long paragraphs continue at the exact next byte");
        view.SetAppearance(new());host.Window.Width=1200;host.Window.Height=900;Layout(host.Window,1200,900);Settle();Open(dense);
        var initial=surface.PageRanges!.Value;Pump(view.TurnAsync(1));var second=surface.PageRanges!.Value;Pump(view.TurnAsync(-1));
        Check(surface.PageRanges==initial,"Known spread boundaries survive backward/forward navigation");
        var overlay=(PageTurnOverlay)typeof(TextReaderView).GetField("textTurn",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(view)!;
        view.TurnAnimationEnabled=true;
        foreach(var boundaryWide in new[]{false,true})
        {
            view.SetWide(boundaryWide);Pump(view.JumpAsync(0));Settle();
            var sawBlockedAnimation=false;
            void ObserveBlocked(){sawBlockedAnimation|=overlay.IsVisible||ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")>0;}
            view.ViewChanged+=ObserveBlocked;
            var before=surface.PageRanges;
            Pump(Task.WhenAll(Enumerable.Range(0,6).Select(_=>view.TurnAsync(-1))));
            view.ViewChanged-=ObserveBlocked;
            Check(!sawBlockedAnimation&&!view.IsTurning&&surface.PageRanges==before,
                "TXT first page rejects repeated previous input without animation or snapshots, wide="+boundaryWide);
            Pump(view.JumpAsync(100));Settle();before=surface.PageRanges;sawBlockedAnimation=false;
            view.ViewChanged+=ObserveBlocked;
            Pump(Task.WhenAll(Enumerable.Range(0,6).Select(_=>view.TurnAsync(1))));
            view.ViewChanged-=ObserveBlocked;
            Check(!sawBlockedAnimation&&!view.IsTurning&&surface.PageRanges==before,
                "TXT last page rejects repeated next input without animation or snapshots, wide="+boundaryWide);
            // Queue another outward move during the valid arrival animation.
            Pump(view.JumpAsync(0));Pump(view.TurnAsync(1));
            var animationStarts=0;
            void CountStarts(object? sender,Avalonia.AvaloniaPropertyChangedEventArgs e)
            {if(e.Property==Avalonia.Visual.IsVisibleProperty&&overlay.IsVisible)animationStarts++;}
            overlay.PropertyChanged+=CountStarts;
            var arrival=view.TurnAsync(-1);WaitUntil(()=>overlay.IsVisible);
            var queued=view.TurnAsync(-1);Pump(Task.WhenAll(arrival,queued));
            overlay.PropertyChanged-=CountStarts;
            Check(animationStarts==1&&!surface.CanTurnPrevious&&!view.IsTurning,"TXT queued outward input settles at the first page, wide="+boundaryWide);
        }
        view.SetWide(true);Pump(view.JumpAsync(0));Settle();
        var turning=view.TurnAsync(1);Check(view.IsTurning,"TXT uses the existing page-turn overlay");
        WaitUntil(()=>overlay.ContentReady||turning.IsCompleted);
        Check(overlay.ContentReady&&overlay.FixedGeometry&&overlay.IncomingTwoLeaves,"Animation receives both incoming A4 sheets");
        var underlay=(Image)typeof(TextReaderView).GetField("textTurnUnderlay",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(view)!;
        Check(underlay.IsVisible&&ReferenceEquals(underlay.Source,overlay.CurrentLeft.Image),
            "The old static sheet stays visible underneath the turning leaf");
        overlay.Progress=.45;
        using(var image=new RenderTargetBitmap(PixelSize.FromSize(surface.Bounds.Size,1)))
        {image.Render((Control)surface.Parent!);image.Save(Path.Combine(fixture,"turn-midpoint.png"));}
        Pump(turning);
        Check(!view.IsTurning&&surface.PageRanges==second&&ResourceBudget.Shared.Snapshot().GetValueOrDefault("turn-snapshot")==0,
            "Animated turn advances once and releases both snapshots");
        Pump(view.JumpAsync(0));
        var expected=initial;
        view.TurnAnimationEnabled=false;for(var i=0;i<4;i++){Pump(view.TurnAsync(1));expected=surface.PageRanges!.Value;}
        Pump(view.JumpAsync(0));view.TurnAnimationEnabled=true;
        Pump(Task.WhenAll(Enumerable.Range(0,4).Select(_=>view.TurnAsync(1))));
        Check(surface.PageRanges==expected&&!view.IsTurning,"Rapid repeated turns keep all four navigation requests");
        Pump(view.JumpAsync(0));
        IDisposable? pressure=null;
        void ExhaustSnapshots()
        {
            if(surface.Position==second.LeftStart&&pressure is null)
                pressure=ResourceBudget.Shared.Reserve("pagination-test",ResourceBudget.Shared.Limit-ResourceBudget.Shared.Used);
        }
        surface.ViewChanged+=ExhaustSnapshots;
        try{Pump(view.TurnAsync(1));}
        finally{surface.ViewChanged-=ExhaustSnapshots;pressure?.Dispose();}
        Check(surface.PageRanges==second&&!view.IsTurning,"Incoming snapshot resource refusal keeps one completed turn");
        Pump(view.JumpAsync(0));
        var boundary=surface.LeftPageText.Length;var query=denseText.Substring(boundary-3,12);
        var highlightStart=view.Document!.PreambleBytes+view.Document.Encoding.GetByteCount(denseText.AsSpan(0,boundary-3));
        var highlightEnd=view.Document.ByteAfterAsync(highlightStart,query.Length);Pump(highlightEnd);
        surface.HighlightText=query;surface.SetSearchHighlight(highlightStart,query.Length,highlightEnd.Result);
        Save("cross-page-highlight.png");
        Check(surface.LeftPageText.EndsWith(query[..3],StringComparison.Ordinal)&&surface.RightPageText.StartsWith(query[3..],StringComparison.Ordinal),
            "Search highlight can span the left/right page boundary");
        view.FindInput.Text="甲乙丙丁";Pump(view.FindAsync(false));
        Check(surface.Highlight is not null&&surface.LeftPageText.StartsWith("甲乙丙丁",StringComparison.Ordinal),"Find still navigates to its original byte position in double-page mode");
        Save("double-pages.png");
        bool PaperPixels(string hex)
        {
            using var image=new RenderTargetBitmap(PixelSize.FromSize(surface.Bounds.Size,1));image.Render(surface);
            using var stream=new MemoryStream();image.Save(stream);stream.Position=0;
            using var pixels=SkiaSharp.SKBitmap.Decode(stream);
            var color=SkiaSharp.SKColor.Parse(hex);
            return pixels.GetPixel(8,8)==color&&pixels.GetPixel((int)surface.RightPaper.Left+8,8)==color;
        }
        view.SetAppearance(new(){Size=24,LetterSpacing=2,LineSpacing=2,Background="#F5EBD8"});Settle();
        Check(surface.FontSize==24&&PaperPixels("#F5EBD8")&&surface.PageRanges!.Value.LeftEnd==surface.PageRanges.Value.RightStart,
            "Typography reflows both sheets and chosen paper color fills each sheet");
        host.Window.RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark;Pump(Task.Delay(20));
        Check(PaperPixels("#202124"),"Dark appearance colors both sheets");
        host.Window.RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Light;Pump(Task.Delay(20));
        Check(PaperPixels("#F5EBD8"),"Light appearance restores the selected color on both sheets");
        view.SetAppearance(new(){Size=8});surface.Highlight=null;
        host.Window.RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark;
        Settle();Save("pending-style-change.png");
        Check(surface.PageRanges is not null&&surface.FontSize==8,"Theme/highlight changes during a queued font reflow publish valid pages");
        host.Window.RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Light;
        var oldPosition=surface.Position;view.SetWide(false);Layout(host.Window,1200,900);Settle();
        Check(!surface.DoublePage&&surface.RetainedCharacters<=65536&&Math.Abs(surface.Position-oldPosition)<100&&surface.HighlightText=="甲乙丙丁"&&surface.RightPageText=="",
            "Switching to single-page pagination retains the byte position and search context");
        view.SetWide(true);Layout(host.Window,1200,900);Settle();
        Check(surface.DoublePage&&surface.PageRanges is not null,"Switching back to double-page mode rebuilds both sheets");
        var layer=(Canvas)typeof(TextReaderView).GetField("textTurnLayer",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(view)!;
        foreach(var wide in new[]{false,true})
        {
            view.SetAppearance(new());view.SetZoom(1);Open(dense,wide:wide);
            var first=surface.PageRanges!.Value;
            foreach(var target in new Control[]{surface,((Grid)((Control)surface.Parent!).Parent!).Children.OfType<ScrollBar>().Single()})
            foreach(var delta in new[]{new Vector(0,-1),new Vector(0,5),new Vector(2,-.2)})
            {
                var wheel=new PointerWheelEventArgs(target,new Avalonia.Input.Pointer(109,PointerType.Mouse,true),host.Window,
                    new Point(100,100),0,new PointerPointProperties(Avalonia.Input.RawInputModifiers.None,PointerUpdateKind.Other),KeyModifiers.None,delta);
                target.RaiseEvent(wheel);Pump(Task.Delay(10));
                Check(wheel.Handled&&surface.PageRanges==first&&!view.IsTurning,
                    $"Wheel is blocked on {(wide?"double":"single")} pages and {target.GetType().Name}: {delta}");
            }
            foreach(var size in new[]{new Size(760,800),new Size(1500,1100),new Size(2500,1800)})
            {
                host.Window.Width=size.Width;host.Window.Height=size.Height;Layout(host.Window,size.Width,size.Height);Settle();Pump(view.JumpAsync(0));
                view.SetZoom(1.5);Settle();var paperBounds=((Control)surface.Parent!).Bounds;var viewport=surface.Bounds.Size;var leaf=surface.LeftPaper;
                Check(Math.Abs(leaf.Width/leaf.Height-210d/297)<.002,$"A4 ratio adapts to {(wide?"two":"one")} pages at {size}");
                var start=surface.PageRanges!.Value;var task=view.TurnAsync(1);
                WaitUntil(()=>overlay.ContentReady||task.IsCompleted);
                Check(overlay.ContentReady&&overlay.IncomingTwoLeaves==wide&&overlay.CurrentRight.HasValue==wide,
                    $"The same animation renders {(wide?"two":"one")} prepared pages at {size}");
                foreach(var phase in new[]{0,.2,.5,.8,1})
                {
                    overlay.Progress=phase;((Control)surface.Parent!).UpdateLayout();
                    if(((Control)surface.Parent!).Bounds!=paperBounds||surface.Bounds.Size!=viewport||overlay.Bounds.Size!=viewport||layer.Bounds.Size!=viewport||overlay.CurrentLeft.Bounds!=leaf||overlay.IncomingLeftBounds!=leaf)
                        throw new Exception("Page or animation backing changes size during a turn");
                    if(phase is 0 or 1)
                    {
                        using var frame=new RenderTargetBitmap(PixelSize.FromSize(viewport,1));frame.Render(layer);
                        using var stream=new MemoryStream();frame.Save(stream);stream.Position=0;using var pixels=SkiaSharp.SKBitmap.Decode(stream);
                        foreach(var rect in wide?new[]{leaf,surface.RightPaper}:new[]{leaf})
                        foreach(var point in new[]{new Point(rect.Left+5,5),new Point(rect.Right-5,rect.Bottom-5)})
                            if(pixels.GetPixel((int)point.X,(int)point.Y)!=SkiaSharp.SKColors.White)
                                throw new Exception($"Snapshot changes paper coverage: wide={wide}, size={size}, phase={phase}, point={point}");
                    }
                }
                Check(overlay.CurrentLeft.SourceRegion.Right<=overlay.CurrentLeft.Image!.Size.Width&&overlay.CurrentLeft.SourceRegion.Bottom<=overlay.CurrentLeft.Image.Size.Height,
                    "Reduced snapshot pixels map onto the full-size paper without uncovered margins");
                overlay.Progress=.35;
                using(var bitmap=new RenderTargetBitmap(PixelSize.FromSize(viewport,1)))
                {bitmap.Render(layer);bitmap.Save(Path.Combine(fixture,$"{(wide?"double":"single")}-{size.Width}-turn.png"));}
                Pump(task);
                Check(surface.PageRanges!.Value.LeftStart==start.RightEnd&&!view.IsTurning,
                    $"Forward animation reaches exactly the next {(wide?"spread":"page")} at {size}");
                Pump(view.TurnAsync(-1));Check(surface.PageRanges==start,"Backward animation restores the same source range");
                view.SetZoom(1);Settle();
            }
            var resizing=view.TurnAsync(1);
            host.Window.Width=1000;host.Window.Height=950;Layout(host.Window,1000,950);Pump(resizing);Settle();
            Check(!view.IsTurning&&Math.Abs(surface.LeftPaper.Width/surface.LeftPaper.Height-210d/297)<.002,
                "Resizing during a turn cancels the old overlay and fits the current A4 ratio");
        }
        view.SetWide(true);Layout(host.Window,1000,950);Settle();
        var shortPath=Path.Combine(fixture,"short.txt");File.WriteAllText(shortPath,"短文😀\r\n");Open(shortPath);
        Check(surface.LeftPageText=="短文😀\r\n"&&surface.RightPageText==""&&!surface.CanTurnPrevious&&!surface.CanTurnNext,
            "Short books leave the second sheet blank and disable both turn directions");
        File.WriteAllText(shortPath,"");Open(shortPath);
        Check(surface.LeftPageText==""&&surface.RightPageText==""&&!surface.CanTurnNext,"Empty books show two blank sheets");
        if(realBook is not null)
        {
            foreach(var wide in new[]{false,true})
            {
            byte[] Hash(){using var input=File.OpenRead(realBook);return SHA256.HashData(input);}
            var hash=Hash();Open(realBook,wide:wide);
            Check(surface.LeftPageText.Length>0&&(wide?surface.RightPageText.Length>0:surface.RightPageText=="")&&surface.RetainedCharacters<=131072,
                $"User's real large TXT opens with {(wide?"two":"one")} bounded pages");
            var realFirst=surface.PageRanges;Pump(view.TurnAsync(1));Pump(view.TurnAsync(-1));
            Check(surface.PageRanges==realFirst,"Real large TXT returns to the exact first spread");
            Pump(view.JumpAsync(77));Pump(view.JumpAsync(100));
            Check(surface.PageRanges!.Value.RightEnd==view.Document!.Length&&Hash().SequenceEqual(hash),
                "Real TXT percentage/end navigation preserves source bytes");
            }
        }
        Open(dense);view.TurnAnimationEnabled=true;var interrupted=view.TurnAsync(1);view.Clear();Pump(interrupted);Settle();
        Check(view.Document is null&&!view.IsTurning&&ResourceBudget.Shared.Used==baseline,"Leaving TXT cancels pending pages and releases layouts/snapshots");
    }
}
