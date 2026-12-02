using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace LazyCat.Controls;

// Shared search UI. The reader owns matches, location, and the display lifetime.
internal sealed class ReadingFindBar : Border
{
    private readonly Button previous;
    private readonly Button next;
    private readonly TextBlock result;

    internal TextBox Input { get; }
    internal event Action<bool>? Requested;

    internal ReadingFindBar(string prefix)
    {
        Name = prefix + "FindPanel";
        MaxWidth = 384;
        ClipToBounds = true;
        CornerRadius = new CornerRadius(8);
        Input = new TextBox
        {
            Name = prefix + "FindInput", Watermark = "页面内查找", MinWidth = 0, Height = 36,
            Padding = new Thickness(8, 0), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center
        };
        result = new TextBlock
        {
            Name = prefix + "FindResultCount", IsVisible = false, FontSize = 12,
            Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center
        };
        previous = Arrow(prefix + "FindPrevious", "上一个", "M 6,0 L 0,6 L 6,12");
        next = Arrow(prefix + "FindNext", "下一个", "M 0,0 L 6,6 L 0,12");
        var row = new Grid { ColumnDefinitions = new("36,*,Auto,36") };
        Grid.SetColumn(Input, 1);
        Grid.SetColumn(result, 2);
        Grid.SetColumn(next, 3);
        row.Children.Add(previous);
        row.Children.Add(Input);
        row.Children.Add(result);
        row.Children.Add(next);
        Child = row;

        AutomationProperties.SetName(Input, "页面内查找");
        AutomationProperties.SetLiveSetting(result, AutomationLiveSetting.Polite);
        previous.Click += (_, _) => Requested?.Invoke(true);
        next.Click += (_, _) => Requested?.Invoke(false);
        Input.KeyDown += (_, e) => TryHandleKey(e);
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        ApplyTheme();
    }

    internal bool TryHandleKey(KeyEventArgs e)
    {
        if (e.Handled || string.IsNullOrEmpty(Input.Text)
            || e.Key != Key.Enter || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return false;
        e.Handled = true;
        Requested?.Invoke(e.KeyModifiers == KeyModifiers.Shift);
        return true;
    }

    internal void SetNavigationAvailable(bool available) => previous.IsEnabled = next.IsEnabled = available;

    internal string? Result
    {
        get => result.Text;
        set { result.Text = value; result.IsVisible = value is not null; }
    }

    private void ApplyTheme()
    {
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        var ink = dark ? Brushes.Black : Brushes.White;
        Background = new SolidColorBrush(Color.Parse(dark ? "#FFFFFF" : "#212428"), .7);
        Input.Foreground = Input.CaretBrush = result.Foreground = ink;
        previous.Foreground = next.Foreground = ink;
        ((Avalonia.Controls.Shapes.Path)previous.Content!).Stroke = ((Avalonia.Controls.Shapes.Path)next.Content!).Stroke = ink;
        Input.Resources["TextControlPlaceholderForeground"] = ink;
        Input.Resources["TextControlPlaceholderForegroundPointerOver"] = ink;
        Input.Resources["TextControlPlaceholderForegroundFocused"] = ink;
        Input.Resources["TextControlBackgroundPointerOver"] = Brushes.Transparent;
        Input.Resources["TextControlBackgroundFocused"] = Brushes.Transparent;
        Input.Resources["TextControlForegroundPointerOver"] = ink;
        Input.Resources["TextControlForegroundFocused"] = ink;
    }

    private static Button Arrow(string name, string label, string geometry)
    {
        var button = new Button
        {
            Name = name, Width = 36, Height = 36, Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Content = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(geometry), StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round, IsHitTestVisible = false
            }
        };
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, label);
        return button;
    }
}
