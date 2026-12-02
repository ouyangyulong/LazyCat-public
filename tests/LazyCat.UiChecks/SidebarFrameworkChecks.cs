using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckSidebarFramework(string fixture)
    {
        for (var i = 0; i < 35; i++) Directory.CreateDirectory(Path.Combine(fixture, $"章节 {i:00}"));
        var image = Path.Combine(fixture, "阅读测试.png");
        using (var pixels = new SkiaSharp.SKBitmap(360, 540))
        {
            using var canvas = new SkiaSharp.SKCanvas(pixels); canvas.Clear(new SkiaSharp.SKColor(230, 235, 225));
            using var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100); File.WriteAllBytes(image, encoded.ToArray());
        }
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumb.json")),
            locationProvider: () => [new BrowserLocation("测试资料", fixture)]) { Width = 1100, Height = 800 };
        window.Show();
        try
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null, [typeof(string), typeof(string)], null)!;
            Pump((Task)open.Invoke(window, [fixture, image])!, 15000); Layout(window);
            var tabs = window.FindControl<TabControl>("SidebarTabs")!;
            var host = window.FindControl<Grid>("SidebarHost")!;
            var grid = window.FindControl<Grid>("ContentGrid")!;
            var card = window.FindControl<Border>("PropertiesCard")!;
            var properties = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
            var tree = window.FindControl<VirtualFolderTree>("FolderTree")!;
            Pump(properties.SelectAsync(new(ContentLocation.Local(image), Path.GetFileName(image), false, new FileInfo(image).Length)));
            var rows = properties.FindControl<ItemsControl>("PropertyRows")!.ItemsSource!.Cast<PropertyRow>().ToArray();
            var roots = tree.ItemsSource; var selection = tree.SelectedItem;
            var selectedNode = (FolderNode)selection!; selectedNode.IsExpanded = true; Pump(selectedNode.LoadChildrenAsync()); Layout(window);
            var expanded = selectedNode.Children.ToArray();
            var scroll = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.Offset = new Vector(0, 160); Layout(window); var offset = scroll.Offset;
            Check(grid.ColumnDefinitions.Count == 3 && tabs.ItemCount == 3
                && window.FindControl<Border>("SidebarRail")!.IsEffectivelyVisible && tabs.SelectedIndex == 0,
                "The permanent left rail opens Files by default and leaves no right inspector column");
            Check(card.Parent == host && card.TranslatePoint(default, grid)!.Value.Y > tabs.TranslatePoint(default, grid)!.Value.Y
                && card.Bounds.Width > 0 && properties.Bounds.Height > 0,
                "Existing properties are displayed in a separate bottom card beneath navigation");
            Check(card.BorderThickness == new Thickness(0,1,0,0)
                && card.BorderBrush is Avalonia.Media.ISolidColorBrush { Color.A: 255 } && card.CornerRadius == default && card.Margin == default
                && window.FindControl<Control>("PropertiesHeader") is null && window.FindControl<Control>("FolderTreeHeader") is null,
                "Properties retain their outer top separator, and navigation has no duplicate outer Locations heading");
            foreach (var tab in new[] { "SidebarFilesButton", "SidebarContentsButton", "SidebarBookmarksButton" }.Select(name => window.FindControl<Button>(name)!))
            {
                var header = (StackPanel)tab.Content!;
                var icon = header.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single();
                var label = header.Children.OfType<TextBlock>().Single();
                var center = tab.Bounds.Width / 2;
                Console.WriteLine($"TAB {label.Text}: bounds={tab.Bounds}; header={header.Bounds}; iconCenter={icon.TranslatePoint(new Point(icon.Bounds.Width / 2, 0), tab)}; labelCenter={label.TranslatePoint(new Point(label.Bounds.Width / 2, 0), tab)}; headerCenter={header.TranslatePoint(new Point(0, header.Bounds.Height / 2), tab)}");
                Check(Math.Abs(icon.TranslatePoint(new Point(icon.Bounds.Width / 2, 0), tab)!.Value.X - center) < 1
                    && Math.Abs(label.TranslatePoint(new Point(label.Bounds.Width / 2, 0), tab)!.Value.X - center) < 1
                    && Math.Abs(header.TranslatePoint(new Point(0, header.Bounds.Height / 2), tab)!.Value.Y - tab.Bounds.Height / 2) < 1,
                    "Vertical tab centers its icon, label and complete header: " + label.Text);
                var bookmark=label.Text=="书签";
                Check(icon.Width==(bookmark?12:18)&&icon.Height==18&&icon.StrokeThickness==1.5
                    &&icon.Stretch==(bookmark?Avalonia.Media.Stretch.Fill:Avalonia.Media.Stretch.Uniform),
                    "Sidebar icons follow the toolbar stroke and original reading bookmark shape: "+label.Text);
            }
            window.RequestedThemeVariant=ThemeVariant.Light;Layout(window);
            var root=(Control)window.Content!;
            using(var rendered=new RenderTargetBitmap(PixelSize.FromSize(root.Bounds.Size,1)))
            {
                rendered.Render(root);rendered.Save(Path.Combine(fixture,"rail-centering.png"));
            }
            using(var pixels=SkiaSharp.SKBitmap.Decode(Path.Combine(fixture,"rail-centering.png")))
            foreach(var name in new[]{"SidebarPropertiesButton","SidebarThemeButton","SidebarSettingsButton","SidebarExpandButton"})
            {
                var button=window.FindControl<Button>(name)!;
                var glyph=button.Content as Avalonia.Controls.Shapes.Path ?? ((StackPanel)button.Content!).Children.OfType<Avalonia.Controls.Shapes.Path>().Single();
                var railControl=window.FindControl<Border>("SidebarRail")!;
                var buttonCenter=button.TranslatePoint(new Point(button.Bounds.Width/2,0),railControl)!.Value.X;
                var origin=glyph.TranslatePoint(default,root)!.Value;
                var dark=new List<PixelPoint>();
                for(var y=(int)Math.Floor(origin.Y-2);y<Math.Ceiling(origin.Y+glyph.Bounds.Height+2);y++)
                for(var x=(int)Math.Floor(origin.X-2);x<Math.Ceiling(origin.X+glyph.Bounds.Width+2);x++)
                {
                    var color=pixels.GetPixel(x,y);
                    if(color.Alpha>0&&color.Red<120&&color.Green<120&&color.Blue<120)dark.Add(new PixelPoint(x,y));
                }
                var inkCenter=(dark.Min(p=>p.X)+dark.Max(p=>p.X)+1)/2d;
                var expected=railControl.TranslatePoint(new Point(railControl.Bounds.Width/2,0),root)!.Value.X;
                Console.WriteLine($"CENTER {name}: button={buttonCenter}, visibleInk={inkCenter}, expected={expected}");
                Check(Math.Abs(buttonCenter-railControl.Bounds.Width/2)<.01&&Math.Abs(inkCenter-expected)<=.75,
                    "The rail button and its visible icon are horizontally centered: "+name);
                if(name=="SidebarExpandButton")
                    Check(button.Bounds.Size==new Size(40,20)&&glyph.Bounds.Size==new Size(10,10)
                        &&origin.Y-button.TranslatePoint(default,root)!.Value.Y>=5,
                        "The framed action is 40x20 with a centered 10x10 arrow and visible vertical padding");
            }
            for (var index = 1; index <= 2; index++)
            {
                tabs.SelectedIndex = index; Layout(window); Pump(Task.Delay(60));
                var empty = window.FindControl<Border>(index == 1 ? "DocumentContentsPanel" : "DocumentBookmarksPanel")!;
                Check((index == 1 ? !window.FindControl<TreeView>("DocumentContentsTree")!.IsVisible
                    : empty.Child is TextBookmarksPanel panel&&!panel.GetVisualDescendants().OfType<Button>().Any()&&panel.List.ItemCount==0)
                    && empty.IsEffectivelyVisible && !tree.IsVisible && card.IsEffectivelyVisible,
                    "Empty directory/bookmark tab switches independently of the persistent properties card: " + index);
                // Preview notifications may start another property read. Wait for
                // its result before checking that changing tabs preserves content.
                WaitUntil(()=>properties.FindControl<ItemsControl>("PropertyRows")!.ItemsSource!.Cast<PropertyRow>().SequenceEqual(rows),10000);
                Check(properties.FindControl<ItemsControl>("PropertyRows")!.ItemsSource!.Cast<PropertyRow>().SequenceEqual(rows)
                    && ReferenceEquals(tree.ItemsSource, roots) && ReferenceEquals(tree.SelectedItem, selection)
                    && selectedNode.IsExpanded && selectedNode.Children.SequenceEqual(expanded),
                    $"Switching tabs preserves property content, file-tree identity, selection and expansion (rows={properties.FindControl<ItemsControl>("PropertyRows")!.ItemsSource!.Cast<PropertyRow>().SequenceEqual(rows)}, roots={ReferenceEquals(tree.ItemsSource,roots)}, selection={ReferenceEquals(tree.SelectedItem,selection)}, expanded={selectedNode.IsExpanded}, children={selectedNode.Children.SequenceEqual(expanded)})");
            }
            tabs.SelectedIndex = 0; Layout(window); Pump(Task.Delay(60));
            Check(tree.IsEffectivelyVisible && tree.GetVisualDescendants().OfType<ScrollViewer>().First().Offset == offset,
                "Returning to Files restores the same file-tree scroll position");
            void Toggle(string name) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, [null, new RoutedEventArgs()]);
            Toggle("TogglePropertiesClick"); Layout(window);
            Check(!card.IsVisible
                && window.FindControl<DockPanel>("Sidebar")!.IsVisible && host.RowDefinitions[2].ActualHeight == 0,
                "Hiding properties lets navigation occupy the full sidebar without an empty bottom block");
            Toggle("TogglePropertiesClick"); Toggle("ToggleSidebarClick"); Layout(window);
            var rail = window.FindControl<Border>("SidebarRail")!;
            var expand = window.FindControl<Avalonia.Controls.Shapes.Path>("SidebarExpandGlyph")!;
            Check(!host.IsVisible && rail.IsEffectivelyVisible && grid.ColumnDefinitions[0].ActualWidth == 52
                && grid.ColumnDefinitions[1].ActualWidth == 0 && Avalonia.Automation.AutomationProperties.GetName(window.FindControl<Button>("SidebarExpandButton")!) == "展开侧边栏面板",
                "Collapsing the complete content panel preserves the 52-pixel rail and updates its expand action");
            using (var collapsed = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height)))
            {
                collapsed.Render((Control)window.Content!); collapsed.Save(Path.Combine(fixture, "sidebar-collapsed.png"));
            }
            using(var pixels=SkiaSharp.SKBitmap.Decode(Path.Combine(fixture,"sidebar-collapsed.png")))
            {
                var action=window.FindControl<Button>("SidebarExpandButton")!;
                var point=expand.TranslatePoint(default,(Control)window.Content!)!.Value;
                var frame=action.TranslatePoint(default,(Control)window.Content!)!.Value;
                var ink=new List<PixelPoint>();
                for(var y=(int)point.Y-2;y<point.Y+expand.Bounds.Height+2;y++)
                for(var x=(int)point.X-2;x<point.X+expand.Bounds.Width+2;x++)
                {var c=pixels.GetPixel(x,y);if(c.Red<120&&c.Green<120&&c.Blue<120&&c.Alpha>0)ink.Add(new PixelPoint(x,y));}
                var width=ink.Max(p=>p.X)-ink.Min(p=>p.X)+1;var height=ink.Max(p=>p.Y)-ink.Min(p=>p.Y)+1;
                Console.WriteLine($"RIGHT_ARROW visible={width}x{height} topGap={ink.Min(p=>p.Y)-frame.Y} bottomGap={frame.Y+20-ink.Max(p=>p.Y)-1}");
                Check(width<=12&&height<=12&&ink.Min(p=>p.Y)-frame.Y>=4
                    &&frame.Y+20-ink.Max(p=>p.Y)-1>=4&&Math.Abs((ink.Min(p=>p.X)+ink.Max(p=>p.X)+1)/2d-frame.X-20)<=.5,
                    "The collapsed right arrow stays centered with about four pixels of visible top and bottom spacing");
            }
            Toggle("ToggleSidebarClick"); Layout(window);
            Check(host.IsEffectivelyVisible && card.IsEffectivelyVisible && tree.IsEffectivelyVisible
                && grid.ColumnDefinitions[0].ActualWidth >= 352 && Avalonia.Automation.AutomationProperties.GetName(window.FindControl<Button>("SidebarExpandButton")!) == "收起侧边栏面板"
                && ReferenceEquals(tree.SelectedItem, selection) && selectedNode.IsExpanded,
                "Expanding restores navigation, properties, the stored width and the existing tree selection");
            Toggle("ToggleSidebarClick"); Layout(window);
            window.FindControl<Button>("SidebarBookmarksButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Layout(window);
            Check(host.IsEffectivelyVisible && tabs.SelectedIndex == 2 && !tree.IsEffectivelyVisible
                && window.FindControl<Button>("SidebarBookmarksButton")!.Classes.Contains("active"),
                "A permanent rail entry opens its matching panel directly from the collapsed state");
            window.FindControl<Button>("SidebarFilesButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Layout(window);
            Toggle("ToggleSidebarClick"); Toggle("TogglePropertiesClick"); Layout(window);
            Check(host.IsEffectivelyVisible && card.IsEffectivelyVisible && rail.IsEffectivelyVisible,
                "The property entry reopens its content without hiding the permanent rail");
            Check(window.FindControl<Button>("SidebarSettingsButton")!.IsEnabled,
                "Settings provides the confirmed sidebar options");
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme; Layout(window, 1100, 800); Pump(Task.Delay(120));
                using var screenshot = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height));
                screenshot.Render((Control)window.Content!); screenshot.Save(Path.Combine(fixture, theme == ThemeVariant.Light ? "sidebar-light.png" : "sidebar-dark.png"));
            }
            typeof(MainWindow).GetMethod("FitWindowToWorkArea", flags)!.Invoke(window,[new PixelRect(0,0,1100,480),1d,false]);
            window.Height=window.MinHeight;window.Width=window.MinWidth;Layout(window,window.ClientSize.Width,window.ClientSize.Height);Pump(Task.Delay(80));
            var railScroll=window.FindControl<ScrollViewer>("SidebarIndexScroller")!;
            railScroll.Offset=new Vector(0,railScroll.Extent.Height);Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            Check(card.Bounds.Bottom <= host.Bounds.Height + 1 && tabs.Bounds.Height > 0 && properties.Bounds.Height > 0
                && window.FindControl<Button>("SidebarExpandButton")!.TranslatePoint(default, railScroll)!.Value.Y
                    + window.FindControl<Button>("SidebarExpandButton")!.Bounds.Height <= railScroll.Viewport.Height+1,
                "A small work area keeps panels inside the sidebar and makes bottom rail actions reachable by scrolling");
        }
        finally { window.Close(); }
    }
}
