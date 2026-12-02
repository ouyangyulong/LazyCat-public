using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task PaperColorChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> Primary)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var output=Path.Combine(Directory.GetCurrentDirectory(),"work/reading-paper-colors-2026-11-05");Directory.CreateDirectory(output);
        async Task Settled()=>await (Task)typeof(EpubReaderView).GetField("layoutTransition",flags)!.GetValue(view)!;
        NativeWebView Peer()=>view.GetVisualDescendants().OfType<NativeWebView>().Single(x=>x.Name=="EpubSecondary");
        async Task<string?> Css(NativeWebView web,string property)=>await web.InvokeReadingScript("getComputedStyle(document.body)."+property);
        async Task Pair(string rgb,string label)
        {await Settled();Program.Check(await Css(Primary(),"backgroundColor")==rgb&&await Css(Peer(),"backgroundColor")==rgb,label);}
        async Task Save(string name)
        {
            if(!OperatingSystem.IsMacOS()&&!OperatingSystem.IsWindows())return;
            using var frame=await (Task<ResourceLease<WebPageSnapshot>>)typeof(EpubReaderView).GetMethod("CaptureLeavesAsync",flags)!.Invoke(view,[default(CancellationToken)])!;
            frame.Value.Image.Save(Path.Combine(output,name+".png"));
        }
        var settingsFile=Path.Combine(Program.Root,"colors.json");
        await File.WriteAllTextAsync(settingsFile,"{\"Background\":\"#FFFFFF\",\"Size\":22}");
        var store=new TextAppearanceSettingsStore(settingsFile);var old=store.Load();
        Program.Check(old.Background is null&&old.DarkBackground is null&&old.Size==22,"Legacy white maps to original without losing typography");
        var saved=old with{Background="#E4EDDF",DarkBackground="#202D27"};await store.SaveAsync(saved);
        Program.Check(new TextAppearanceSettingsStore(settingsFile).Load()==saved,"Light and dark paper preferences survive a fresh settings store independently");
        var source=Program.Fixture("paper-colors");
        using(var zip=ZipFile.Open(source,ZipArchiveMode.Update))
        {
            var css=zip.GetEntry("EPUB/book.css")!;string content;using(var reader=new StreamReader(css.Open()))content=reader.ReadToEnd();css.Delete();
            using var writer=new StreamWriter(zip.CreateEntry("EPUB/book.css").Open());writer.Write(content+"html{background-image:linear-gradient(#CCDDEE,#CCDDEE)}body{background:#CCDDEE}p{color:#111111;background:white}");
            var chapter=zip.GetEntry("EPUB/Text/第一章.xhtml")!;string markup;using(var reader=new StreamReader(chapter.Open()))markup=reader.ReadToEnd();chapter.Delete();
            using var chapterWriter=new StreamWriter(zip.CreateEntry("EPUB/Text/第一章.xhtml").Open());chapterWriter.Write(markup.Replace("</head>","<style>body{background:#DDCCBB}</style></head>"));
        }
        var hash=SHA256.HashData(File.ReadAllBytes(source));window.RequestedThemeVariant=ThemeVariant.Light;
        await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[source])!;
        await view.SetWideAsync(true);await view.JumpPageAsync(2);
        for(var i=0;i<1000&&view.TotalPages is null;i++)await Task.Delay(20);
        view.SetAppearance(view.Appearance with{Background=null,DarkBackground=null});await Pair("rgb(204, 221, 238)","Original restores authored backgrounds on both portrait leaves");
        Program.Check((await Primary().InvokeReadingScript("getComputedStyle(document.documentElement).backgroundImage"))?.StartsWith("linear-gradient")==true,"Original preserves an authored root background image");
        await view.JumpPageAsync(view.PageCount-1);
        Program.Check(await Css(Primary(),"backgroundColor")=="rgb(204, 221, 238)"&&await Css(Peer(),"backgroundColor")=="rgb(221, 204, 187)",
            "Original preserves different authored backgrounds across a chapter pair");
        await view.JumpPageAsync(2);
        var peerUrl=Peer().Source;var total=view.TotalPages;var page=view.PageIndex;
        foreach(var (name,color,_) in ReadingPaperColors.Light.Skip(1))
        {
            view.SetAppearance(view.Appearance with{Background=color});await Pair(Color.Parse(color!).ToRgbString(),"Light "+name+" applies to both leaves");
        }
        Program.Check(Peer().Source==peerUrl&&view.TotalPages==total&&view.PageIndex==page,"Color-only edits reuse the peer and retain page index and total");
        Program.Check(await Primary().InvokeReadingScript("getComputedStyle(document.documentElement).backgroundImage")=="none","Custom paper replaces the root background image until original is restored");
        Program.Check(await Primary().InvokeReadingScript("getComputedStyle(document.querySelector('p')).backgroundColor")=="rgba(0, 0, 0, 0)","A custom reading background is not covered by authored paragraph fills");
        view.SetAppearance(view.Appearance with{Background=null});await Pair("rgb(204, 221, 238)","Original removes the reader override after custom colors");
        Program.Check(await Primary().InvokeReadingScript("getComputedStyle(document.querySelector('p')).backgroundColor")=="rgb(255, 255, 255)","Original also restores authored paragraph backgrounds");
        await Save("epub-original");
        foreach(var (_,color,_) in ReadingPaperColors.Light.Skip(1))view.SetAppearance(view.Appearance with{Background=color});
        await Pair("rgb(232, 233, 237)","Rapid color changes publish the final choice on both leaves");
        view.SetAppearance(view.Appearance with{Background="#F5EBD8"});await Settled();
        window.RequestedThemeVariant=ThemeVariant.Dark;await Pair("rgb(32, 33, 36)","Dark original uses the default dark paper on both leaves");
        foreach(var (name,color,_) in ReadingPaperColors.Dark.Skip(1))
        {
            view.SetAppearance(view.Appearance with{DarkBackground=color});await Pair(Color.Parse(color!).ToRgbString(),"Dark "+name+" applies to both leaves");
            Program.Check(await Primary().InvokeReadingScript("getComputedStyle(document.querySelector('p')).color")=="rgb(232, 230, 227)","Dark "+name+" retains readable text over authored black ink");
            await Save("epub-dark-"+name);
        }
        await view.TurnAsync(1);await Pair("rgb(36, 45, 56)","The next spread keeps the chosen dark color");
        window.RequestedThemeVariant=ThemeVariant.Light;await Pair("rgb(245, 235, 216)","Theme switch restores the independent light preference");
        window.RequestedThemeVariant=ThemeVariant.Dark;await Pair("rgb(36, 45, 56)","Switching back restores the independent dark preference");
        var panel=new TextAppearancePanel(view.Appearance);var host=new Window{Content=panel,Width=280,Height=360,RequestedThemeVariant=ThemeVariant.Dark};host.Show();await Task.Delay(50);
        var choices=panel.FindControl<StackPanel>("ColorChoices")!;
        Program.Check(choices.Children.OfType<Button>().Select(b=>Avalonia.Automation.AutomationProperties.GetName(b)).SequenceEqual(new[]{"原色","深褐","墨绿","蓝灰"}),"Dark panel exposes exactly the four named choices");
        TextAppearanceSettings? published=null;panel.AppearanceChanged+=value=>published=value;
        choices.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.Check(published?.DarkBackground is null&&published?.Background=="#F5EBD8","Dark original clears only the dark selection");
        host.RequestedThemeVariant=ThemeVariant.Light;await Task.Delay(30);
        Program.Check(choices.Children.OfType<Button>().Select(b=>Avalonia.Automation.AutomationProperties.GetName(b)).SequenceEqual(new[]{"原色","淡黄","淡绿","淡灰"}),"Light panel exposes exactly the four named choices");
        using(var shot=new RenderTargetBitmap(PixelSize.FromSize(panel.Bounds.Size,2),new Vector(192,192))){shot.Render(panel);shot.Save(Path.Combine(output,"panel-light.png"));}
        host.RequestedThemeVariant=ThemeVariant.Dark;await Task.Delay(30);
        using(var shot=new RenderTargetBitmap(PixelSize.FromSize(panel.Bounds.Size,2),new Vector(192,192))){shot.Render(panel);shot.Save(Path.Combine(output,"panel-dark.png"));}
        host.Close();
        Program.Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))),"Reading themes never rewrite the source EPUB");
        if(Program.SamplePath is { } sample)
        {
            var sampleHash=SHA256.HashData(File.ReadAllBytes(sample));
            await (Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[sample])!;
            await view.SetWideAsync(true);await view.NavigateAsync(Math.Min(10,view.Document!.Spine.Count-1));await view.JumpPageAsync(2);
            view.SetAppearance(view.Appearance with{DarkBackground="#202D27"});await Pair("rgb(32, 45, 39)","Actual sample applies dark green to both portrait leaves");
            await Save("epub-sample-dark-green");
            Program.Check(sampleHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(sample))),"Actual sample remains byte-for-byte unchanged");
        }
    }
}

internal static class TestColorFormatting
{
    public static string ToRgbString(this Color c)=>$"rgb({c.R}, {c.G}, {c.B})";
}
