using Avalonia.Controls;
using Avalonia.Automation;
using LazyCat.Core;

namespace LazyCat.Controls;

public partial class PreviewSettingsPanel : UserControl
{
    public const int DialogWidth = 512;
    private readonly RadioButton[] loads;
    private readonly RadioButton[] capacities;
    private readonly double fieldLabelWidth;
    private bool initializing;
    private Func<TextAppearanceSettings>? readTypography;
    private Func<TextAppearanceSettings>? readPageLayout;
    private TextAppearancePanel? typography;
    private ReadingPageSettings pageSettings = new(ReadingSettingsKind.Defaults, SourcePageLabels: true);
    private ReadingPreferences preferredReading;
    public event Action<TextAppearanceSettings>? TypographyChanged;
    public event Action? TypographyOpened;
    public event Action<TextAppearanceSettings>? PageLayoutChanged;
    public event Action<ReadingPreferences>? ReadingPreferencesChanged;
    public event Action<string>? EncodingChanged;
    public TextAppearancePanel? TypographyPanel=>typography;
    public void InitializeTypography(Func<TextAppearanceSettings> read) => readTypography = read;

    public void InitializeEncoding(string? choice) => SetEncodingChoice(TextEncodingSettings.Normalize(choice));

    public void SetEncodingChoice(string choice)
    {
        var previous = initializing;
        initializing = true;
        TextEncodingChoice.SelectedItem = TextEncodingSettings.Choices.First(item => item.Id == TextEncodingSettings.Normalize(choice));
        initializing = previous;
    }
    public void InitializePageLayout(Func<TextAppearanceSettings> read) => readPageLayout = read;

    internal void InitializeReadingPreferences(ReadingPreferences preferences, ReadingPageSettings settings)
    {
        pageSettings = settings;
        preferredReading = preferences;
        UpdatePageSettingsControls();
    }

    private void UpdatePageSettingsControls()
    {
        var layout = readPageLayout?.Invoke() ?? new TextAppearanceSettings();
        var effective = pageSettings.Resolve(preferredReading, layout.Vertical);
        var available = pageSettings.CanTurnPages;
        var paginated = !effective.TextIsUnpaginated;
        var vertical = pageSettings.CanReflow && paginated && layout.Vertical;
        var directionApplies = available && effective.Style != PageTurnStyle.ContinuousScroll;
        var directionLocked = pageSettings.LocksDirection(vertical);

        initializing = true;
        SetChoice(PageSettingsReadingMode, !available ? null : paginated ? PaginatedChoice : UnpaginatedChoice);
        SetChoice(PageSettingsEffect, !available ? null : effective.Style switch
        {
            PageTurnStyle.Direct => DirectTurnChoice,
            PageTurnStyle.ContinuousScroll => ScrollTurnChoice,
            PageTurnStyle.HorizontalScroll => HorizontalTurnChoice,
            _ => PaperTurnChoice
        });
        SetChoice(PageSettingsDirection, !directionApplies ? null : directionLocked || effective.TurnsLeft ? LeftTurnChoice : RightTurnChoice);
        SetChoice(PageSettingsWriting, !pageSettings.CanReflow ? null : vertical ? VerticalWritingChoice : HorizontalWritingChoice);
        SetChoice(PageSettingsNumbering, !pageSettings.CanReflow || !paginated ? null
            : layout.UseSourcePageLabels && pageSettings.SourcePageLabels ? SourceNumberingChoice : SequentialNumberingChoice);
        initializing = false;

        PageSettingsReadingMode.IsEnabled = pageSettings.CanReflow;
        PageSettingsWriting.IsEnabled = pageSettings.CanReflow && paginated;
        PageSettingsNumbering.IsEnabled = pageSettings.CanReflow && paginated;
        SourceNumberingChoice.IsEnabled = pageSettings.SourcePageLabels;
        PageSettingsDirection.IsEnabled = directionApplies && !directionLocked;
        PageSettingsEffect.IsEnabled = available && paginated;
        ScrollTurnChoice.IsEnabled = !vertical;
        ResetPageSettings.IsEnabled = available;
    }

    private void SetReadingPreferences(ReadingPreferences preferences)
    {
        var previous = preferredReading;
        preferredReading = preferences;
        UpdatePageSettingsControls();
        if (preferredReading != previous) ReadingPreferencesChanged?.Invoke(preferredReading);
    }

    private void SelectPageLayout()
    {
        if (readPageLayout is null) return;
        UpdatePageSettingsControls();
        SelectTab(2);
    }

    private void UpdatePageLayout(Func<TextAppearanceSettings, TextAppearanceSettings> update, bool updateControls = true)
    {
        if (initializing || readPageLayout is null || !pageSettings.CanReflow) return;
        var current = readPageLayout();
        var updated = update(current);
        if (updated != current) PageLayoutChanged?.Invoke(updated);
        if (updateControls) UpdatePageSettingsControls();
    }

    private static void SetChoice(Panel group, RadioButton? selected)
    {
        foreach (var button in group.Children.OfType<RadioButton>())
            if (button != selected) button.IsChecked = false;
        if (selected is not null) selected.IsChecked = true;
    }

    private void WirePageChoices(Panel group, Action<RadioButton> select)
    {
        foreach (var button in group.Children.OfType<RadioButton>())
            button.IsCheckedChanged += (_, _) =>
            {
                if (initializing || button.IsChecked != true) return;
                if (button.IsEffectivelyEnabled) select(button);
                else UpdatePageSettingsControls();
            };
    }
    public void SelectTypography()
    {
        if(readTypography is null)return;
        if(typography is null)
        {
            TypographyOpened?.Invoke();
            typography=new TextAppearancePanel(readTypography(), showPageMargin: pageSettings.CanReflow, minimumPageMargin: TextAppearanceSettings.MinimumTextPageMargin, settingsLabelWidth: fieldLabelWidth);
            typography.AppearanceChanged+=value=>TypographyChanged?.Invoke(value);
            TypographyHost.Content=typography;
        }
        SelectTab(1);
    }

    private void SelectTab(int selectedIndex)
    {
        PreviewSettingsOptions.IsVisible = selectedIndex == 0;
        TypographyOptions.IsVisible = selectedIndex == 1;
        PageSettingsOptions.IsVisible = selectedIndex == 2;
        foreach (var (button, index) in SettingsNavigation.Children.OfType<Button>().Select((button, index) => (button, index)))
            button.Classes.Set("active", index == selectedIndex);
        // Match the navigation rail: the selected tab opens into the content side.
        SettingsDividerTop.Height = selectedIndex * 52;
        SettingsDividerGap.Height = 52;
    }

    private void InitializeNavigation()
    {
        var labels = new[] { "缩略图与缓存", "字型与字号", "翻页与排版" };
        var names = new[] { "CacheSettingsTab", "TypographySettingsTab", "PageSettingsTab" };
        var width = DistributedSettingsLabel.MeasureWidth(labels, fontWeight: Avalonia.Media.FontWeight.SemiBold);
        for (var i = 0; i < labels.Length; i++)
        {
            var button = new Button
            {
                Name = names[i], Classes = { "index-tab", "settings-tab" },
                Content = new DistributedSettingsLabel(labels[i], width) { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right }, FontSize = 15,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left
            };
            Avalonia.Automation.AutomationProperties.SetName(button, labels[i]);
            if (i == 0) button.Click += (_, _) => SelectTab(0);
            if (i == 1) button.Click += (_, _) => SelectTypography();
            if (i == 2) button.Click += (_, _) => SelectPageLayout();
            SettingsNavigation.Children.Add(button);
        }
        SelectTab(0);
    }
    public event Action<bool>? Changed;
    public event Action? ClearRequested;
    public event Action? OpenLocationRequested;
    public event Action? LocationRequested;
    public NumericUpDown WidthChoice => PreviewWidthChoice;
    public NumericUpDown HeightChoice => PreviewHeightChoice;
    public int ConcurrentLoads => Selected(loads);
    public int CapacityMiB => Selected(capacities);
    private static int Number(RadioButton button) => int.Parse((string)button.Tag!, System.Globalization.CultureInfo.InvariantCulture);
    private static int Selected(RadioButton[] buttons) => Number(buttons.First(b => b.IsChecked == true));
    public PreviewSettingsPanel()
    {
        InitializeComponent();
        var sections = new[] { PreviewSettingsOptions, TypographyOptions, PageSettingsOptions };
        var fields = sections.SelectMany(section => section.Children.OfType<Grid>());
        fieldLabelWidth = DistributedSettingsLabel.MeasureWidth(fields.Select(row => row.Children.OfType<TextBlock>().First().Text!)
            .Append("纸张颜色"));
        foreach (var section in sections) DistributedSettingsLabel.AlignRows(section, fieldLabelWidth);
        // Reserve the full typography height, including encoding, optional margins, and reset.
        const int typographyRows = 8;
        PreviewSettingsLayout.RowDefinitions[0].MinHeight =
            typographyRows * DistributedSettingsLabel.FieldHeight + (typographyRows - 1) * DistributedSettingsLabel.FieldSpacing;
        var dimensionRange = $"{ThumbnailDimensions.Minimum}–{ThumbnailDimensions.Maximum} 像素";
        PreviewWidthRange.Text = PreviewHeightRange.Text = dimensionRange;
        foreach (var dimension in new[] { PreviewWidthChoice, PreviewHeightChoice })
        {
            dimension.Minimum = ThumbnailDimensions.Minimum;
            dimension.Maximum = ThumbnailDimensions.Maximum;
            AutomationProperties.SetHelpText(dimension, dimensionRange);
        }
        InitializeNavigation();
        UpdatePageSettingsControls();
        PreviewWidthChoice.ParsingNumberStyle = PreviewHeightChoice.ParsingNumberStyle = System.Globalization.NumberStyles.Integer;
        TextEncodingChoice.ItemsSource = TextEncodingSettings.Choices;
        TextEncodingChoice.SelectionChanged += (_, _) =>
        {
            if (!initializing && TextEncodingChoice.SelectedItem is TextEncodingChoice choice)
                EncodingChanged?.Invoke(choice.Id);
        };
        WirePageChoices(PageSettingsNumbering, choice => UpdatePageLayout(layout => layout with
            { UseSourcePageLabels = choice == SourceNumberingChoice }));
        WirePageChoices(PageSettingsWriting, choice => UpdatePageLayout(layout => layout with
            { Vertical = choice == VerticalWritingChoice }));
        WirePageChoices(PageSettingsReadingMode, choice => SetReadingPreferences(preferredReading with
            { Mode = choice == UnpaginatedChoice ? ReadingMode.Unpaginated : ReadingMode.Paginated }));
        WirePageChoices(PageSettingsEffect, choice => SetReadingPreferences(preferredReading with
        {
            Style = choice == HorizontalTurnChoice ? PageTurnStyle.HorizontalScroll
                : choice == ScrollTurnChoice ? PageTurnStyle.ContinuousScroll
                : choice == DirectTurnChoice ? PageTurnStyle.Direct : PageTurnStyle.Paper
        }));
        WirePageChoices(PageSettingsDirection, choice => SetReadingPreferences(preferredReading with
            { HorizontalLeft = choice == LeftTurnChoice }));
        ResetPageSettings.Click += (_, _) =>
        {
            if (!pageSettings.CanTurnPages) return;
            if (pageSettings.CanReflow)
            {
                var defaults = new TextAppearanceSettings();
                UpdatePageLayout(layout => layout with
                {
                    Vertical = defaults.Vertical,
                    UseSourcePageLabels = !pageSettings.SourcePageLabels && layout.UseSourcePageLabels
                }, updateControls: false);
            }
            SetReadingPreferences(preferredReading with
            {
                Mode = pageSettings.CanReflow ? ReadingMode.Paginated : preferredReading.Mode,
                Style = PageTurnStyle.Paper,
                HorizontalLeft = pageSettings.Kind == ReadingSettingsKind.FixedPages ? false : null
            });
        };
        loads = [PreviewLoads2, PreviewLoads4, PreviewLoads6, PreviewLoads8];
        capacities = [PreviewCapacity256, PreviewCapacity512, PreviewCapacity1024, PreviewCapacity2048];
        void WireCacheChoices(Panel group)
        {
            WirePageChoices(group, selected =>
            {
                SetChoice(group, selected);
                Changed?.Invoke(false);
            });
        }
        WireCacheChoices(PreviewLoadChoices);
        WireCacheChoices(PreviewCapacityChoices);
        PreviewWidthChoice.ValueChanged += (_, _) => { if (!initializing) Changed?.Invoke(true); };
        PreviewHeightChoice.ValueChanged += (_, _) => { if (!initializing) Changed?.Invoke(true); };
        ClearPreviewCacheButton.Click += (_, _) => ClearRequested?.Invoke();
        PreviewCacheLocationChoice.Click += (_, _) => OpenLocationRequested?.Invoke();
        ChangePreviewCacheLocationButton.Click += (_, _) => LocationRequested?.Invoke();
    }
    public void Initialize(ThumbnailDimensions dimensions, PreviewCacheSettings options, string directory)
    {
        initializing = true;
        options = options.Normalize();
        PreviewWidthChoice.Value = dimensions.Width; PreviewHeightChoice.Value = dimensions.Height;
        foreach (var button in loads) button.IsChecked = Number(button) == options.ConcurrentLoads;
        foreach (var button in capacities) button.IsChecked = Number(button) == options.CapacityMiB;
        SetLocation(directory); initializing = false;
    }
    public void SetLocation(string directory) => PreviewCacheLocationText.Text = directory;
    public void SetBusy(bool busy)
    {
        foreach (var control in loads.Concat(capacities).Cast<Control>().Concat([PreviewWidthChoice, PreviewHeightChoice, PreviewCacheLocationChoice, ChangePreviewCacheLocationButton, ClearPreviewCacheButton]))
            control.IsEnabled = !busy;
    }
    public void Notice(string? text)
    { PreviewSettingsNotice.Text = text; PreviewSettingsNotice.IsVisible = !string.IsNullOrEmpty(text); }
}
