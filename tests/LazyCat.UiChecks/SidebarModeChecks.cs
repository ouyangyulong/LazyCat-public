using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckSidebarModes(string fixture)
    {
        for(var index=0;index<40;index++) Directory.CreateDirectory(Path.Combine(fixture,$"章节 {index:00}"));
        var store = new WindowSettingsStore(Path.Combine(fixture,"window.json"));
        MainWindow Create() => new(new RecentFilesStore(Path.Combine(fixture,"recent.json")),
            windowSettings:store, locationProvider:()=>[new BrowserLocation("测试资料",fixture)]);
        var window=Create();window.Show();Layout(window,1300,900);
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        object? Call(string name,params object?[] args)=>typeof(MainWindow).GetMethods(flags).Single(m=>m.Name==name&&m.GetParameters().Length==args.Length).Invoke(window,args);
        Popup Popup(string name)=>(Popup)typeof(MainWindow).GetField(name,flags)!.GetValue(window)!;
        void StopTimer()=>((Avalonia.Threading.DispatcherTimer)typeof(MainWindow).GetField("sidebarDismissTimer",flags)!.GetValue(window)!).Stop();
        void Modes(bool nav,bool props,bool icons)
        {
            Pump((Task)Call("ApplySidebarOptionsAsync",nav,props,icons)!);Layout(window);StopTimer();
            if(nav&&props) window.FindControl<Button>("SidebarFilesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(props&&!window.FindControl<Border>("PropertiesCard")!.IsVisible)
                window.FindControl<Button>("SidebarPropertiesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout(window);Pump(Task.Delay(20));StopTimer();
        }
        void Snapshot(Control control,string name)
        {
            using var bitmap=new RenderTargetBitmap(PixelSize.FromSize(control.Bounds.Size,1));
            bitmap.Render(control);bitmap.Save(Path.Combine(fixture,name));
        }
        try
        {
            var host=window.FindControl<Grid>("SidebarHost")!;
            var sidebar=window.FindControl<DockPanel>("Sidebar")!;
            var card=window.FindControl<Border>("PropertiesCard")!;
            var grid=window.FindControl<Grid>("ContentGrid")!;
            var tree=window.FindControl<VirtualFolderTree>("FolderTree")!;
            Pump((Task)Call("OpenDirectory",fixture,null)!);Layout(window);Pump(Task.Delay(100));
            var roots=tree.ItemsSource;
            var selected=(FolderNode)tree.SelectedItem!;
            selected.IsExpanded=true;Pump(selected.LoadChildrenAsync());Layout(window);Pump(Task.Delay(100));
            var scroll=tree.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.Offset=new Vector(0,160);Layout(window);var offset=scroll.Offset;
            Check(offset.Y>0 && selected.Children.Count>30,"The mode checks exercise a genuinely expanded and scrolled file tree");
            foreach(var icons in new[]{false,true})
            foreach(var nav in new[]{false,true})
            foreach(var props in new[]{false,true})
            {
                Modes(nav,props,icons);
                var actualNav=nav&&props;
                var rail=52;
                Check(Math.Abs(grid.ColumnDefinitions[0].ActualWidth-(actualNav?rail:rail+300))<1,
                    $"Each pinned panel reserves width independently; two floating panels reserve only the rail ({nav},{props},{icons})");
                Check(Math.Abs(sidebar.Bounds.Height-host.Bounds.Height)<1 && Math.Abs(card.Bounds.Height-320)<1,
                    "Properties overlay the bottom without shortening navigation");
                Check(Popup("sidebarFloatPopup").IsOpen==actualNav && Popup("propertiesFloatPopup").IsOpen==(!actualNav&&props),
                    "Floating layers follow both independent mode choices");
                foreach(var popup in new[]{Popup("sidebarFloatPopup"),Popup("propertiesFloatPopup")}.Where(p=>p.IsOpen))
                    Check(!popup.IsUsingOverlayLayer,"Floating navigation uses a native popup above embedded web/media surfaces");
                if(actualNav)
                {
                    var railControl=window.FindControl<Border>("SidebarRail")!;
                    var expected=railControl.PointToScreen(new Point(railControl.Bounds.Width,0));
                    var actual=host.PointToScreen(default);
                    Check(Math.Abs(actual.X-expected.X)<=2 && Math.Abs(actual.Y-expected.Y)<=2,
                        "The native floating layer aligns with the rail's top-right corner on screen");
                }
                var button=window.FindControl<Button>("SidebarFilesButton")!;
                Check(((StackPanel)button.Content!).Children.OfType<TextBlock>().All(t=>t.IsVisible!=icons)
                    && ReferenceEquals(roots,tree.ItemsSource)&&ReferenceEquals(selected,tree.SelectedItem)&&selected.IsExpanded
                    && tree.GetVisualDescendants().OfType<ScrollViewer>().First().Offset==offset,
                    "Mode and icon changes preserve the same file tree, selection and scroll position");
                Check(store.Load().SidebarFloating==actualNav && store.Load().PropertiesFloating==props && store.Load().SidebarIconsOnly==icons,
                    "All three sidebar options persist together");
            }
            Modes(true,true,false);
            Snapshot(host,"floating-sidebar.png");
            var width=grid.ColumnDefinitions[2].ActualWidth;
            Call("ToggleSidebar");Layout(window);
            Check(!Popup("sidebarFloatPopup").IsOpen && grid.ColumnDefinitions[2].ActualWidth==width,
                "Closing floating navigation preserves the reading width");
            Call("ToggleSidebar");Layout(window);Pump(Task.Delay(100));
            Check(Popup("sidebarFloatPopup").IsOpen,"The rail reopens the floating content layer");
            Modes(false,true,false);
            Snapshot((Control)window.Content!,"floating-properties-base.png");
            Snapshot(card,"floating-properties.png");
            var bookmark=window.FindControl<Button>("TextBookmarkButton")!;
            Check(bookmark.HorizontalAlignment==Avalonia.Layout.HorizontalAlignment.Left && window.FindControl<Button>("TextAppearanceButton") is null,
                "Reading keeps the bookmark control and removes the Aa button");
            window.FindControl<Button>("SidebarSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump(Task.Delay(100));
            var settings=(Window)typeof(MainWindow).GetField("sidebarSettingsWindow",flags)!.GetValue(window)!;
            Check(settings.IsVisible&&!Popup("propertiesFloatPopup").IsOpen,"Settings opens a real window above floating panels");
            Console.WriteLine($"SETTINGS bounds={settings.Bounds} desired={(settings.Content is Control c?c.DesiredSize:default)}");
            Check(settings.Content is ScrollViewer { Content: PreviewSettingsPanel },
                "The settings window hosts the shared settings panel");
            Snapshot(settings,"sidebar-settings.png");settings.Close();Pump(Task.Delay(100));
            Check(Popup("propertiesFloatPopup").IsOpen,"Closing settings restores the prior floating property panel");
            Modes(true,true,true);window.Close();window=Create();window.Show();Layout(window);Pump(Task.Delay(150));
            Check(!Popup("sidebarFloatPopup").IsOpen&&Math.Abs(window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[0].ActualWidth-52)<1,
                "Restart restores floating mode and icon choice while leaving floating panels hidden");
        }
        finally{window.Close();}
    }
}
