using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

internal static partial class Program
{
    private static void CheckArchiveTurnInputs(string archive)
    {
        var area = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "LazyCat-archive-turns-" + Guid.NewGuid())).FullName;
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(area, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(area, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(area, "playback.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, new object[] { archive })!, 60000);
            var reader = window.FindControl<Grid>("ReaderArea")!;
            var effect = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
            var loading = window.FindControl<Border>("ReadingLoadingIndicator")!;
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
            bool Ready() => !effect.IsVisible && !loading.IsVisible && window.FindControl<TextBlock>("StatusText")!.Text == "阅读中";
            WaitUntil(Ready, 60000); Layout(window); WaitUntil(Ready, 60000);
            var initial = session.Index;
            Check(session.Pages.Count > initial + 8, "The supplied archive contains enough readable pages for the input sequence");
            var intervals = new[] { 80, 80, 320, 80, 500, 80, 80, 80 };
            for (var i = 0; i < intervals.Length; i++)
            {
                if (i % 2 == 0)
                {
                    var pointer = new Avalonia.Input.Pointer(98, PointerType.Mouse, true);
                    var position = reader.TranslatePoint(new Point(30, 30), window)!.Value;
                    reader.RaiseEvent(new PointerPressedEventArgs(reader, pointer, window, position, 0,
                        new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
                    reader.RaiseEvent(new PointerReleasedEventArgs(reader, pointer, window, position, 1,
                        new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
                }
                else reader.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
                Check(session.Index == initial + i + 1 && effect.IsVisible && effect.Progress < 0.02
                    && window.FindControl<TextBlock>("PageNumberText")!.Text == $"页码：{session.Index + 1} / {session.Pages.Count}"
                    && window.FindControl<TextBox>("PageJumpInput")!.Text == (session.Index + 1).ToString(),
                    $"Archive input {i + 1} advances exactly once and immediately updates animation and page number independently of image readiness");
                Pump(Task.Delay(intervals[i]));
            }
            WaitUntil(Ready, 60000);
            var numbers = ((int Index, int Start, int End, int Count))typeof(MainWindow).GetField("displayedPageNumbers", flags)!.GetValue(window)!;
            Check(session.Index == initial + 8 && numbers.Index == session.Index && window.FindControl<Image>("PageImage")!.Source is not null,
                "The supplied archive publishes the final requested page with its matching displayed page number");
            Pump(Task.Delay(1200));
            Check(Ready() && session.Index == initial + 8,
                "Releasing input leaves the archive on the final page without queued turns or automatic advancement");
        }
        finally { window.Close(); }
    }
}
