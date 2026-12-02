using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckGlobalLayout(string fixture)
    {
        for(var i=0;i<80;i++)Directory.CreateDirectory(Path.Combine(fixture,$"章节 {i:00}"));
        var textPath=Path.Combine(fixture,"阅读.txt");File.WriteAllText(textPath,string.Concat(Enumerable.Repeat("正文、书签与字号面板检查。\n",1000)));
        var window=new MainWindow(new RecentFilesStore(Path.Combine(fixture,"recent.json")),
            windowSettings:new WindowSettingsStore(Path.Combine(fixture,"window.json")),locationProvider:()=>[new BrowserLocation("测试资料",fixture)])
            {RequestedThemeVariant=ThemeVariant.Light};
        window.Show();Pump(Task.Delay(100));
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        object? Call(string name,params object?[] args)=>typeof(MainWindow).GetMethods(flags).Single(m=>m.Name==name&&m.GetParameters().Length==args.Length).Invoke(window,args);
        void Arrange(){Layout(window,window.ClientSize.Width,window.ClientSize.Height);Pump(Task.Delay(50));}
        void Snapshot(string name){var root=(Control)window.Content!;using var b=new RenderTargetBitmap(PixelSize.FromSize(root.Bounds.Size,1));b.Render(root);b.Save(Path.Combine(fixture,name));}
        try
        {
            Arrange();
            var grid=window.FindControl<Grid>("ContentGrid")!;
            var body=window.FindControl<Grid>("ReaderArea")!;
            Check(grid.ColumnDefinitions[2].MinWidth>=Math.Min(1280,window.MaxWidth-357)-1
                &&window.MinHeight>=Math.Min(720,window.MaxHeight),"Browsing applies the same global content minimum as reading");
            window.Width=400;window.Height=300;Pump(Task.Delay(100));Arrange();
            Check(window.ClientSize.Width>=window.MinWidth-1&&window.ClientSize.Height>=window.MinHeight-1,
                "The native main window cannot shrink below the global minimum");
            Pump((Task)Call("OpenDirectory",fixture,null)!);Arrange();
            var tree=window.FindControl<VirtualFolderTree>("FolderTree")!;
            var node=(FolderNode)tree.SelectedItem!;node.IsExpanded=true;Pump(node.LoadChildrenAsync());Arrange();
            var scroll=tree.GetVisualDescendants().OfType<ScrollViewer>().First();
            var card=window.FindControl<Border>("PropertiesCard")!;
            var host=window.FindControl<Grid>("SidebarHost")!;
            Check(tree.TranslatePoint(new Point(0,tree.Bounds.Height),host)!.Value.Y<=card.Bounds.Y+1,
                "Fixed properties leave the file tree an unobscured scrolling viewport");
            // Windows can append native drive branches below the fixture branch.
            // Reveal its last item and check the actual clipped viewport geometry.
            var lastFolder=node.Children.Single(child=>child.Name=="章节 79");
            tree.Reveal(lastFolder);Arrange();
            var last=tree.GetRealizedContainers().OfType<ListBoxItem>().FirstOrDefault(c=>ReferenceEquals(c.Content,lastFolder));
            Check(scroll.Offset.Y>0&&last is not null&&last.TranslatePoint(default,tree)!.Value.Y>=-1
                &&last.TranslatePoint(new Point(0,last.Bounds.Height),host)!.Value.Y<=card.Bounds.Y+1,
                "The last folder in the opened branch can be scrolled fully above the fixed property panel");
            var content=(Control)window.Content!;
            // Windows keeps the native window on the real monitor. Constrain
            // its content to exercise the same short-viewport layout directly.
            if(OperatingSystem.IsWindows())content.Height=360;
            else
            {
                Call("FitWindowToWorkArea",new PixelRect(0,0,1100,480),1d,false);
                window.Width=window.MinWidth;window.Height=window.MinHeight;
            }
            Arrange();
            var rail=window.FindControl<ScrollViewer>("SidebarIndexScroller")!;
            Check(rail.Extent.Height>rail.Viewport.Height,$"A short screen makes the entire rail scroll instead of overlapping entries ({rail.Extent}, {rail.Viewport})");
            var wheelTarget=rail.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            var wheel=new PointerWheelEventArgs(wheelTarget,new Avalonia.Input.Pointer(109,PointerType.Mouse,true),window,new Point(20,120),0,
                new PointerPointProperties(RawInputModifiers.None,PointerUpdateKind.Other),KeyModifiers.None,new Vector(0,-3));
            wheelTarget.RaiseEvent(wheel);Arrange();
            Console.WriteLine($"RAIL extent={rail.Extent} viewport={rail.Viewport} offset={rail.Offset} handled={wheel.Handled}");
            Check(wheel.Handled&&rail.Offset.Y>0,"Mouse-wheel input scrolls the short rail");
            rail.Offset=new Vector(0,rail.Extent.Height);Arrange();
            var expand=window.FindControl<Button>("SidebarExpandButton")!;var p=expand.TranslatePoint(default,rail)!.Value;
            Check(p.Y>=-1&&p.Y+expand.Bounds.Height<=rail.Viewport.Height+1,"Scrolling reaches the bottom rail action");
            Console.WriteLine($"SMALL host={host.Bounds} card={card.Bounds} tree={tree.Bounds} margin={tree.Margin}");
            Check(card.Bounds.Height<320&&tree.Bounds.Height>=WindowLayoutMetrics.MinimumNavigationHeight-1,
                "Small-screen fallback preserves usable navigation while properties retain internal scrolling");
            Snapshot("small-screen.png");
            if(OperatingSystem.IsWindows())content.ClearValue(Layoutable.HeightProperty);
            Call("ConstrainWindow",false);window.Width=window.MinWidth;window.Height=window.MinHeight;Arrange();
            Pump((Task)Call("OpenFilePath",textPath)!,30000);
            var text=window.FindControl<TextReaderView>("TextView")!;
            WaitUntil(()=>!text.Surface.IsLoading&&!text.Interaction.Formatting&&text.Interaction.CanNavigate,30000);Arrange();
            var glyph=window.FindControl<Avalonia.Controls.Shapes.Path>("TextBookmarkGlyph")!;
            var sidebarGlyph=window.FindControl<Avalonia.Controls.Shapes.Path>("SidebarBookmarkGlyph")!;
            var button=window.FindControl<Button>("TextBookmarkButton")!;
            Check(ReferenceEquals(glyph.Data,sidebarGlyph.Data)&&glyph.Width==sidebarGlyph.Width&&glyph.Height==sidebarGlyph.Height,
                "The sidebar and reading bookmark share one original ribbon geometry and size");
            var center=glyph.TranslatePoint(glyph.Data!.Bounds.Center,button)!.Value;
            Check(Math.Abs(center.X-button.Bounds.Width/2)<.5&&Math.Abs(center.Y-button.Bounds.Height/2)<.5,
                "The actual bookmark outline is centered horizontally and vertically in its reading button");
            Snapshot("reader-controls.png");
            Check(window.FindControl<Button>("TextAppearanceButton") is null,"Reading keeps typography in the shared settings window");
            Call("TextAppearanceClick",null,new RoutedEventArgs());Pump(Task.Delay(120));
            var settings=window.OwnedWindows.Single();
            Check(settings.Content is ScrollViewer { Content: PreviewSettingsPanel { TypographyPanel: not null } },
                "The typography command opens the settings font tab");
            settings.Close();WaitUntil(()=>!text.Interaction.Formatting,30000);Call("ShowFolderView");Arrange();
            Check(window.MinHeight>=Math.Min(720,window.MaxHeight)&&grid.ColumnDefinitions[2].MinWidth>=Math.Min(1280,window.MaxWidth-357)-1,
                "Returning from reading retains the global browsing minimum");
        }
        finally{window.Close();}
    }
}
