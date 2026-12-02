using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckReaderViewport(string fixture)
    {
        var path=Path.Combine(fixture,"capacity.txt");File.WriteAllText(path,new string('汉',50000),new UTF8Encoding(false));
        var window=new MainWindow(new RecentFilesStore(Path.Combine(fixture,"recent.json")),
            sortSettings:new SortSettingsStore(Path.Combine(fixture,"sort.json")),thumbnailSettings:new ThumbnailSettingsStore(Path.Combine(fixture,"thumb.json")),
            themeSettings:new ThemeSettingsStore(Path.Combine(fixture,"theme.json")),playbackSettings:new PlaybackSettingsStore(Path.Combine(fixture,"play.json")),
            windowSettings:new WindowSettingsStore(Path.Combine(fixture,"window.json")),locationProvider:()=>[])
            {ShowInTaskbar=false,Opacity=0,Position=new PixelPoint(-20000,-20000)};
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        object? Call(string name,params object?[] args)=>typeof(MainWindow).GetMethod(name,flags)!.Invoke(window,args);
        void Panels(bool visible)
        {
            if(window.FindControl<FilePropertiesPanel>("PropertiesPanel")!.IsVisible!=visible)Call("TogglePropertiesClick",null,new RoutedEventArgs());
            if((bool)typeof(MainWindow).GetField("sidebarVisible",flags)!.GetValue(window)! != visible)Call("ToggleSidebar");
        }
        void Minimum()
        {
            for(var i=0;i<3;i++)
            {
                window.Width=window.MinWidth;window.Height=window.MinHeight;Pump(Task.Delay(40));
                Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            }
        }
        var view=window.FindControl<TextReaderView>("TextView")!;
        var reader=window.FindControl<Grid>("ReaderArea")!;
        var grid=window.FindControl<Grid>("ContentGrid")!;
        bool MeetsMinimum()
        {
            var root=(Control)window.Content!;var inset=Math.Max(0,window.Bounds.Width-root.Bounds.Width);
            var actions=window.FindControl<StackPanel>("ReadingActions")!;
            var actionWidth=actions.IsVisible?actions.Bounds.Width+actions.Margin.Left+actions.Margin.Right:0;
            var expectedWidth=Math.Min(1280,Math.Max(1,window.MaxWidth-inset-(grid.ColumnDefinitions[0].ActualWidth+grid.ColumnDefinitions[1].ActualWidth)-actionWidth));
            var chrome=window.Bounds.Height-reader.Bounds.Height;
            var expectedHeight=Math.Min(720,window.MaxHeight-chrome);
            return reader.Bounds.Width>=expectedWidth-.5&&reader.Bounds.Height>=expectedHeight-.5;
        }
        void Snapshot(string name)
        {
            using var bitmap=new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1));
            window.Opacity=1;bitmap.Render(window);bitmap.Save(Path.Combine(fixture,name));window.Opacity=0;
        }
        try
        {
            window.Show();Pump((Task)Call("OpenFilePath",path)!,30000);Panels(false);Minimum();
            Console.WriteLine($"NATIVE max={window.MaxWidth}x{window.MaxHeight}; client={window.ClientSize}; reader={reader.Bounds.Size}; min={window.MinWidth}x{window.MinHeight}");
            Check(MeetsMinimum(),"Closing both panels reserves a 1280 by 720 reading target excluding toolbars, within the available work area");
            Check(window.MinWidth>=Math.Min(window.MaxWidth,1280)&&window.MinHeight>=Math.Min(window.MaxHeight,720),"Window minimum includes actual content borders, navigation and status heights");
            Snapshot("minimum-no-panels.png");
            Panels(true);Minimum();
            Check(MeetsMinimum()&&reader.Bounds.Width+52>=grid.ColumnDefinitions[2].MinWidth-.5
                &&grid.ColumnDefinitions[0].ActualWidth>=351.5,"Visible panels get their own width while the center respects the work-area limit");
            Panels(false);Minimum();
            Call("PageLayoutClick",null,new RoutedEventArgs());Minimum();
            Check(MeetsMinimum(),"Double-page mode keeps the same minimum reading viewport");
            var image=Path.Combine(fixture,"image.png");
            using(var pixels=new SkiaSharp.SKBitmap(800,1200))
            {using var canvas=new SkiaSharp.SKCanvas(pixels);canvas.Clear(SkiaSharp.SKColors.Wheat);using var encoded=pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png,100);File.WriteAllBytes(image,encoded.ToArray());}
            Pump((Task)Call("OpenFilePath",image)!,30000);Minimum();
            Check(MeetsMinimum(),"Image reading uses the same minimum viewport");
            var pdf=SchedulingPdf(fixture);Pump((Task)Call("OpenFilePath",pdf)!,30000);Minimum();
            Check(MeetsMinimum(),"PDF reading uses the same minimum viewport");
            Pump((Task)Call("OpenFilePath",path)!,30000);Minimum();
            Call("FitWindowToWorkArea",new PixelRect(0,0,1100,700),1d,false);Minimum();
            Check(window.Width<=1100&&window.Height<=700&&reader.Bounds.Width<1280&&reader.Bounds.Height<720,
                "A smaller work area remains the upper bound without an oversized window");
            Check(Math.Abs(view.Surface.LeftPaper.Width/view.Surface.LeftPaper.Height-210d/297)<.003,
                "Fallback on a small screen retains the paper ratio");
            Panels(true);grid.ColumnDefinitions[0].Width=new GridLength(700);Minimum();
            Check(grid.ColumnDefinitions[0].ActualWidth+grid.ColumnDefinitions[1].ActualWidth+reader.Bounds.Width<=window.Bounds.Width+.5,
                "A previously wide sidebar is constrained instead of pushing reading outside a small work area");
            Call("ShowFolderView");Minimum();
            Check(MeetsMinimum()&&window.MinHeight==window.MaxHeight,"Leaving reading retains the same global minimum, limited by the small work area");
        }
        finally{window.Close();}

        var reading=new TextReaderView{Width=1280,Height=720,TurnAnimationEnabled=false};
        using var host=new TestWindow(new Canvas{Children={reading}});
        host.Window.Width=1300;host.Window.Height=760;Layout(host.Window,1300,760);
        var opening=TextDocument.OpenAsync(path,"auto",default);Pump(opening);Pump(reading.OpenAsync(opening.Result,false,0,default));
        void Settled(){Pump(Task.Delay(30));WaitUntil(()=>!reading.Surface.IsLoading&&!reading.Interaction.Formatting&&!reading.Interaction.Turning);}
        var measurements=new List<object>();
        try
        {
            foreach(var wide in new[]{false,true})
            {
                reading.SetWide(wide);Layout(host.Window,1300,760);Settled();Pump(reading.JumpAsync(0));
                var paper=reading.Surface.LeftPaper;
                Check(reading.Bounds.Size==new Size(1280,720)&&Math.Abs(paper.Width-497.7777778)<.01&&Math.Abs(paper.Height-704)<.01,
                    $"1280x720 fits {(wide?"two":"one")} proportional papers at 497.78 by 704");
                foreach(var margin in new[]{16d,24d,36d,48d})
                {
                    var width=paper.Width-margin*2;var height=paper.Height-margin*2;
                    var lineHeight=(double)typeof(TextReadingSurface).GetProperty("PageLineHeight",flags)!.GetValue(reading.Surface)!;
                    using var text=GlyphSafeText.CreateLayout(new string('汉',4096),Typeface.Default,18,Brushes.Black,width,lineHeight,maxLines:2);
                    var columns=text.TextLines[0].Length;var rows=(int)Math.Floor(height/lineHeight);
                    measurements.Add(new{Wide=wide,Margin=margin,PaperWidth=paper.Width,PaperHeight=paper.Height,BodyWidth=width,BodyHeight=height,FontSize=18,Columns=columns,Rows=rows,FullCjkCapacity=columns*rows});
                    Console.WriteLine($"CAPACITY wide={wide} margin={margin} paper={paper.Size} body={width:F2}x{height:F2} columns={columns} rows={rows} fullCjk={columns*rows}");
                    if(margin==24)Check(columns==24&&rows==22&&reading.Surface.LeftPageText.Length==columns*rows,
                        "Default size-18 text and 24-unit margins render 24 CJK characters by 22 lines per page");
                }
            }
            reading.SetWide(false);Settled();
            reading.SetAppearance(new(){Size=72,LetterSpacing=10,LineSpacing=3});
            reading.SetZoom(3);
            Check(reading.Zoom==1,"TXT rejects zoom while typography reflow owns the foreground interaction");
            Settled();reading.SetZoom(3);Settled();Pump(reading.JumpAsync(0));
            Check(reading.Zoom==3&&reading.Surface.FontSize==216,"TXT accepts 300 percent zoom after typography settles using the requested size-72 font");
            var largest=TextPageLayouts(reading.Surface).First();
            Console.WriteLine($"EXTREME size={reading.Surface.FontSize} spacing=10 lineSpacing=3 columns={largest.TextLines[0].Length} firstPage={reading.Surface.LeftPageText.Length}");
            Check(largest.TextLines[0].Length==1&&reading.Surface.LeftPageText.Length==1,
                "Largest allowed size, zoom and spacing reduce the same page to one CJK character, so 24 is not a global lower bound");
            measurements.Add(new{Wide=false,Margin=24,FontSize=72,Zoom=3,LetterSpacing=10,LineSpacing=3,Columns=largest.TextLines[0].Length,FullCjkCapacity=reading.Surface.LeftPageText.Length});
            File.WriteAllText(Path.Combine(fixture,"capacity.json"),JsonSerializer.Serialize(measurements,new JsonSerializerOptions{WriteIndented=true}));
        }
        finally{reading.Clear();}
    }
}
