using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using LazyCat.Services;
using LazyCat.Core;

namespace LazyCat;

public partial class App : Application
{
    protected virtual MainWindow CreateMainWindow() => new();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        if (OperatingSystem.IsWindows()) Resources["LazyCatSmallUiFontSize"] = 12d;
        RequestedThemeVariant = ThemePresentation.Variant(ThemeSettingsStore.ForCurrentUser().Load());
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = CreateMainWindow();
            var activate = WindowActivation.CreateHandler(window);
            desktop.MainWindow = window;
            if (OperatingSystem.IsMacOS())
            {
                MacPresentation.SetApplicationIcon();
                window.InstallMacApplicationMenu(this);
            }
            else if (OperatingSystem.IsWindows())
            {
                using var icon = AssetLoader.Open(new Uri("avares://LazyCat/Assets/LazyCatIcon.ico"));
                window.Icon = new WindowIcon(icon);
            }
            window.Opened += (_, _) => Program.Instance?.SetActivationHandler(() =>
                Dispatcher.UIThread.Post(activate));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
