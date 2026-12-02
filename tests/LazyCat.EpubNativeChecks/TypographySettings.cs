using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LazyCat;
using LazyCat.Controls;

public partial class DesktopChecks
{
    private static void OpenTypography(MainWindow window) => typeof(MainWindow)
        .GetMethod("TextAppearanceClick", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(window, [null, new RoutedEventArgs()]);
    private static Window TypographyWindow(MainWindow window) => window.OwnedWindows
        .Single(owned => owned.Content is ScrollViewer { Content: PreviewSettingsPanel });
    private static TextAppearancePanel TypographyEditor(Window window) =>
        ((PreviewSettingsPanel)((ScrollViewer)window.Content!).Content!).TypographyPanel!;
}
