using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using LazyCat.Core;

namespace LazyCat;

public partial class MainWindow
{
    private readonly ThemeSettingsStore themeSettings;

    private void InitializeAppearance()
    {
        UpdateThemeToggle();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ActualThemeVariantProperty) UpdateThemeToggle();
        };
    }

    private void UpdateThemeToggle()
    {
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        SidebarThemeLabel.Text = dark ? "浅色" : "暗色";
        var action = dark ? "切换为浅色模式" : "切换为暗色模式";

        Avalonia.Automation.AutomationProperties.SetName(SidebarThemeButton, action);
        SidebarThemeGlyph.Data = Geometry.Parse(dark
            ? "M 14,10 A 4,4 0 1 1 6,10 A 4,4 0 1 1 14,10 M 10,0 V 3 M 10,17 V 20 M 0,10 H 3 M 17,10 H 20 M 3,3 L 5,5 M 15,15 L 17,17 M 3,17 L 5,15 M 15,5 L 17,3"
            : "M 16,12 A 8,8 0 0 1 8,2 A 8,8 0 1 0 16,12 Z");
        CenterSidebarIconGeometry(SidebarThemeGlyph);
    }

    private void ToggleThemeClick(object? sender, RoutedEventArgs e)
    {
        if (!ReaderInteraction.CanChangeLayout) return;
        var mode = ActualThemeVariant == ThemeVariant.Dark ? AppearanceMode.Light : AppearanceMode.Dark;
        if (Application.Current is { } application) application.RequestedThemeVariant = mode == AppearanceMode.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
        UpdateThemeToggle();
        try { themeSettings.Save(mode); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { StatusText.Text = "外观已切换，但无法保存到本机。"; }
    }
}
