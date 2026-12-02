using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using LazyCat.Services;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;

internal static partial class Program
{
    private static void CheckLiveTextSettings(MainWindow owner, TextReaderView reader, string source, string fixture)
    {
        var sourceHash = SHA256.HashData(File.ReadAllBytes(source));
        reader.SetZoom(1); WaitUntil(()=>!reader.Interaction.Formatting&&!reader.Surface.IsLoading);
        Pump(reader.JumpAsync(50));
        var position = reader.Surface.Position;
        var doc = reader.Document!;
        Check(owner.FindControl<Button>("TextAppearanceButton") is null,
            "The reader no longer exposes an Aa button");
        void OpenSettings() => typeof(MainWindow).GetMethod("TextAppearanceClick", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(owner, [null, new RoutedEventArgs()]);
        OpenSettings(); Pump(Task.Delay(80));
        var settingsWindow = owner.OwnedWindows.Single();
        var dialog = ((PreviewSettingsPanel)((ScrollViewer)settingsWindow.Content!).Content!).TypographyPanel!;
        Pump(dialog.FontNamesLoaded, 30000);
        try
        {
            Check(!dialog.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text is "效果预览" or "磅" or "像素" or "倍")
                && !dialog.GetVisualDescendants().OfType<Button>().Any(control => control.Content is "取消" or "完成" or "✓"),
                "Settings contains no preview, action buttons, swatch checkmarks or numeric units");
            var fonts = dialog.FindControl<ComboBox>("FontChoice")!;
            var installed = FontManager.Current.SystemFonts.Select(font => font.Name).ToHashSet();
            Check(fonts.Items.Cast<InstalledFontChoice>().Skip(1).All(font => installed.Contains(font.FamilyName)) && fonts.ItemCount > 1,
                "Font options come from the installed system font collection");
            Check(fonts.Items.Cast<InstalledFontChoice>().Any(font => font.DisplayName != font.FamilyName && font.DisplayName.Any(c => c is >= '\u4e00' and <= '\u9fff')),
                "Installed fonts with Chinese name metadata display their Chinese labels");
            Check(settingsWindow.Owner == owner && settingsWindow.IsVisible,
                "Typography opens in the shared owned settings window");
            var readerArea=owner.FindControl<Grid>("ReaderArea")!;
            var fontChoice=dialog.FindControl<ComboBox>("FontChoice")!;
            fontChoice.Focus();Pump(Task.Delay(10));var beforePanelClick=reader.Surface.Position;
            using(var pointer=new Avalonia.Input.Pointer(975,PointerType.Mouse,true))
            {
                // A settings-origin event must never start a reader gesture,
                // even if an old owner route delivers it to ReaderArea.
                var point=reader.Surface.TranslatePoint(new Point(80,80),owner)!.Value;
                var press=new PointerPressedEventArgs(fontChoice,pointer,owner,point,0,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,1);
                readerArea.RaiseEvent(press);
                Check(typeof(MainWindow).GetField("pagePress",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(owner) is null,
                    $"The settings pointer press does not start a reader gesture (handled={press.Handled})");
                readerArea.RaiseEvent(new PointerReleasedEventArgs(fontChoice,pointer,owner,point,1,
                    new PointerPointProperties(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
                Pump(Task.Delay(30));
                Check(reader.Surface.Position==beforePanelClick&&settingsWindow.IsVisible,"Clicks routed from settings do not turn the underlying TXT page");
                readerArea.RaiseEvent(new PointerPressedEventArgs(dialog,pointer,owner,point,2,
                    new PointerPointProperties(RawInputModifiers.RightMouseButton,PointerUpdateKind.RightButtonPressed),KeyModifiers.None,1));
                Pump(Task.Delay(180));
                Check(!owner.FindControl<ReadingHoldIndicator>("ReadingHoldProgress")!.IsVisible,"Settings panel right presses do not start the reader's hold ring");
                readerArea.RaiseEvent(new PointerReleasedEventArgs(dialog,pointer,owner,point,3,
                    new PointerPointProperties(RawInputModifiers.None,PointerUpdateKind.RightButtonReleased),KeyModifiers.None,MouseButton.Right));
            }
            var sizeInput = dialog.FindControl<NumericUpDown>("SizeChoice")!;
            Check(sizeInput.VerticalContentAlignment == Avalonia.Layout.VerticalAlignment.Center && Math.Abs(sizeInput.BorderThickness.Left - 1) < .01,
                "Settings numeric controls have thin borders and vertically centered values");
            var increases = sizeInput.GetVisualDescendants().OfType<RepeatButton>().Single(part => part.Name == "PART_IncreaseButton");
            var decreases = sizeInput.GetVisualDescendants().OfType<RepeatButton>().Single(part => part.Name == "PART_DecreaseButton");
            Check(Math.Abs(increases.Bounds.Width - 36) < .1 && increases.TranslatePoint(default, dialog)!.Value.Y < decreases.TranslatePoint(default, dialog)!.Value.Y,
                $"Wider increment and decrement buttons are stacked vertically ({increases.Bounds}; {decreases.Bounds})");
            var letterInput = dialog.FindControl<NumericUpDown>("LetterChoice")!;
            var minimumArrow = letterInput.GetVisualDescendants().OfType<RepeatButton>().Single(part => part.Name == "PART_DecreaseButton");
            var minimumPresenter = minimumArrow.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");
            Check(!minimumArrow.IsEnabled && minimumPresenter.Background is ISolidColorBrush minimumFill
                && minimumArrow.Background is ISolidColorBrush regularFill && minimumFill.Color == regularFill.Color,
                "Minimum letter spacing disables decrease without a pressed-looking background");
            using (var initial = new RenderTargetBitmap(PixelSize.FromSize(dialog.Bounds.Size, 1)))
            { initial.Render(dialog); initial.Save(Path.Combine(fixture, "text-settings-default.png")); }
            foreach (var numeric in new[] { sizeInput, dialog.FindControl<NumericUpDown>("LetterChoice")!, dialog.FindControl<NumericUpDown>("LineChoice")! })
            {
                var editor = numeric.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_TextBox");
                var up = numeric.GetVisualDescendants().OfType<RepeatButton>().Single(part => part.Name == "PART_IncreaseButton");
                var down = numeric.GetVisualDescendants().OfType<RepeatButton>().Single(part => part.Name == "PART_DecreaseButton");
                editor.Focus(); Pump(Task.Delay(10));
                Check(editor.IsFocused, $"{numeric.Name}: direct number editing retains input focus");
                var oldValue = numeric.Value;
                PressArrow(up);
                Check(!editor.IsKeyboardFocusWithin && numeric.Value == oldValue + numeric.Increment,
                    $"{numeric.Name}: first upper-arrow press changes the value and leaves text editing");
                PressArrow(down);
                Check(!editor.IsKeyboardFocusWithin && numeric.Value == oldValue,
                    $"{numeric.Name}: first lower-arrow press changes the value without input focus");
            }

            void PressArrow(RepeatButton arrow)
            {
                var root = (Visual)arrow.GetVisualRoot()!;
                var point = arrow.TranslatePoint(new Point(arrow.Bounds.Width / 2, arrow.Bounds.Height / 2), root)!.Value;
                using var pointer = new Avalonia.Input.Pointer(73, PointerType.Mouse, true);
                arrow.RaiseEvent(new PointerPressedEventArgs(arrow, pointer, root, point, 0,
                    new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
                arrow.RaiseEvent(new PointerReleasedEventArgs(arrow, pointer, root, point, 1,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
                Pump(Task.Delay(10));
            }
            var swatches = dialog.FindControl<Panel>("ColorChoices")!.Children.OfType<Button>().ToArray();
            Check(swatches.Length == 4 && swatches.All(color => color.Width == color.Height && !Equals(color.Tag, "#282A2E")),
                "Background palette uses four square swatches and no dark-gray option");
            var beforeKeys = reader.Surface.Position;
            fonts.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            fonts.IsDropDownOpen = false;
            Check(reader.Surface.Position == beforeKeys, "Settings keyboard navigation cannot scroll the TXT body");
            var originalSize = sizeInput.Value;
            increases.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(sizeInput.Value == originalSize + 1, "The compact upper arrow increments the numeric value");
            var selectedFont = fonts.Items.Cast<InstalledFontChoice>().First(font => font.FamilyName != "系统默认");
            fonts.SelectedItem = selectedFont;
            dialog.FindControl<NumericUpDown>("SizeChoice")!.Value = 30;
            dialog.FindControl<NumericUpDown>("LetterChoice")!.Value = 2;
            dialog.FindControl<NumericUpDown>("LineChoice")!.Value = 2;
            var colors = dialog.FindControl<Panel>("ColorChoices")!.Children.OfType<Button>();
            colors.Single(color => Equals(color.Tag, "#F5EBD8")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(Task.Delay(40));
            Check(reader.Surface.FontSize == 30 && reader.Surface.Appearance.Font == selectedFont.FamilyName,
                "Font and size changes reach the real TXT surface before the dialog closes");
            Check(((Grid)reader.Surface.Parent!).Background is ISolidColorBrush paper && paper.Color == Color.Parse("#F5EBD8"),
                "Background changes repaint the entire real reading paper immediately");
            owner.RequestedThemeVariant = settingsWindow.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark; Pump(Task.Delay(20));
            Check(((Grid)reader.Surface.Parent!).Background is ISolidColorBrush dark && dark.Color == Color.Parse("#202124"),
                "Dark mode controls the paper even when a light background color was selected");
            var darkChoices=dialog.FindControl<Panel>("ColorChoices")!;
            Check(darkChoices.Children.OfType<Button>().Select(b=>Avalonia.Automation.AutomationProperties.GetName(b))
                .SequenceEqual(new[]{"原色","深褐","墨绿","蓝灰"}),"TXT dark palette exposes the four agreed choices");
            foreach(var (_,color,_) in LazyCat.Core.ReadingPaperColors.Dark.Skip(1))
            {
                darkChoices.Children.OfType<Button>().Single(b=>Equals(b.Tag,color)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(Task.Delay(20));
                Check(((Grid)reader.Surface.Parent!).Background is ISolidColorBrush fill&&fill.Color==Color.Parse(color!),
                    "TXT dark swatch repaints the actual paper "+color);
            }
            owner.RequestedThemeVariant = settingsWindow.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light; Pump(Task.Delay(20));
            Check(((Grid)reader.Surface.Parent!).Background is ISolidColorBrush light && light.Color == Color.Parse("#F5EBD8"),
                "Returning to light mode restores the chosen paper color");
            owner.RequestedThemeVariant=settingsWindow.RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Dark;Pump(Task.Delay(20));
            Check(((Grid)reader.Surface.Parent!).Background is ISolidColorBrush remembered&&remembered.Color==Color.Parse("#242D38"),
                "TXT remembers dark selection independently from the light selection");
            using(var darkShot=new RenderTargetBitmap(PixelSize.FromSize(dialog.Bounds.Size,2)))
            {darkShot.Render(dialog);darkShot.Save(Path.Combine(fixture,"text-settings-dark.png"));}
            owner.RequestedThemeVariant=settingsWindow.RequestedThemeVariant=Avalonia.Styling.ThemeVariant.Light;Pump(Task.Delay(20));
            var layout = TextPageLayouts(reader.Surface).First();
            Check(layout.TextLines.Count > 1 && Math.Abs(layout.TextLines[0].Height - 60) < 1,
                "Live text layout applies the selected font size and line spacing");
            using var expected = new TextLayout("ABCD", Typeface.Default, 30, Brushes.Black, letterSpacing: 2);
            using var spaced = LazyCat.Services.GlyphSafeText.CreateLayout("ABCD", Typeface.Default, 30, Brushes.Black, 600, letterSpacing: 2);
            Check(Math.Abs(expected.Width - spaced.Width) < .1,
                "Glyph-safe shaping preserves the requested character spacing");
            dialog.FindControl<NumericUpDown>("SizeChoice")!.Value = 18;
            dialog.FindControl<NumericUpDown>("SizeChoice")!.Value = 30;
            Pump(Task.Delay(30));
            Check(Math.Abs(reader.Surface.Position - position) < 1024 && ReferenceEquals(doc, reader.Document) && doc.CheckpointCount <= 4096,
                "Repeated live reflow holds the source anchor while the byte index stays bounded");
            using var image = new RenderTargetBitmap(PixelSize.FromSize(dialog.Bounds.Size, 1));
            image.Render(dialog); image.Save(Path.Combine(fixture, "text-settings-dialog.png"));
        }
        finally { settingsWindow.Close(); Pump(Task.Delay(40)); }
        Check(!settingsWindow.IsVisible
            && owner.FindControl<TextBlock>("PageNumberText")!.Text!.StartsWith("页码：")
            && !owner.FindControl<TextBox>("PageJumpInput")!.Text!.Contains('%'),
            "Closing the settings window refreshes numbered navigation for the final layout");
        Check(SHA256.HashData(File.ReadAllBytes(source)).SequenceEqual(sourceHash),
            "Live typography and background changes never modify the TXT source");
        WaitUntil(()=>reader.Interaction.CanNavigate&&!reader.Surface.IsLoading,30000);
        OpenSettings(); Pump(Task.Delay(80));
        var reopenedWindow = owner.OwnedWindows.Single();
        var reopened = ((PreviewSettingsPanel)((ScrollViewer)reopenedWindow.Content!).Content!).TypographyPanel!;
        Check(reopened.FindControl<NumericUpDown>("SizeChoice")!.Value == 30,
            "Reopening settings retains the applied reading style without a confirmation action");
        reopenedWindow.Close(); Pump(Task.Delay(40));
    }
}
