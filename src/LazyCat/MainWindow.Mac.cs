using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;

namespace LazyCat;

public partial class MainWindow
{
    private void ConfigureMacAppearance()
    {
        Classes.Add("mac");
        NavigationBar.Margin = default;
        NavigationBar.Height = 48;
        NavigationBar.ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,Auto,*,220");
        MacSearchIcon.IsVisible = true;
        QuickActions.Margin = new Thickness(10, 0, 0, 0);
        CurrentPath.Margin = new Thickness(4, 0, 12, 0);
        SearchInput.Margin = new Thickness(0, 0, 10, 0);
        CurrentPath.Height = SearchInput.Height = 30;
        SearchInput.Padding = new Thickness(29, 4, 8, 4);
        sidebarWidth = MinimumSidebarWidth;
        ContentGrid.ColumnDefinitions[0].Width = new GridLength(sidebarWidth);
        StatusBar.Padding = new Thickness(12, 5);
    }
}
