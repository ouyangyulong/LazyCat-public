using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Controls.ApplicationLifetimes;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    // These checks inspect the actual browser DOM rather than the removed paragraph ListBox.
    private static NativeWebView NativeEpub(EpubReaderView view)=>view.GetVisualDescendants().OfType<NativeWebView>().Single();
    private static async Task<string?> EpubJs(EpubReaderView view,string code)=>await NativeEpub(view).InvokeScript(code);
    private static async Task EpubWait(EpubReaderView view,string code)
    {
        for(var i=0;i<150;i++){if(await EpubJs(view,code)=="true")return;await Task.Delay(100);}
        throw new TimeoutException("Native EPUB condition: "+code);
    }
    private static int RunNativeEpubChecks(string[] args)
    {
        NativeEpubCheckApp.Arguments=args;
        return AppBuilder.Configure<NativeEpubCheckApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
    private sealed class NativeEpubCheckApp : LazyCat.App
    {
        public static string[] Arguments=[];
        public override void OnFrameworkInitializationCompleted()
        {
            var desktop=(IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
            desktop.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            var dummy=new Window{Width=1,Height=1,ShowInTaskbar=false,Opacity=0};desktop.MainWindow=dummy;
            dummy.Opened+=async(_,_)=>
            {
                await Task.Yield();
                try
                {
                    var fixture=Directory.CreateDirectory(Path.GetFullPath(Arguments[1])).FullName;
                    if(Arguments[0]=="--epub-css-ui")await CheckEpubCssAsync(fixture);
                    else if(Arguments[0]=="--epub-font-scope")await CheckEpubFontScopeAsync(fixture);
                    else if(Arguments[0]=="--epub-position-ui")await CheckEpubPositionAsync(fixture);
                    else if(Arguments[0]=="--core-reuse-ui")await CheckCoreReuseUiAsync(fixture);
                    else await CheckEpubAsync(fixture,Arguments[2]);
                    desktop.Shutdown();
                }
                catch(Exception error){Console.Error.WriteLine(error);desktop.Shutdown(1);}
            };
        }
    }
    private sealed class EpubTestHost : IDisposable
    {
        public Window Window{get;}
        public EpubTestHost(Control view){Window=new Window{Title="EPUB Native validation",Content=view,Width=900,Height=780,ShowInTaskbar=false};Window.Show();}
        public void Dispose()=>Window.Close();
    }
    private static string NativeEpubFixture(string fixture,string name,string body,string css="",string second="<p>Last</p>",bool cover=false)
    {
        var path=Path.Combine(fixture,name+".epub");File.Delete(path);
        using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
        void Part(string n,string text){using var w=new StreamWriter(zip.CreateEntry(n).Open());w.Write(text);}
        Part("META-INF/container.xml","<container><rootfiles><rootfile full-path='book.opf'/></rootfiles></container>");
        Part("book.opf","<package><metadata><title>Native test</title></metadata><manifest><item id='a' href='chapter.xhtml' media-type='application/xhtml+xml'/><item id='b' href='last.xhtml' media-type='application/xhtml+xml'/></manifest><spine><itemref idref='a'/><itemref idref='b'/></spine>"+(cover?"<guide><reference type='cover' href='chapter.xhtml'/></guide>":"")+"</package>");
        Part("chapter.xhtml","<html xmlns='http://www.w3.org/1999/xhtml'><head><style>"+css+"</style></head><body>"+body+"</body></html>");
        Part("last.xhtml","<html xmlns='http://www.w3.org/1999/xhtml'><body>"+second+"</body></html>");
        return path;
    }
    private static async Task CheckEpubAsync(string fixture,string sources)
    {
        var files=Directory.GetFiles(sources,"*.epub");Check(files.Length>0,"EPUB validation samples exist");
        var window=new MainWindow(new RecentFilesStore(Path.Combine(fixture,"recent.json")),thumbnailSettings:new ThumbnailSettingsStore(Path.Combine(fixture,"thumb.json")),locationProvider:()=>[]){Width=1200,Height=850};
        window.Show();const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        try
        {
            foreach(var file in files)
            {
                var hash=SHA256.HashData(File.ReadAllBytes(file));
                var opening=(Task)typeof(MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(window,[file])!;await opening;
                var view=window.FindControl<EpubReaderView>("EpubView")!;
                Check(view.Document is not null&&view.IsVisible,"Production EPUB file open");
                Check(NativeEpub(view).GetType().Assembly.GetName().Name=="Avalonia.Controls.WebView","Official renderer assembly");
                Check(await EpubJs(view,"document.documentElement.getAttribute('data-lazycat-rendered')")=="ready","Native markup loaded");
                for(var i=0;i<view.Document!.Spine.Count;i++)
                {await view.NavigateAsync(i);Check(view.ChapterIndex==i&&await EpubJs(view,"document.documentElement.getAttribute('data-lazycat-rendered')")=="ready","Native spine chapter "+i);}
                var contents=(Task)typeof(MainWindow).GetMethod("EnsureDocumentContentsAsync",flags)!.Invoke(window,null)!;await contents;
                Check(window.FindControl<TreeView>("DocumentContentsTree")!.ItemsSource is not null,"Shared contents model");
                typeof(MainWindow).GetMethod("ShowFolderView",flags)!.Invoke(window,null);
                Check(view.Document is null&&!view.GetVisualDescendants().OfType<NativeWebView>().Any(),"Returning releases native view");
                Check(SHA256.HashData(File.ReadAllBytes(file)).SequenceEqual(hash),"Source EPUB unchanged");
            }
        }
        finally{window.Close();}
    }
}
