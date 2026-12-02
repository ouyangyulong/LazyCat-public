using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LazyCat.Controls;
using LazyCat.Core;

internal static partial class Program
{
    private sealed class SettingsFocusCheckApp : LazyCat.App
    {
        public static string Output = "";

        protected override LazyCat.MainWindow CreateMainWindow() => new(
            new RecentFilesStore(Path.Combine(Output, "recent.json")), locationProvider: () => [],
            windowSettings: new WindowSettingsStore(Path.Combine(Output, "window.json")));

        public override void OnFrameworkInitializationCompleted()
        {
            base.OnFrameworkInitializationCompleted();
            var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var main = (LazyCat.MainWindow)desktop.MainWindow!;
            main.Opened += async (_, _) =>
            {
                try
                {
                    await Task.Delay(250);
                    main.Activate();
                    const System.Reflection.BindingFlags flags =
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    typeof(LazyCat.MainWindow).GetMethod("SidebarSettingsClick", flags)!.Invoke(main, [null, new RoutedEventArgs()]);
                    var settings = main.OwnedWindows.Single();
                    var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    settings.Activated += (_, _) => activated.TrySetResult();
                    if (!settings.IsActive)
                    {
                        settings.Activate();
                        await activated.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    }
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    settings.Closed += (_, _) => closed.TrySetResult();
                    var other = new Window { Title = "Settings focus check", Width = 250, Height = 150 };
                    other.Show();
                    other.Activate();
                    await Task.Delay(300);
                    Check(other.IsActive && settings.IsVisible, "Activating a separate window leaves settings open");
                    settings.Activate();
                    settings.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                    await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Check(!settings.IsVisible, "Escape closes the settings window");
                    desktop.Shutdown(0);
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error);
                    desktop.Shutdown(1);
                }
            };
        }
    }

    private static void CheckFontSettings(string output)
    {
        var saved=new TextAppearanceSettings(Size:29,LetterSpacing:3,LineSpacing:1.4m,PageMargin:50,Vertical:true);
        var panel=new PreviewSettingsPanel();panel.Initialize(new(190,190),new(4,512),output);
        var changes=0;panel.InitializeTypography(()=>saved);panel.TypographyChanged+=value=>{saved=value;changes++;};
        var window=new Window{Title="设置",Width=PreviewSettingsPanel.DialogWidth,SizeToContent=SizeToContent.Height,CanResize=false,Content=panel};
        window.Show();panel.SelectTypography();Pump(panel.TypographyPanel!.FontNamesLoaded,15000);Pump(Task.Delay(150));
        var editor=panel.TypographyPanel!;
        Check(editor.FindControl<NumericUpDown>("SizeChoice")!.Value==29,"Settings reuses current typography values");
        var marginControl = editor.FindControl<NumericUpDown>("PageMarginChoice")!;
        Check(editor.FindControl<Grid>("PageMarginRow")!.IsVisible && marginControl.AllowSpin
            && marginControl.GetVisualDescendants().OfType<RepeatButton>().Count(button => button.IsEffectivelyVisible) == 2,
            "Typography shows both page-margin adjustment arrows");
        panel.InitializeEncoding("auto");
        var encoding=panel.FindControl<ComboBox>("TextEncodingChoice")!;
        Check(encoding.SelectedItem is TextEncodingChoice { Id: "auto" } && encoding.ItemCount == 11,"TXT encoding defaults to Auto and offers the existing supported encodings");
        string? selectedEncoding = null;
        panel.EncodingChanged += value => selectedEncoding = value;
        encoding.SelectedItem = TextEncodingSettings.Choices.Single(x=>x.Id=="utf-8");
        Check(selectedEncoding=="utf-8","Encoding selection publishes the actual decoder choice");
        Check(editor.FindControl<ComboBox>("FontChoice")!.FontSize==15&&editor.FindControl<NumericUpDown>("SizeChoice")!.FontSize==15,"Typography uses the same 15px settings text size");
        var labels=editor.GetVisualDescendants().OfType<Grid>().Where(x=>x.GetType().Name=="DistributedSettingsLabel"&&x.IsEffectivelyVisible).ToArray();
        Check(labels.Length==6&&labels.Select(x=>x.Bounds.Width).Distinct().Count()==1,"Field labels share the widest label's measured bounds");
        foreach(var label in labels)
        {
            var glyphs=label.Children.OfType<TextBlock>().ToArray();
            Check(Math.Abs(glyphs[0].Bounds.Left)<1&&Math.Abs(glyphs[^1].Bounds.Right-label.Bounds.Width)<1,"Field labels align both first and last glyph edges");
        }
        var divider=panel.FindControl<Grid>("PreviewSettingsDivider")!;
        var lineLeft=divider.TranslatePoint(default,panel)!.Value.X;
        foreach(var tab in panel.FindControl<StackPanel>("SettingsNavigation")!.Children.OfType<Button>())
        {
            var last=((Grid)tab.Content!).Children.OfType<TextBlock>().Last();
            var gap=lineLeft-last.TranslatePoint(new Point(last.Bounds.Width,0),panel)!.Value.X;
            Console.WriteLine($"SPACING {tab.Name}: {gap:0.###}");
            Check(Math.Abs(gap-24)<.01,"Actual tab text ends 24 logical pixels before the divider: "+tab.Name);
        }
        var rightGap=labels[0].TranslatePoint(default,panel)!.Value.X-lineLeft-divider.Bounds.Width;
        Check(Math.Abs(rightGap-24)<.01,"Actual typography labels start 24 logical pixels after the divider");
        var font=editor.FindControl<ComboBox>("FontChoice")!;
        var colors=editor.FindControl<Grid>("ColorChoices")!.Children.OfType<Button>().ToArray();
        Check(Math.Abs(colors[0].TranslatePoint(default,editor)!.Value.X-font.TranslatePoint(default,editor)!.Value.X)<.01
            &&Math.Abs(colors[^1].TranslatePoint(new Point(colors[^1].Bounds.Width,0),editor)!.Value.X-font.TranslatePoint(new Point(font.Bounds.Width,0),editor)!.Value.X)<.01,
            "Paper color swatches align with both ends of the input field");
        var fieldStart = font.TranslatePoint(default, panel)!.Value.X;
        bool HasUniformRows(Panel section)
        {
            var rows = section.Children.Where(row => row.IsEffectivelyVisible).ToArray();
            return rows.Zip(rows.Skip(1), (upper, lower) => Math.Abs(lower.Bounds.Top - upper.Bounds.Bottom - 14) < .01).All(matches => matches)
                && rows.All(row =>
                {
                    var choices = (row as Grid)?.Children.OfType<UniformGrid>().FirstOrDefault();
                    var height = choices?.Children.Count == 4 ? 80 : 40;
                    return Math.Abs(row.Bounds.Height - height) < .01;
                });
        }
        Check(HasUniformRows(editor.FindControl<StackPanel>("AppearanceRows")!), "Typography uses 40-pixel field rows with 14-pixel gaps");
        var typography = panel.FindControl<StackPanel>("TypographyOptions")!;
        var encodingRow = panel.FindControl<Grid>("TextEncodingRow")!;
        Check(typography.Children[0] == encodingRow && encoding.IsEffectivelyVisible
            && Math.Abs(encodingRow.Bounds.Height - 40) < .01
            && Math.Abs(encoding.TranslatePoint(default, panel)!.Value.X - fieldStart) < .01
            && Math.Abs(font.TranslatePoint(default, panel)!.Value.Y
                - encodingRow.TranslatePoint(new Point(0, encodingRow.Bounds.Height), panel)!.Value.Y - 14) < .01,
            "TXT encoding is the first typography row with the same alignment and spacing as the font field");
        var encodingLabel = encodingRow.Children.OfType<Grid>().Single();
        var baselines = encodingLabel.Children.OfType<TextBlock>()
            .Select(part => part.Bounds.Top + part.TextLayout.Baseline).ToArray();
        Check(baselines.Max() - baselines.Min() < 1, "TXT and its Chinese label share a text baseline");
        bool SameFieldLabels(Panel rows, int count)
        {
            var fields = rows.GetVisualDescendants().OfType<Grid>()
                .Where(control => control.GetType().Name == "DistributedSettingsLabel" && control.IsEffectivelyVisible).ToArray();
            return fields.Length == count && fields.All(field =>
            {
                var glyphs = field.Children.OfType<TextBlock>().ToArray();
                return Math.Abs(field.Bounds.Width - labels[0].Bounds.Width) < .01
                    && Math.Abs(glyphs[0].Bounds.Left) < 1
                    && Math.Abs(glyphs[^1].Bounds.Right - field.Bounds.Width) < 1;
            });
        }
        editor.FindControl<NumericUpDown>("SizeChoice")!.Value=31;
        Check(saved.Size==31&&changes==1,"A typography edit publishes immediately");
        editor.GetVisualDescendants().OfType<Button>().Single(x=>x.Name=="ResetTypographyButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(saved.Size==new TextAppearanceSettings().Size&&saved.PageMargin==24&&saved.Vertical,"Typography reset restores size and margin and keeps writing direction");
        Check(selectedEncoding=="utf-8" && encoding.SelectedItem is TextEncodingChoice { Id: "utf-8" },"Typography reset leaves TXT encoding unchanged");
        void Snapshot(string name)
        {
            Pump(Task.Delay(80));var height=(int)Math.Ceiling(panel.Bounds.Height);
            using var bitmap=new RenderTargetBitmap(new PixelSize(PreviewSettingsPanel.DialogWidth,height));bitmap.Render(panel);bitmap.Save(System.IO.Path.Combine(output,name));
        }
        editor.FindControl<NumericUpDown>("SizeChoice")!.Value=29;editor.FindControl<NumericUpDown>("LetterChoice")!.Value=3;editor.FindControl<NumericUpDown>("LineChoice")!.Value=1.4m;
        Snapshot("font-light.png");
        var commonHeight = panel.Bounds.Height;
        var commonWindowHeight = window.ClientSize.Height;
        panel.InitializeEncoding(null);
        Pump(Task.Delay(80));
        Check(encoding.IsEffectivelyVisible && encoding.SelectedItem is TextEncodingChoice { Id: "auto" }
            && panel.Bounds.Height == commonHeight && window.ClientSize.Height == commonWindowHeight,
            "With no active TXT encoding, the typography field stays visible and uses Auto");
        panel.InitializeEncoding("utf-8");
        window.RequestedThemeVariant=ThemeVariant.Dark;Snapshot("font-dark.png");
        window.RequestedThemeVariant=ThemeVariant.Light;
        panel.FindControl<StackPanel>("SettingsNavigation")!.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var cacheRows = panel.FindControl<StackPanel>("PreviewSettingsOptions")!;
        Check(cacheRows.IsVisible,"Cache tab remains functional after typography edits");
        Snapshot("cache-light.png");
        Check(panel.FindControl<UniformGrid>("PreviewLoadChoices")!.Children.OfType<RadioButton>()
            .Select(option => option.Content as string).SequenceEqual(new[] { "2 个", "4 个", "6 个", "8 个" }),
            "All concurrency choices display the unit");
        Check(panel.Bounds.Height == commonHeight && window.ClientSize.Height == commonWindowHeight,
            "Switching from typography to cache preserves the settings window height");
        Check(HasUniformRows(cacheRows), "Cache uses the same row height, doubled for two-line choices, and the same gaps");
        Check(SameFieldLabels(cacheRows, 5) && Math.Abs(panel.WidthChoice.TranslatePoint(default, panel)!.Value.X - fieldStart) < .01,
            "Cache and typography share distributed label widths and the control start line");
        var widthRange = panel.FindControl<TextBlock>("PreviewWidthRange")!;
        var heightRange = panel.FindControl<TextBlock>("PreviewHeightRange")!;
        Check(widthRange.IsEffectivelyVisible && heightRange.IsEffectivelyVisible
            && widthRange.Text == $"{panel.WidthChoice.Minimum}–{panel.WidthChoice.Maximum} 像素"
            && heightRange.Text == $"{panel.HeightChoice.Minimum}–{panel.HeightChoice.Maximum} 像素",
            "Both thumbnail dimensions visibly show their actual input limits");
        window.RequestedThemeVariant=ThemeVariant.Dark;Snapshot("cache-dark.png");
        window.RequestedThemeVariant=ThemeVariant.Light;
        panel.InitializePageLayout(()=>saved);
        panel.FindControl<StackPanel>("SettingsNavigation")!.Children.OfType<Button>()
            .Single(button=>button.Name=="PageSettingsTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Snapshot("layout-light.png");
        Check(panel.Bounds.Height == commonHeight && window.ClientSize.Height == commonWindowHeight,
            "Switching from typography to page layout preserves the settings window height");
        var pageRows = panel.FindControl<StackPanel>("PageSettingsOptions")!;
        Check(HasUniformRows(pageRows), "Page layout uses the same row height and gaps");
        Check(SameFieldLabels(pageRows, 5) && SameFieldLabels(typography, 0)
            && Math.Abs(panel.FindControl<UniformGrid>("PageSettingsNumbering")!.TranslatePoint(default, panel)!.Value.X - fieldStart) < .01,
            "Page layout shares the field label width and control start used on the other two tabs");
        Check(!encoding.IsEffectivelyVisible && !pageRows.GetVisualDescendants().OfType<ComboBox>().Any(),
            "Page layout no longer includes the TXT encoding dropdown");
        window.RequestedThemeVariant=ThemeVariant.Dark;Snapshot("layout-dark.png");
        window.Close();
        var store=new TextAppearanceSettingsStore(System.IO.Path.Combine(output,"typography.json"));
        Pump(store.SaveAsync(new TextAppearanceSettings(Size:29,PageMargin:50,Vertical:true)));
        var source=System.IO.Path.Combine(output,"sample.txt");System.IO.File.WriteAllText(source,string.Concat(Enumerable.Repeat("字体设置验证。保持阅读位置。\n",300)));
        var encodingPath=System.IO.Path.Combine(output,"encoding.json");
        var encodingStore=new TextEncodingSettingsStore(encodingPath);
        encodingStore.Save("auto");
        var turnPath=System.IO.Path.Combine(output,"page-turn.json");
        var turnStore=new PageTurnStyleStore(turnPath);
        turnStore.Save(default,default);
        var originalBytes=System.IO.File.ReadAllBytes(source);
        var main=new LazyCat.MainWindow(new RecentFilesStore(System.IO.Path.Combine(output,"recent.json")),locationProvider:()=>[],textAppearanceSettings:store,
            windowSettings:new WindowSettingsStore(System.IO.Path.Combine(output,"window.json")),textEncodingSettings:encodingStore,pageTurnStyles:turnStore);
        main.Show();
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        Pump((Task)typeof(LazyCat.MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(main,[source])!,20000);
        typeof(LazyCat.MainWindow).GetMethod("SidebarSettingsClick",flags)!.Invoke(main,[null,new RoutedEventArgs()]);
        WaitUntil(()=>main.OwnedWindows.Any());
        var settings=main.OwnedWindows.Single();var page=(PreviewSettingsPanel)((ScrollViewer)settings.Content!).Content!;
        page.SelectTypography();page.TypographyPanel!.FindControl<NumericUpDown>("SizeChoice")!.Value=32;
        WaitUntil(()=>store.Load().Size==32,10000);
        var reader=main.FindControl<LazyCat.Controls.TextReaderView>("TextView")!;
        var properties = main.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
        Check(!properties.FindControl<Control>("ReadingConstraintNotice")!.IsVisible,
            "Opening a plain TXT through the main window does not show a markup warning");
        Check(reader.Surface.Appearance.Size==32,"Settings edits update the active TXT reader and its persisted preferences");
        Check(reader.Surface.Appearance.PageMargin==50&&reader.Surface.Appearance.Vertical,"Settings edits preserve layout and text direction");
        Pump(reader.WaitForLayoutAsync());
        var percent=reader.Percent;
        var actualEncoding=page.FindControl<ComboBox>("TextEncodingChoice")!;
        actualEncoding.SelectedItem=TextEncodingSettings.Choices.Single(x=>x.Id=="utf-8");
        WaitUntil(()=>encodingStore.Load()=="utf-8"&&reader.Document!.EncodingChoice=="utf-8",10000);
        Check(Math.Abs(reader.Percent-percent)<.1&&reader.Interaction.Formatting,"Settings decoder change preserves progress and the open appearance editor's interaction lock");
        Check(new TextEncodingSettingsStore(encodingPath).Load()=="utf-8","Manual encoding preference survives reloading the settings file");
        page.FindControl<StackPanel>("SettingsNavigation")!.Children.OfType<Button>().Single(button=>button.Name=="PageSettingsTab")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        RadioButton Choice(PreviewSettingsPanel settingsPanel, string name) => settingsPanel.FindControl<RadioButton>(name)!;
        Check(Choice(page, "PaperTurnChoice").IsChecked == true, "Paper animation is the default setting");
        Choice(page, "DirectTurnChoice").IsChecked = true;
        Check(Choice(page, "PaperTurnChoice").IsChecked == false, "Direct switching immediately clears the other choice");
        Pump(Task.Delay(50));
        var panelSize = settings.ClientSize;
        var contentBounds = page.Bounds;
        var ownerPointer = new Avalonia.Input.Pointer(181, PointerType.Mouse, true);
        main.RaiseEvent(new PointerPressedEventArgs(main, ownerPointer, main, new Point(12, 12), 0,
            new PointerPointProperties(Avalonia.Input.RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        Pump(Task.Delay(50));
        var hint = settings.GetVisualDescendants().OfType<TextBlock>()
            .SingleOrDefault(text => text.Text == "按 ESC 关闭设置面板");
        Check(settings.IsVisible && hint is not null && hint.Bounds.Height > 0
            && hint.GetVisualAncestors().OfType<OverlayLayer>().Any()
            && page.FindControl<TextBlock>("PreviewSettingsNotice")!.Text != hint.Text,
            "Clicking outside keeps settings open and shows a floating Escape hint");
        var bubble = (Border)hint!.GetVisualParent()!;
        var topLeft = bubble.TranslatePoint(default, settings)!.Value;
        var bottomRight = bubble.TranslatePoint(new Point(bubble.Bounds.Width, bubble.Bounds.Height), settings)!.Value;
        Check(topLeft.X >= 0 && topLeft.Y >= 0 && bottomRight.X <= panelSize.Width
            && Math.Abs((topLeft.X + bottomRight.X) / 2 - panelSize.Width / 2) <= 1
            && Math.Abs(panelSize.Height - bottomRight.Y - 16) <= 1,
            $"The settings hint is fully visible at the bottom center ({topLeft} to {bottomRight}, client {panelSize})");
        Check(settings.ClientSize == panelSize && page.Bounds == contentBounds,
            "The floating Escape hint leaves settings geometry unchanged");
        page.SelectTypography();
        WaitUntil(() => actualEncoding.IsEffectivelyVisible);
        actualEncoding.IsDropDownOpen = true;
        actualEncoding.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Check(settings.IsVisible && !actualEncoding.IsDropDownOpen, "Escape closes the open list first");
        settings.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        WaitUntil(() => !settings.IsVisible, 10000);
        WaitUntil(() => !reader.TurnAnimationEnabled && turnStore.Load().Style == PageTurnStyle.Direct);
        Pump(Task.Delay(150));
        Check(store.Load().Size==32,"Closing settings keeps the accepted typography change");main.Close();
        var heldPictures = new HeldTurnDecoder();
        main=new LazyCat.MainWindow(new RecentFilesStore(System.IO.Path.Combine(output,"recent-next.json")),locationProvider:()=>[],textAppearanceSettings:store,
            windowSettings:new WindowSettingsStore(System.IO.Path.Combine(output,"window-next.json")),textEncodingSettings:new TextEncodingSettingsStore(encodingPath),
            pageTurnStyles:new PageTurnStyleStore(turnPath), pageDecoder:heldPictures);
        main.Show();Pump((Task)typeof(LazyCat.MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(main,[source])!,20000);
        reader=main.FindControl<LazyCat.Controls.TextReaderView>("TextView")!;
        Check(reader.Document!.EncodingChoice=="utf-8","A newly opened TXT uses the saved decoding preference");
        Check(!reader.TurnAnimationEnabled, "Direct switching survives a new window and opening a book");
        var textOverlay = reader.GetVisualDescendants().OfType<PageTurnOverlay>().Single();
        var bookTurnNotice = main.FindControl<TextBlock>("LazyCatTurnNotice")!;
        var animated = false;
        var showedBookNotice = false;
        bookTurnNotice.PropertyChanged += (_, change) =>
        {
            if (change.Property == Visual.IsVisibleProperty && bookTurnNotice.IsVisible) showedBookNotice = true;
        };
        textOverlay.PropertyChanged += (_, change) =>
        {
            if (change.Property == Visual.IsVisibleProperty && textOverlay.IsVisible) animated = true;
        };
        foreach (var wide in new[] { false, true })
        {
            WaitUntil(() => reader.Interaction.CanNavigate);
            reader.SetWide(wide);
            Layout(main);
            Pump(reader.WaitForLayoutAsync());
            WaitUntil(() => reader.Surface.TotalPages is > 2 && reader.Interaction.CanNavigate, 10000);
            Pump(reader.JumpToPageAsync(1));
            var previous = reader.DisplayPageNumbers;
            var turns = wide ? Task.WhenAll(reader.TurnAsync(1), reader.TurnAsync(1)) : reader.TurnAsync(1);
            if (!wide) Check(bookTurnNotice.IsEffectivelyVisible, "The direct TXT footer notice is visible even for a fast turn");
            Pump(turns);
            var expected = previous.Last + (wide ? 3 : 1);
            Check(!animated && reader.DisplayPageNumbers.First == expected && previous.Last == (wide ? 2 : 1),
                $"Direct TXT navigation advances the full {(wide ? "spread" : "page")} with no animation overlay");
        }
        Check(showedBookNotice, "Direct TXT turns show the footer notice");
        WaitUntil(() => !bookTurnNotice.IsVisible);
        var pictures = Directory.CreateDirectory(Path.Combine(output, "direct-pictures")).FullName;
        for (var i = 0; i < 6; i++)
        {
            using var canvas = new SkiaSharp.SKBitmap(80, 120);
            canvas.Erase(new SkiaSharp.SKColor((byte)(40 + i * 40), 80, 120));
            using var pixels = canvas.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var file = File.Create(Path.Combine(pictures, $"{i}.png"));
            pixels.SaveTo(file);
        }
        Pump((Task)typeof(LazyCat.MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(main,[Path.Combine(pictures,"0.png")])!,20000);
        var pageModel = (ReadingSession)typeof(LazyCat.MainWindow).GetField("reading", flags)!.GetValue(main)!;
        var pictureOverlay = main.FindControl<PageTurnOverlay>("PageTurnEffect")!;
        var picture = main.FindControl<Image>("PageImage")!;
        var loadingPicture = main.FindControl<Border>("ReadingLoadingIndicator")!;
        pictureOverlay.PropertyChanged += (_, change) =>
        {
            if (change.Property == Visual.IsVisibleProperty && pictureOverlay.IsVisible) animated = true;
        };
        WaitUntil(() => picture.Source is not null && main.FindControl<TextBlock>("StatusText")!.Text == "阅读中");
        if (!pageModel.DoublePage) main.FindControl<MenuItem>("PageLayoutMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        WaitUntil(() => pageModel.SpreadEnd == 1 && main.FindControl<Image>("SecondPageImage")!.IsVisible);
        var displayed = picture.Source;
        main.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        WaitUntil(() => pageModel.SpreadStart == 2 && !ReferenceEquals(displayed, picture.Source)
            && main.FindControl<TextBlock>("StatusText")!.Text == "阅读中");
        Check(!animated && pageModel.SpreadEnd == 3 && pictureOverlay.IncomingLeft is null,
            "Direct picture turn changes both displayed pages without preparing or showing the animation");
        main.FindControl<MenuItem>("PageLayoutMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        WaitUntil(() => !pageModel.DoublePage && !main.FindControl<Image>("SecondPageImage")!.IsVisible
            && main.FindControl<TextBlock>("StatusText")!.Text == "阅读中");
        heldPictures.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        displayed = picture.Source;
        var nextPicture = main.FindControl<MenuItem>("NextPageMenu")!;
        nextPicture.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(!loadingPicture.IsVisible && bookTurnNotice.IsEffectivelyVisible,
            "A single direct image request immediately shows its footer status, before the delayed loading hint");
        WaitUntil(() => loadingPicture.IsVisible);
        using (var rendered = new RenderTargetBitmap(PixelSize.FromSize(main.Bounds.Size, 1)))
        {
            rendered.Render(main);
            rendered.Save(Path.Combine(output, "direct-turn-status.png"));
        }
        nextPicture.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(pageModel.Index == 4 && loadingPicture.IsVisible && ReferenceEquals(displayed, picture.Source)
            && !(bool)typeof(LazyCat.MainWindow).GetField("turnWaitingForQuiet", flags)!.GetValue(main)!,
            "An overlapping direct image request starts immediately and keeps its loading hint and previous image");
        heldPictures.Release.SetResult();
        WaitUntil(() => !loadingPicture.IsVisible && !ReferenceEquals(displayed, picture.Source)
            && main.FindControl<TextBlock>("StatusText")!.Text == "阅读中");
        Check(pageModel.Index == 4 && !animated, "The latest direct image target commits and clears its hint after decoding");
        Pump((Task)typeof(LazyCat.MainWindow).GetMethod("OpenFilePath",flags)!.Invoke(main,[source])!,20000);
        typeof(LazyCat.MainWindow).GetMethod("SidebarSettingsClick",flags)!.Invoke(main,[null,new RoutedEventArgs()]);
        WaitUntil(()=>main.OwnedWindows.Any());settings=main.OwnedWindows.Single();page=(PreviewSettingsPanel)((ScrollViewer)settings.Content!).Content!;
        page.SelectTypography();
        actualEncoding=page.FindControl<ComboBox>("TextEncodingChoice")!;
        actualEncoding.SelectedItem=TextEncodingSettings.Choices.Single(x=>x.Id=="utf-16");
        actualEncoding.SelectedItem=TextEncodingSettings.Choices.Single(x=>x.Id=="auto");
        WaitUntil(()=>new TextEncodingSettingsStore(encodingPath).Load()=="auto"&&reader.Document!.EncodingChoice=="auto",10000);
        Check(System.IO.File.ReadAllBytes(source).SequenceEqual(originalBytes),"Rapid encoding choices settle on Auto without modifying source bytes");
        var layoutTab = page.FindControl<StackPanel>("SettingsNavigation")!.Children.OfType<Button>()
            .Single(button => button.Name == "PageSettingsTab");
        page.SelectTypography();
        var margin = page.TypographyPanel!.FindControl<NumericUpDown>("PageMarginChoice")!;
        Check(margin.Value == 50m, "Typography shows the saved page margin");
        Pump(Task.Delay(60));
        var marginEditor = margin.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "PART_TextBox");
        marginEditor.Focus();
        marginEditor.Text = "44";
        marginEditor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        WaitUntil(() => store.Load().PageMargin == 44, 10000);
        layoutTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var options = page.FindControl<StackPanel>("PageSettingsOptions")!;
        Check(options.IsVisible && !actualEncoding.IsEffectivelyVisible
            && Choice(page, "SequentialNumberingChoice").IsChecked == true && Choice(page, "VerticalWritingChoice").IsChecked == true,
            "Page settings opens with the saved layout");
        Check(!options.Children.OfType<TextBlock>().Any() && !options.GetVisualDescendants().OfType<ComboBox>().Any(),
            "Page settings contains the layout choices without a TXT encoding dropdown");
        Check(Choice(page, "PaginatedChoice") is { IsEffectivelyEnabled: true, IsChecked: true }
            && Choice(page, "UnpaginatedChoice").IsEffectivelyEnabled
            && !Choice(page, "RightTurnChoice").IsEffectivelyEnabled
            && Choice(page, "LeftTurnChoice").IsChecked == true
            && !Choice(page, "SourceNumberingChoice").IsEffectivelyEnabled,
            "Vertical TXT locks leftward navigation and has no original page numbering");
        Check(page.FindControl<Panel>("PageSettingsEffect")!.Children.OfType<RadioButton>().Where(item => item.IsEffectivelyEnabled)
            .Select(item => item.Content).SequenceEqual(new[] { "纸张翻页", "直接切换", "水平滚动" })
            && Choice(page, "DirectTurnChoice").IsChecked == true, "Vertical TXT offers the three compatible paginated effects");
        Choice(page, "HorizontalWritingChoice").IsChecked = true;
        Check(Choice(page, "RightTurnChoice").IsEffectivelyEnabled && Choice(page, "ScrollTurnChoice").IsEffectivelyEnabled,
            "Horizontal TXT makes both directions and vertical scrolling available");
        WaitUntil(() => store.Load() is { PageMargin: 44, Vertical: false, UseSourcePageLabels: false }, 10000);
        Check(reader.Surface.Appearance is { PageMargin: 44, Vertical: false, UseSourcePageLabels: false, Size: 32 },
            "Layout edits apply to open TXT and persist globally without changing typography");
        page.SelectTypography();
        page.TypographyPanel!.FindControl<NumericUpDown>("SizeChoice")!.Value = 33;
        WaitUntil(() => store.Load().Size == 33, 10000);
        Check(store.Load() is { PageMargin: 44, Vertical: false, UseSourcePageLabels: false },
            "Typography edits preserve page layout and source numbering preference");
        layoutTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        page.FindControl<Button>("ResetPageSettings")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitUntil(() => new PageTurnStyleStore(turnPath).Load() == default && reader.TurnAnimationEnabled);
        Check(reader.TurnAnimationEnabled, "Layout reset restores the paper transition preference");
        Check(reader.Surface.Appearance is { Size: 33, PageMargin: 44 } && encodingStore.Load() == "auto", "Layout reset preserves size, margin and encoding");
        settings.Close();
        Pump(Task.Delay(150));main.Close();

        var direct = new PageTurnStyleStore(null);
        direct.Save(new(Style: PageTurnStyle.Direct), default);
        var imageReader = new LazyCat.MainWindow(new RecentFilesStore(Path.Combine(output, "cached-pictures.json")),
            locationProvider: () => [], pageTurnStyles: direct,
            windowSettings: new WindowSettingsStore(Path.Combine(output, "cached-window.json")));
        imageReader.Show();
        try
        {
            Pump((Task)typeof(LazyCat.MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(imageReader, [Path.Combine(pictures, "0.png")])!, 20000);
            var image = imageReader.FindControl<Image>("PageImage")!;
            var note = imageReader.FindControl<TextBlock>("LazyCatTurnNotice")!;
            var cache = (LazyCat.Services.ReadingPageCache)typeof(LazyCat.MainWindow).GetField("pageCache", flags)!.GetValue(imageReader)!;
            WaitUntil(() => image.Source is not null && cache.Count >= 2);
            var initialImage = image.Source;
            var turn = System.Diagnostics.Stopwatch.StartNew();
            imageReader.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(note.IsEffectivelyVisible, "A normal turn on the production image cache immediately shows the status");
            WaitUntil(() => !ReferenceEquals(initialImage, image.Source) && imageReader.FindControl<TextBlock>("StatusText")!.Text == "阅读中");
            Console.WriteLine($"Direct local picture: {turn.ElapsedMilliseconds} ms from action to ready picture");
            Check(imageReader.FindControl<LazyCat.Controls.FileGrid>("FileList")!.SelectedEntry?.Item.Name == "1.png",
                "The production image path commits the correct picture and synchronizes the selected file");
        }
        finally { imageReader.Close(); }
    }
}
