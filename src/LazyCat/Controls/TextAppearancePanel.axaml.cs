using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat.Services;
using LazyCat.Core;

namespace LazyCat.Controls;

public partial class TextAppearancePanel : UserControl
{
    private string? background,darkBackground;
    private readonly bool vertical;
    private readonly string? originalBackground;
    private bool DarkMode=>ActualThemeVariant==ThemeVariant.Dark;
    private readonly CancellationTokenSource fontLoading = new();
    public Task FontNamesLoaded { get; private set; } = Task.CompletedTask;
    private bool initializing = true;
    public event Action<TextAppearanceSettings>? AppearanceChanged;

    public TextAppearancePanel() : this(new TextAppearanceSettings()) { }

    public TextAppearancePanel(TextAppearanceSettings settings,bool showPageMargin=true,string? originalBackground=null,decimal minimumPageMargin=0,double? settingsLabelWidth=null)
    {
        InitializeComponent();
        // Leave any active text editor before a spinner press, without consuming the press.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Avalonia.Visual source
                && source.GetVisualAncestors().OfType<NumericUpDown>().Any()
                && (source is RepeatButton || source.GetVisualAncestors().OfType<RepeatButton>().Any()))
                Focus();
        }, RoutingStrategies.Tunnel);
        var families = FontManager.Current.SystemFonts.Select(font => font.Name).Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        FontChoice.ItemsSource = new[] { new InstalledFontChoice("系统默认", "系统默认") }
            .Concat(families.Select(name => new InstalledFontChoice(name, name))).ToArray();
        background = ReadingPaperColors.Normalize(settings.Background,false);
        darkBackground = ReadingPaperColors.Normalize(settings.DarkBackground,true);
        this.originalBackground=originalBackground;
        RebuildColors();
        ActualThemeVariantChanged+=(_,_)=>RebuildColors();
        FontChoice.SelectedItem = FontChoice.Items.Cast<InstalledFontChoice>().FirstOrDefault(font => font.FamilyName == settings.Font) ?? FontChoice.Items[0];
        vertical=settings.Vertical;
        SizeChoice.Minimum = TextAppearanceSettings.MinimumFontSize;
        SizeChoice.Maximum = TextAppearanceSettings.MaximumFontSize;
        SizeChoice.Value = Math.Clamp(settings.Size, SizeChoice.Minimum, SizeChoice.Maximum);
        LetterChoice.Value = settings.LetterSpacing;
        LineChoice.Value = settings.LineSpacing;
        PageMarginChoice.Minimum = minimumPageMargin;
        PageMarginChoice.Value = Math.Max(minimumPageMargin,settings.PageMargin);PageMarginRow.IsVisible=showPageMargin;
        FontChoice.SelectionChanged += (_, _) => Publish();
        SizeChoice.ValueChanged += (_, _) => Publish();
        LetterChoice.ValueChanged += (_, _) => Publish();
        LineChoice.ValueChanged += (_, _) => Publish();
        PageMarginChoice.ValueChanged += (_, _) => Publish();
        if(settingsLabelWidth is { } labelWidth) ConfigureSettingsLayout(labelWidth);
        Publish();
        initializing = false;
        AttachedToVisualTree += (_, _) => FontNamesLoaded = LoadFontNamesAsync(families);
        DetachedFromVisualTree += (_, _) => fontLoading.Cancel();
    }

    private void ConfigureSettingsLayout(double labelWidth)
    {
        Width=double.NaN; FontSize=15;
        AppearanceFrame.Classes.Add("settings-frame");
        ColorChoices.ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,*,Auto,*,Auto");
        ColorChoices.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        var rows = AppearanceRows.Children.OfType<Grid>();
        foreach (var label in rows.SelectMany(row => row.Children.OfType<TextBlock>()))
            if (label.Text == "背景色") label.Text = "纸张颜色";
        DistributedSettingsLabel.AlignRows(AppearanceRows, labelWidth);
        foreach(var number in new[]{SizeChoice,LetterChoice,LineChoice,PageMarginChoice})
        {
            number.TextAlignment=TextAlignment.Center;number.FontSize=15;number.Height=number.MinHeight=40;
            number.BorderThickness=new Avalonia.Thickness(1);number.CornerRadius=new Avalonia.CornerRadius(8);
            number.ShowButtonSpinner = true;
        }
        FontChoice.Classes.Add("settings-combo");
        FontChoice.FontSize=15;FontChoice.Height=FontChoice.MinHeight=40;
        FontChoice.BorderThickness=new Avalonia.Thickness(1);FontChoice.CornerRadius=new Avalonia.CornerRadius(8);
        FontChoice.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        FontChoice.ItemTemplate=new Avalonia.Controls.Templates.FuncDataTemplate<InstalledFontChoice>((font,_)=>new TextBlock
        {Text=font?.DisplayName,FontSize=15,TextTrimming=TextTrimming.CharacterEllipsis,TextAlignment=TextAlignment.Center,HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Stretch});
        PageMarginChoice.FormatString = "G29";
        foreach(var swatch in ColorChoices.Children.OfType<Button>())StyleSettingsSwatch(swatch);
        var reset=new Button{Content="恢复默认",Name="ResetTypographyButton",FontSize=15,Height=40,HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Right,
            Padding=new Avalonia.Thickness(12,0),CornerRadius=new Avalonia.CornerRadius(8),
            HorizontalContentAlignment=Avalonia.Layout.HorizontalAlignment.Center,VerticalContentAlignment=Avalonia.Layout.VerticalAlignment.Center};
        reset.Click+=(_,_)=>ResetTypography();AppearanceRows.Children.Add(reset);
        settingsMode=true;
    }
    private bool settingsMode;
    internal bool IsResetting { get; private set; }
    private static void StyleSettingsSwatch(Button swatch)
    {swatch.Width=swatch.Height=32;swatch.CornerRadius=new Avalonia.CornerRadius(8);}
    private void ResetTypography()
    {
        var defaults=new TextAppearanceSettings(Vertical:vertical);
        initializing=true;
        FontChoice.SelectedItem=FontChoice.Items.Cast<InstalledFontChoice>().First();
        SizeChoice.Value=defaults.Size;LetterChoice.Value=defaults.LetterSpacing;LineChoice.Value=defaults.LineSpacing;
        background=defaults.Background;darkBackground=defaults.DarkBackground;UpdateColorSelection();
        if (PageMarginRow.IsVisible) PageMarginChoice.Value = defaults.PageMargin;
        initializing = false;
        IsResetting = true;
        try { Publish(); }
        finally { IsResetting = false; }
    }

    private async Task LoadFontNamesAsync(string[] families)
    {
        try
        {
            var token = fontLoading.Token;
            var fonts = await Task.Run(() => families.Select(name =>
            {
                token.ThrowIfCancellationRequested();
                return InstalledFontNames.Localize(name);
            }).OrderBy(font => font.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray(), token);
            if (token.IsCancellationRequested) return;
            var selected = (FontChoice.SelectedItem as InstalledFontChoice)?.FamilyName;
            initializing = true;
            FontChoice.ItemsSource = new[] { new InstalledFontChoice("系统默认", "系统默认") }.Concat(fonts).ToArray();
            FontChoice.SelectedItem = FontChoice.Items.Cast<InstalledFontChoice>().FirstOrDefault(font => font.FamilyName == selected) ?? FontChoice.Items[0];
            initializing = false;
        }
        catch (OperationCanceledException) { }
    }

    private void RebuildColors()
    {
        ColorChoices.Children.Clear();
        foreach(var (name,value,preview) in DarkMode?ReadingPaperColors.Dark:ReadingPaperColors.Light)
        {
            var color=!DarkMode&&value is null?originalBackground??preview:preview;
            var swatch=new Button{Classes={"swatch"},Background=Brush.Parse(color),Tag=value};
            Avalonia.Automation.AutomationProperties.SetName(swatch,name);

            swatch.Click+=(_,_)=>{if(DarkMode)darkBackground=value;else background=value;Publish();};
            if(settingsMode)StyleSettingsSwatch(swatch);
            Grid.SetColumn(swatch, ColorChoices.Children.Count * 2);
            ColorChoices.Children.Add(swatch);
        }
        UpdateColorSelection();
    }
    private void UpdateColorSelection()
    {
        foreach (var swatch in ColorChoices.Children.OfType<Button>())
            swatch.Classes.Set("selected", Equals(swatch.Tag, DarkMode?darkBackground:background));
    }
    private void Publish()
    {
        UpdateColorSelection();
        if (!initializing && SizeChoice.Value is { } size && LetterChoice.Value is { } letter && LineChoice.Value is { } line && PageMarginChoice.Value is { } margin)
            AppearanceChanged?.Invoke(new((FontChoice.SelectedItem as InstalledFontChoice)?.FamilyName ?? "系统默认", size, letter, line, background, margin,darkBackground,vertical));
    }
}
