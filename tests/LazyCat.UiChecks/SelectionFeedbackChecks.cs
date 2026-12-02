using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

internal static partial class Program
{
    private static void CheckSelectionFeedback(string fixture)
    {
        var entries = new[] { "当前选择：中文长文件名与换行测试.txt", "多选中的第二个文件.txt", "未选中的文件.txt" }
            .Select(name => new FileEntry(new ContentItem(ContentLocation.Local(Path.Combine(fixture,name)),name,false,null))).ToArray();
        var grid = new FileGrid();
        var other = new TextBox { Text="焦点移入此处，文件保持选中" };
        var layout = new DockPanel { Background=Brush.Parse("#60646B") }; DockPanel.SetDock(other,Dock.Bottom);layout.Children.Add(other);layout.Children.Add(grid);
        var host = new Window { Content=layout, Width=900, Height=600 };
        // Exercise Avalonia's actual activation callbacks and their state/event ordering.
        void ActivateWindow(bool active) => typeof(WindowBase).GetMethod(active?"HandleActivated":"HandleDeactivated",
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(host,null);
        host.Show();grid.SetEntries(entries);Pump(grid.LayoutCompletion);Layout(host,900,600);
        try
        {
            grid.Select(entries[0]);grid.Focus();Layout(host,900,600);
            var tiles=grid.GetVisualDescendants().OfType<Border>().Where(b=>b.Classes.Contains("file-tile")).ToArray();
            Border Tile(FileEntry entry)=>tiles.Single(t=>ReferenceEquals(t.DataContext,entry));
            var name=Tile(entries[0]).GetVisualDescendants().OfType<TextBlock>().Single(t=>t.Classes.Contains("file-name"));
            var initial=(name.Bounds.Size,Tile(entries[0]).Bounds.Size,name.FontSize,name.FontWeight);
            var command=OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control;
            grid.SelectWithModifiers(entries[1],command);Layout(host,900,600);
            Check(entries[1].IsCurrent&&!entries[0].IsCurrent&&entries[0].IsSelected&&entries[1].IsSelected,
                "Multi-selection keeps a single current operation target");
            grid.SelectWithModifiers(entries[0],KeyModifiers.Shift);Layout(host,900,600);
            Check(entries[0].IsCurrent&&!entries[1].IsCurrent,"Range selection transfers the current indicator");
            foreach(var theme in new[]{ThemeVariant.Light,ThemeVariant.Dark})
            {
                host.RequestedThemeVariant=theme;ActivateWindow(true);grid.Focus();Layout(host,900,600);
                Check(grid.Classes.Contains("selection-active"),"An active window and focused file grid show the active selected colour: "+theme);
                var active=Tile(entries[0]).Background;
                Check(!Tile(entries[0]).GetVisualDescendants().OfType<Border>().Any(b=>b.Classes.Contains("current-outline")),"Selected tiles render without a focus outline: "+theme);
                using(var bitmap=new RenderTargetBitmap(new PixelSize(900,600)))
                {bitmap.Render((Control)host.Content!);bitmap.Save(Path.Combine(fixture,"selection-"+theme+".png"));}
                other.Focus();Layout(host,900,600);
                Check(!grid.Classes.Contains("selection-active")&&entries[0].IsSelected&&entries[1].IsSelected,
                    "Moving focus preserves selection and weakens highlight: "+theme);
                Check(!Equals(active,Tile(entries[0]).Background),
                    "Inactive selection retains its existing fill change: "+theme);
                Check(initial==(name.Bounds.Size,Tile(entries[0]).Bounds.Size,name.FontSize,name.FontWeight),
                    "Selection and focus changes preserve filename geometry and typography: "+theme);
                grid.Focus();Layout(host,900,600);
                Check(grid.Classes.Contains("selection-active")&&Equals(active,Tile(entries[0]).Background),
                    "Returning keyboard focus restores the original selected colour: "+theme);
                ActivateWindow(false);Layout(host,900,600);
                Check(!grid.Classes.Contains("selection-active")&&!Equals(active,Tile(entries[0]).Background),
                    "Window deactivation weakens the selected colour: "+theme);
                ActivateWindow(true);Layout(host,900,600);
                Check(grid.Classes.Contains("selection-active")&&Equals(active,Tile(entries[0]).Background),
                    "Window reactivation restores the original selected colour without another click: "+theme);
            }
            grid.ReorderEntries(entries.Reverse().ToArray());Pump(grid.LayoutCompletion);Layout(host,900,600);
            Check(grid.SelectedEntry==entries[0]&&entries[0].IsCurrent&&entries[1].IsSelected,"Reordering preserves multi-selection and its current operation target");
            grid.Select(null);Layout(host,900,600);
            Check(entries.All(e=>!e.IsSelected&&!e.IsCurrent),"Clearing selection also clears the current indicator");
        }
        finally{host.Close();foreach(var entry in entries)entry.Dispose();}

        var window=new MainWindow(new RecentFilesStore(Path.Combine(fixture,"recent.json")),
            windowSettings:new WindowSettingsStore(Path.Combine(fixture,"window.json")),locationProvider:()=>[]);
        window.Show();Layout(window,1280,850);
        try
        {
            var toolbar=window.FindControl<Grid>("NavigationBar")!;
            var controls=window.GetVisualDescendants().OfType<Control>().ToArray();
            Check(controls.Where(c=>!c.GetVisualAncestors().Contains(toolbar)).All(c=>ToolTip.GetTip(c) is null),
                "No realized application control outside the navigation toolbar has a hover tip");
            Check(ToolTip.GetTip(window.FindControl<Button>("OpenFileButton")!) is not null,
                "Toolbar action retains its hover tip");
            // Test template resolution independently of the sidebar's currently visible tab.
            var list=new ListBox {Classes={"selection-list"},ItemsSource=new[]{"当前书签","其他书签"},SelectedIndex=0};
            var tree=new TreeView {Classes={"selection-list"},ItemsSource=new[]{"当前章节","其他章节"},SelectedItem="当前章节"};
            var rowHost=new Window{Content=new StackPanel{Children={list,tree}},Width=400,Height=300};rowHost.Show();Layout(rowHost,400,300);
            try
            {
                var listRow=list.GetRealizedContainers().OfType<ListBoxItem>().First();
                var treeRow=tree.GetRealizedContainers().OfType<TreeViewItem>().First();
                Check(listRow.GetVisualDescendants().OfType<ContentPresenter>().Any(p=>p.Name=="PART_ContentPresenter"&&p.Background is ISolidColorBrush {Color.A:>0}),
                    "Bookmark selection paints a persistent row background");
                Check(treeRow.GetVisualDescendants().OfType<Border>().Any(p=>p.Name=="PART_LayoutRoot"&&p.Background is ISolidColorBrush {Color.A:>0}),
                    "Contents selection paints a persistent row background");
            }
            finally{rowHost.Close();}
        }
        finally{window.Close();}
    }
}
