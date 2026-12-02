using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using LazyCat;
using LazyCat.Core;

internal static partial class Program
{
    private static void CheckSidebarFeedback(string fixture)
    {
        var store=new WindowSettingsStore(Path.Combine(fixture,"window.json"));
        MainWindow Create()=>new(new RecentFilesStore(Path.Combine(fixture,"recent.json")),windowSettings:store,locationProvider:()=>[]);
        var window=Create();window.Show();Layout(window,1100,800);
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        object? Call(string name,params object?[] args)=>typeof(MainWindow).GetMethods(flags).Single(m=>m.Name==name&&m.GetParameters().Length==args.Length).Invoke(window,args);
        Popup Popup(string name)=>(Popup)typeof(MainWindow).GetField(name,flags)!.GetValue(window)!;
        void StopTimer()=>((Avalonia.Threading.DispatcherTimer)typeof(MainWindow).GetField("sidebarDismissTimer",flags)!.GetValue(window)!).Stop();
        void Click(string name){window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Layout(window);StopTimer();}
        void Pin(string name,bool pinned)
        {
            var pin=window.FindControl<ToggleButton>(name)!;pin.IsChecked=pinned;pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(((LatestWorkQueue)typeof(MainWindow).GetField("sidebarLayoutWork",flags)!.GetValue(window)!).WhenIdle);
            Layout(window);StopTimer();
        }
        void Snapshot(Control control,string name)
        {
            using var bitmap=new RenderTargetBitmap(PixelSize.FromSize(control.Bounds.Size,1));bitmap.Render(control);bitmap.Save(Path.Combine(fixture,name));
        }
        try
        {
            Check(window.FindControl<ToggleButton>("SidebarPinButton")!.IsChecked==true&&window.FindControl<ToggleButton>("PropertiesPinButton")!.IsChecked==true,
                "Both fixed panels expose pressed pin buttons");
            var shell=window.FindControl<Grid>("SidebarShell")!;
            var toolbar=(Avalonia.Controls.Shapes.Path)window.FindControl<Button>("OpenFileButton")!.Content!;
            foreach(var name in new[]{"SidebarFilesButton","SidebarContentsButton","SidebarBookmarksButton","SidebarPropertiesButton","SidebarThemeButton","SidebarSettingsButton","SidebarExpandButton","SidebarPinButton","PropertiesPinButton"})
            {
                var button=window.FindControl<Button>(name)!;
                var glyph=button.Content as Avalonia.Controls.Shapes.Path
                    ?? ((StackPanel)button.Content!).Children.OfType<Avalonia.Controls.Shapes.Path>().Single();
                Check(glyph.Width==(name=="SidebarExpandButton"?10:name=="SidebarBookmarksButton"?12:toolbar.Width)&&glyph.Height==(name=="SidebarExpandButton"?10:toolbar.Height)&&glyph.StrokeThickness==toolbar.StrokeThickness
                    &&glyph.StrokeLineCap==toolbar.StrokeLineCap&&glyph.StrokeJoin==toolbar.StrokeJoin
                    &&((ISolidColorBrush)glyph.Stroke!).Color==((ISolidColorBrush)toolbar.Stroke!).Color,
                    "The new icon matches the toolbar's size, color and rounded stroke: "+name);
            }
            var root=(Control)window.Content!;
            Snapshot(root,"fixed-pin.png");
            using(var pixels=SkiaSharp.SKBitmap.Decode(Path.Combine(fixture,"fixed-pin.png")))
            {
                var pin=window.FindControl<ToggleButton>("SidebarPinButton")!;
                var point=pin.TranslatePoint(default,root)!.Value;
                var colors=Enumerable.Range((int)point.Y,(int)pin.Bounds.Height)
                    .SelectMany(y=>Enumerable.Range((int)point.X,(int)pin.Bounds.Width).Select(x=>pixels.GetPixel(x,y))).ToArray();
                Check(colors.Any(p=>p.Alpha>0)&&!colors.Any(p=>p.Alpha>0&&p.Blue-p.Red>30&&p.Blue-p.Green>30),
                    "A pressed pin renders its normal monochrome glyph without an accent-colored background");
            }
            foreach(var name in new[]{"SidebarFilesButton","SidebarContentsButton","SidebarBookmarksButton"})
            {
                Click(name);
                Snapshot(shell,name+".png");
                using var pixels=SkiaSharp.SKBitmap.Decode(Path.Combine(fixture,name+".png"));
                var selected=window.FindControl<Button>(name)!;
                var y=(int)(selected.TranslatePoint(default,shell)!.Value.Y+selected.Bounds.Height/2);
                var seam=pixels.GetPixel(51,y);var color=((ISolidColorBrush)shell.Background!).Color;
                var body=new SkiaSharp.SKColor(color.R,color.G,color.B,color.A);
                Console.WriteLine($"SEAM {name}: {seam} body={body}");
                Check(selected.Classes.Contains("active")&&seam==body,"The selected tab removes its shared vertical edge and joins the panel: "+name);
                Check(new[]{"SidebarFilesButton","SidebarContentsButton","SidebarBookmarksButton"}.Count(n=>window.FindControl<Button>(n)!.Classes.Contains("active"))==1,
                    "Exactly one visible index tab is selected");
            }
            Call("FitWindowToWorkArea",new PixelRect(0,0,1100,480),1d,false);window.Height=window.MinHeight;Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            var scroller=window.FindControl<ScrollViewer>("SidebarIndexScroller")!;
            Check(scroller.Extent.Height>scroller.Viewport.Height,"A short work area keeps the complete rail scrollable");
            Call("ConstrainWindow",false);window.Height=window.MinHeight;Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            var before=window.FindControl<Button>("SidebarFilesButton")!.Bounds.Size;
            Pump((Task)Call("ApplySidebarOptionsAsync",false,false,true)!);Layout(window);
            Check(before.Height==88&&window.FindControl<Button>("SidebarFilesButton")!.Bounds.Size==before&&shell.ColumnDefinitions[0].ActualWidth==52,
                "Hiding labels preserves tab size and rail width");
            Snapshot((Control)window.Content!,"icons-only.png");
            Pin("SidebarPinButton",false);
            Check(!Popup("sidebarFloatPopup").IsOpen&&!window.FindControl<DockPanel>("Sidebar")!.IsVisible
                &&!window.FindControl<Border>("PropertiesCard")!.IsEffectivelyVisible
                &&window.FindControl<ToggleButton>("PropertiesPinButton")!.IsChecked==false,
                "Unpinning navigation also unpins properties and hides both floating panels");
            Click("SidebarContentsButton");
            Check(Popup("sidebarFloatPopup").IsOpen,"Clicking a tab explicitly reveals floating navigation");
            Call("DismissFloatingPanels",true,true);Layout(window);
            Check(Popup("sidebarFloatPopup").IsOpen,"Moving between the rail and floating navigation keeps it open");
            Call("DismissFloatingPanels",false,true);Layout(window);
            Check(!Popup("sidebarFloatPopup").IsOpen&&!window.FindControl<Border>("PropertiesCard")!.IsEffectivelyVisible
                &&window.FindControl<ToggleButton>("SidebarPinButton")!.IsChecked==false,
                "Leaving floating navigation hides it while retaining its floating mode");
            Pin("PropertiesPinButton",false);
            Check(!Popup("propertiesFloatPopup").IsOpen&&window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[0].ActualWidth==52,
                "Unpinning the remaining panel hides it and releases the reserved reading width");
            Click("SidebarPropertiesButton");
            Check(Popup("propertiesFloatPopup").IsOpen,"The property entry opens its own floating panel");
            Call("DismissFloatingPanels",true,false);Layout(window);
            Check(!Popup("propertiesFloatPopup").IsOpen,"Leaving floating properties hides only that panel");
            Click("SidebarFilesButton");Click("SidebarPropertiesButton");
            Call("DismissFloatingPanels",true,false);Layout(window);
            Check(Popup("sidebarFloatPopup").IsOpen&&!window.FindControl<Border>("PropertiesCard")!.IsVisible,
                "Properties can auto-hide independently inside floating navigation");
            Pin("PropertiesPinButton",true);Call("DismissFloatingPanels",false,false);Layout(window);
            Check(window.FindControl<Border>("PropertiesCard")!.IsEffectivelyVisible&&!Popup("sidebarFloatPopup").IsOpen
                &&window.FindControl<ToggleButton>("SidebarPinButton")!.IsChecked==true,
                "Pinning properties forces navigation fixed and keeps both visible after pointer leave");
            Pin("SidebarPinButton",true);
            Check(window.FindControl<DockPanel>("Sidebar")!.IsVisible&&!store.Load().SidebarFloating&&!store.Load().PropertiesFloating,
                "Both pin buttons restore and persist fixed modes");
            Pin("PropertiesPinButton",false);
            Check(window.FindControl<ToggleButton>("SidebarPinButton")!.IsChecked==true&&store.Load().PropertiesFloating&&!store.Load().SidebarFloating,
                "Fixed navigation still permits floating properties");
            Pump((Task)Call("ApplySidebarOptionsAsync",true,true,false)!);Layout(window);StopTimer();
            window.Close();window=Create();window.Show();Layout(window);StopTimer();
            Check(!Popup("sidebarFloatPopup").IsOpen&&!Popup("propertiesFloatPopup").IsOpen,
                "A restored floating mode starts hidden until its entry is clicked");
            Click("SidebarFilesButton");Call("ScheduleSidebarHideCheck");
            Check(((Avalonia.Threading.DispatcherTimer)typeof(MainWindow).GetField("sidebarDismissTimer",flags)!.GetValue(window)!).IsEnabled,
                "Pointer boundary changes arm the short cross-window hide delay");StopTimer();
            window.Close();store.Save(new WindowSettings(SidebarLayoutVersion:1,SidebarFloating:true,PropertiesFloating:false));
            window=Create();window.Show();Layout(window);StopTimer();
            Check(window.FindControl<ToggleButton>("SidebarPinButton")!.IsChecked==true&&!Popup("sidebarFloatPopup").IsOpen,
                "Legacy floating-navigation/fixed-properties settings restore to fixed navigation");
            Click("SidebarSettingsButton");Pump(Task.Delay(80));
            var settings=(Window)typeof(MainWindow).GetField("sidebarSettingsWindow",flags)!.GetValue(window)!;
            var choices=((StackPanel)settings.Content!).Children.OfType<ComboBox>().ToArray();
            choices[0].SelectedIndex=1;
            Check(choices[1].SelectedIndex==1,"Choosing floating navigation in settings also releases the property pin");
            choices[1].SelectedIndex=0;
            Check(choices[0].SelectedIndex==0,"Choosing fixed properties in settings also fixes navigation");
            settings.Close();Pump(Task.Delay(40));
        }
        finally{window.Close();}
    }
}
