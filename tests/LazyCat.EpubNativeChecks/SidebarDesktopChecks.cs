using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task SidebarDesktopChecks(MainWindow window,EpubReaderView view,Func<NativeWebView> web)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        object? Call(string name,params object?[] args)=>typeof(MainWindow).GetMethod(name,flags)!.Invoke(window,args);
        async Task Settle()
        {
            for(var i=0;i<600;i++)
            {if(view.Document is not null&&!view.Interaction.Formatting&&!view.Interaction.Turning){await Task.Delay(100);return;}await Task.Delay(30);}
            throw new Exception("Sidebar native reading did not settle");
        }
        await (Task)Call("OpenFilePath",Program.Fixture("sidebar-ui"))!;await Settle();
        var document=view.Document;
        foreach(var (nav,props) in new[]{(false,true),(true,true),(true,false),(false,false)})
        {
            await (Task)Call("ApplySidebarOptionsAsync",nav,props,false)!;await Settle();
            if(nav&&props)window.FindControl<Button>("SidebarContentsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(props&&!window.FindControl<Border>("PropertiesCard")!.IsVisible)
                window.FindControl<Button>("SidebarPropertiesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var popup=(Popup)typeof(MainWindow).GetField(nav&&props?"sidebarFloatPopup":"propertiesFloatPopup",flags)!.GetValue(window)!;
            if(props)
                Program.Check(popup.IsOpen&&!popup.IsUsingOverlayLayer&&popup.Child!.GetVisualRoot() is TopLevel root&&!ReferenceEquals(root,window),
                    "EPUB floating panels occupy their own native top-level surface: "+nav+","+props);
            Program.Check(ReferenceEquals(document,view.Document)&&await web().InvokeReadingScript("!!document.body") == "true",
                "Sidebar mode changes retain the original live EPUB document: "+nav+","+props);
            var actions=window.FindControl<StackPanel>("ReadingActions")!;
            Program.Check(actions.IsVisible&&actions.TranslatePoint(new Point(actions.Bounds.Width,0),window)!.Value.X
                <=view.TranslatePoint(default,window)!.Value.X,
                "EPUB actions reserve space outside the native reading viewport: "+nav+","+props);
        }
        await (Task)Call("ApplySidebarOptionsAsync",true,true,true)!;await Settle();
        window.FindControl<Button>("SidebarContentsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var before=view.Bounds.Size;var page=view.PageIndex;
        Call("DismissFloatingPanels",false,false);await Task.Delay(200);
        Program.Check(view.Bounds.Size==before&&view.PageIndex==page,"Closing floating panels leaves EPUB viewport and reading position unchanged");
        window.FindControl<Button>("SidebarContentsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(200);
        Program.Check(window.FindControl<TreeView>("DocumentContentsTree")!.ItemsSource is not null,"The compact Contents entry reopens real EPUB navigation");
        window.FindControl<Button>("SidebarSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Task.Delay(150);
        var settings=(Window)typeof(MainWindow).GetField("sidebarSettingsWindow",flags)!.GetValue(window)!;
        Program.Check(settings.IsVisible&&ReferenceEquals(settings.Owner,window)&&view.KeyboardInputAllowed?.Invoke()==false,"Settings owns the native modal window and blocks EPUB keyboard input");
        settings.Close();await Settle();
        Program.Check(ReferenceEquals(document,view.Document),"Closing settings preserves the EPUB session");
        window.FindControl<Button>("SidebarContentsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var navigationPin=window.FindControl<ToggleButton>("SidebarPinButton")!;
        navigationPin.IsChecked=true;navigationPin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
        Program.Check(navigationPin.IsChecked==true&&ReferenceEquals(document,view.Document)
            &&!((Popup)typeof(MainWindow).GetField("sidebarFloatPopup",flags)!.GetValue(window)!).IsOpen,
            "Pinning the live EPUB sidebar preserves its document and switches to the fixed layer");
        window.FindControl<Button>("SidebarPropertiesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var propertyPin=window.FindControl<ToggleButton>("PropertiesPinButton")!;
        propertyPin.IsChecked=true;propertyPin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle();
        Program.Check(propertyPin.IsChecked==true&&ReferenceEquals(document,view.Document)
            &&window.FindControl<Border>("PropertiesCard")!.IsEffectivelyVisible,
            "Pinning EPUB properties keeps the fixed panel visible and retains the live document");
        var bookmark=window.FindControl<Button>("TextBookmarkButton")!;
        var glyph=window.FindControl<Avalonia.Controls.Shapes.Path>("TextBookmarkGlyph")!;
        var sidebarGlyph=window.FindControl<Avalonia.Controls.Shapes.Path>("SidebarBookmarkGlyph")!;
        var center=glyph.TranslatePoint(glyph.Data!.Bounds.Center,bookmark)!.Value;
        Program.Check(ReferenceEquals(glyph.Data,sidebarGlyph.Data)&&Math.Abs(center.X-bookmark.Bounds.Width/2)<.5&&Math.Abs(center.Y-bookmark.Bounds.Height/2)<.5,
            "EPUB uses the same centered original bookmark outline as the sidebar");
        Program.Check(window.FindControl<Button>("TextAppearanceButton") is null,"The EPUB reader has no Aa button");
        OpenTypography(window);await Task.Delay(100);
        var appearanceWindow=TypographyWindow(window);
        Program.Check(appearanceWindow.IsVisible&&appearanceWindow.Owner==window&&TypographyEditor(appearanceWindow).IsEffectivelyVisible,
            "EPUB typography uses the owned settings window");
        appearanceWindow.Close();await Settle();
    }
}
