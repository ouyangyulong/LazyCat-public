using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

internal static partial class Program
{
    private static void CheckContinuousText(string fixture)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var source = Path.Combine(fixture, "continuous.txt");
        File.WriteAllLines(source, Enumerable.Range(1, 2500).Select(i => $"第 {i:D4} 行 这是一段用于检验跨读取窗口滚动的文字。"));
        var preferencePath = Path.Combine(fixture, "turn.json");
        var preferences = new PageTurnStyleStore(preferencePath);
        var legacy = Path.Combine(fixture,"legacy-turn.json");
        File.WriteAllText(legacy,"1");
        var legacyMode = Path.ChangeExtension(legacy,"mode.json");
        File.WriteAllText(legacyMode,"false");
        Check(new PageTurnStyleStore(legacy).Load() == new ReadingPreferences(Style: PageTurnStyle.Direct),
            "The old numeric effect still loads as a paginated preference");
        File.WriteAllText(legacyMode,"true");
        Check(new PageTurnStyleStore(legacy).Load() == new ReadingPreferences(ReadingMode.Unpaginated, PageTurnStyle.ContinuousScroll),
            "The old shared scroll switch migrates to unpaginated text and the continuous effect");
        new PageTurnStyleStore(legacy).Save(default,default);
        Check(new PageTurnStyleStore(legacy).Load() == default, "An explicit saved preference takes precedence over the legacy switch");
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")), locationProvider: () => [],
            pageTurnStyles: preferences, windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")));
        window.Show();
        try
        {
            window.FindControl<Button>("SidebarSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => window.OwnedWindows.Any());
            var dialog = window.OwnedWindows.Single();
            var panel = dialog.GetVisualDescendants().OfType<PreviewSettingsPanel>().Single();
            panel.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PageSettingsTab")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            panel.FindControl<RadioButton>("UnpaginatedChoice")!.IsChecked = true;
            Check(panel.FindControl<RadioButton>("UnpaginatedChoice")!.IsChecked == true
                && panel.FindControl<RadioButton>("PaginatedChoice")!.IsChecked == false
                && panel.FindControl<RadioButton>("ScrollTurnChoice") is { IsEffectivelyEnabled: false, IsChecked: true }
                && panel.FindControl<RadioButton>("PaperTurnChoice") is { IsEffectivelyEnabled: false, IsChecked: false },
                "Unpaginated reading shows its forced scroll effect without replacing the paginated preference");
            dialog.Close();
            WaitUntil(() => new PageTurnStyleStore(preferencePath).Load() == new ReadingPreferences(ReadingMode.Unpaginated));

            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [source])!);
            var view = window.FindControl<TextReaderView>("TextView")!;
            Pump(view.WaitForLayoutAsync());
            WaitUntil(() => view.Surface.RetainedCharacters > 0 && !view.Surface.IsLoading);
            Check(view.Continuous && !view.TurnAnimationEnabled && !view.Wide && view.Surface.TotalPages is null && !window.FindControl<TextBox>("PageJumpInput")!.IsVisible,
                "TXT is a single-width stream with no page counting or page jump");
            var initial = view.Surface.Position;
            var wheel = new PointerWheelEventArgs(view.Surface, new Avalonia.Input.Pointer(109, PointerType.Mouse, true),
                window, new Point(100, 100), 0, new PointerPointProperties(Avalonia.Input.RawInputModifiers.None, PointerUpdateKind.Other),
                KeyModifiers.None, new Vector(0, -2));
            view.Surface.RaiseEvent(wheel);
            Check(wheel.Handled && view.Surface.Position > initial && !view.GetVisualDescendants().OfType<PageTurnOverlay>().Single().IsVisible,
                "A wheel input scrolls the text without a page animation");
            for (var i = 0; i < 25; i++)
            {
                view.Scroll(view.Surface.Bounds.Height * .85);
                WaitUntil(() => !view.Surface.IsLoading);
            }
            var afterWindows = view.Surface.Position;
            Check(afterWindows > initial + 16000 && view.Surface.RetainedCharacters <= 8192,
                "TXT crosses source windows while retaining a bounded amount of text");
            for (var i = 0; i < 8; i++)
            {
                view.Scroll(-view.Surface.Bounds.Height * .85);
                WaitUntil(() => !view.Surface.IsLoading);
            }
            Check(view.Surface.Position < afterWindows, "Backward scrolling works across bounded source windows");
            Pump(view.JumpToSourceAsync(afterWindows));
            Check(view.Surface.Position <= afterWindows && afterWindows - view.Surface.Position < 400,
                "A stored source byte position restores the corresponding text");
            Pump(view.JumpAsync(100));
            Check(view.Percent == 100 && !view.Surface.CanTurnNext, "End locates the final visible lines");
            Pump(view.JumpAsync(0));
            Check(view.Surface.Position == initial, "Home returns to the start of the stream");
            var apply = typeof(MainWindow).GetMethod("ApplyReadingPreferencesAsync",flags)!;
            Pump((Task)apply.Invoke(window,[new ReadingPreferences(ReadingMode.Paginated,PageTurnStyle.ContinuousScroll)])!);
            WaitUntil(() => view.Surface.TotalPages is > 2 && !view.Surface.IsLoading);
            Check(!view.Continuous && view.Scrolls && !view.TurnAnimationEnabled &&
                window.FindControl<TextBox>("PageJumpInput")!.IsVisible, "Paginated scrolling keeps TXT page numbering");
            var first = view.Surface.PageRanges;
            var scroll = typeof(TextReadingSurface).GetMethod("ScrollPagedAsync", flags)!;
            void Scroll(double distance) => Pump((Task)scroll.Invoke(view.Surface, [distance])!);
            Scroll(view.Surface.LeftPaper.Height / 2);
            Check(view.Surface.PageRanges == first, "A partial wheel scroll keeps the current TXT page");
            Scroll(view.Surface.LeftPaper.Height / 2 + 8);
            WaitUntil(() => view.Surface.CurrentPage == 2);
            Check(view.Surface.PageRanges?.LeftStart == first?.LeftEnd, "Scrolling advances to the existing next TXT page");
            Pump(view.TurnAsync(-1));
            Check(view.Surface.CurrentPage == 1, "Previous navigates to the head of the preceding sheet");
            view.SetWide(true);
            Pump(view.WaitForLayoutAsync());
            WaitUntil(() => view.Surface.TotalPages is > 4 && !view.Surface.IsLoading);
            Check(view.Surface.DoublePage && view.Surface.LastVisiblePage == 2, "The TXT strip uses the existing two-page spread");
            var following = (System.Collections.ICollection)typeof(TextReadingSurface).GetField("followingScrollSpreads",flags)!.GetValue(view.Surface)!;
            var preceding = typeof(TextReadingSurface).GetField("precedingScrollSpread",flags)!;
            Pump((Task)typeof(TextReadingSurface).GetField("scrollWork",flags)!.GetValue(view.Surface)!);
            Check(following.Count==1 && preceding.GetValue(view.Surface) is null,
                "The opening TXT pair preloads only the next pair of typeset pages");
            Pump(view.JumpToPageAsync(5));
            Pump((Task)typeof(TextReadingSurface).GetField("scrollWork",flags)!.GetValue(view.Surface)!);
            Check(following.Count==1 && preceding.GetValue(view.Surface) is not null,
                "The middle TXT spread retains one typeset pair on each side");
            Check(view.Surface.CurrentPage == 5 && view.Surface.LastVisiblePage == 6,
                "Jumping to a TXT page positions its row and preserves both page numbers");
            var index = typeof(TextReadingSurface).GetField("pageIndex",flags)!;
            var pageIndex = index.GetValue(view.Surface);
            window.FindControl<Button>("SidebarSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => window.OwnedWindows.Any());
            var liveDialog = window.OwnedWindows.Single();
            var livePanel = liveDialog.GetVisualDescendants().OfType<PreviewSettingsPanel>().Single();
            livePanel.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PageSettingsTab")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            livePanel.FindControl<RadioButton>("UnpaginatedChoice")!.IsChecked = true;
            WaitUntil(() => view.Continuous && !view.Surface.IsLoading);
            Check(liveDialog.IsVisible && !window.FindControl<TextBox>("PageJumpInput")!.IsVisible &&
                window.FindControl<TextBlock>("PageNumberText")!.Text!.Contains("进度"),
                "TXT switches to continuous text and progress while settings remain open");
            livePanel.FindControl<RadioButton>("PaginatedChoice")!.IsChecked = true;
            WaitUntil(() => !view.Continuous && view.Surface.TotalPages is > 0 && !view.Surface.IsLoading);
            Check(liveDialog.IsVisible && ReferenceEquals(pageIndex,index.GetValue(view.Surface)) &&
                window.FindControl<TextBlock>("PageNumberText")!.Text!.Contains("页码"),
                "Returning to paginated TXT immediately restores the retained page index and footer");
            livePanel.FindControl<RadioButton>("VerticalWritingChoice")!.IsChecked = true;
            Check(livePanel.FindControl<RadioButton>("HorizontalTurnChoice") is { IsChecked: true }
                && livePanel.FindControl<RadioButton>("ScrollTurnChoice") is { IsEffectivelyEnabled: false }
                && livePanel.FindControl<RadioButton>("LeftTurnChoice") is { IsEffectivelyEnabled: false, IsChecked: true },
                "Vertical TXT resolves a saved vertical scroll preference to horizontal scroll moving left");
            livePanel.FindControl<RadioButton>("HorizontalWritingChoice")!.IsChecked = true;
            Check(livePanel.FindControl<RadioButton>("ScrollTurnChoice") is { IsEffectivelyEnabled: true, IsChecked: true },
                "Horizontal TXT restores the user's previous scroll preference");
            livePanel.FindControl<RadioButton>("HorizontalTurnChoice")!.IsChecked = true;
            livePanel.FindControl<RadioButton>("LeftTurnChoice")!.IsChecked = true;
            livePanel.FindControl<RadioButton>("RightTurnChoice")!.IsChecked = true;
            WaitUntil(() => new PageTurnStyleStore(preferencePath).Load() ==
                new ReadingPreferences(Style: PageTurnStyle.HorizontalScroll, HorizontalLeft: false));
            liveDialog.Close();
            WaitUntil(() => !window.OwnedWindows.Any());
            Pump(view.WaitForLayoutAsync());
            var horizontalStart = view.Surface.Position;
            Check(view.Scrolls && !view.Direction.SpineRight && view.Surface.CurrentPage == 5
                && ReferenceEquals(pageIndex, index.GetValue(view.Surface)),
                "Live horizontal TXT settings persist and use the existing page index");
            var width = view.Surface.RightPaper.Right;
            Scroll(width / 2);
            Check(view.Surface.Position == horizontalStart, "Partial horizontal TXT scrolling preserves the spread");
            Scroll(width / 2 + 8);
            Check(view.Surface.Position > horizontalStart, "Horizontal TXT scrolling advances by the width of a spread");
            view.SetVertical(true);
            Pump(view.WaitForLayoutAsync());
            Pump(view.JumpAsync(0));
            var top = view.Surface.Position;
            Pump(view.TurnPhysicalAsync(1));
            Check(view.Direction is { SpineRight: true, IsLocked: true } && view.Surface.Position == top
                && view.Surface.FirstPaper == view.Surface.RightPaper, "Vertical TXT forces leftward reading and keeps the earlier page on the right");
            Pump(view.TurnPhysicalAsync(-1));
            Check(view.Surface.Position > top, "Left Arrow advances vertical TXT even with a rightward preference");
            var beforeDirect = view.Surface.Position;
            Pump((Task)apply.Invoke(window,[new ReadingPreferences(Style: PageTurnStyle.Direct)])!);
            WaitUntil(() => !view.Scrolls && view.Surface.TotalPages is > 0);
            Check(window.FindControl<TextBox>("PageJumpInput")!.IsVisible && view.Surface.Position == beforeDirect,
                "Switching to direct TXT keeps page navigation and the reading position");
            view.SetVertical(false);
            Pump(view.WaitForLayoutAsync());
            window.FindControl<Button>("SidebarSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var directionDialog = window.OwnedWindows.Single();
            var directionPanel = directionDialog.GetVisualDescendants().OfType<PreviewSettingsPanel>().Single();
            directionPanel.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PageSettingsTab")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            directionPanel.FindControl<RadioButton>("LeftTurnChoice")!.IsChecked = true;
            directionDialog.Close();
            WaitUntil(() => view.Direction.SpineRight && view.Interaction.CanNavigate);
            Pump(view.JumpAsync(0));
            var firstPage = view.Surface.Position;
            Pump(view.TurnPhysicalAsync(-1));
            Check(view.Surface.Position > firstPage && !view.TurnAnimationEnabled,
                "The settings direction advances horizontal TXT with Left Arrow even in direct switching mode");
        }
        finally { window.Close(); }
        Check(ResourceBudget.Shared.Snapshot().GetValueOrDefault("text-scroll-layout") == 0, "Closing TXT releases its scroll layout");
    }
}
