using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

internal static partial class Program
{
    private static async Task CheckMediaTurnCycles(MainWindow window, string fixture)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Field(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        object? Call(string name, params object?[] args) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args);
        MacMediaPreviewHost? Host() => (MacMediaPreviewHost?)Field("mediaPreview");
        var reading = (ReadingSession)Field("reading")!;
        var effect = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
        var grid = window.FindControl<FileGrid>("FileList")!;
        await (Task)Call("ReturnFromReading")!;
        var folder = Directory.CreateDirectory(Path.Combine(fixture, "turn-cycle")).FullName;
        foreach (var name in new[] { "01.bmp", "04.bmp" }) File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(folder, name));
        foreach (var name in new[] { "02.mov", "03.mov" }) File.Copy(Path.Combine(fixture, "media", "02.mov"), Path.Combine(folder, name));
        var open = typeof(MainWindow).GetMethod("OpenDirectory", flags, null, [typeof(string), typeof(string)], null)!;
        await (Task)open.Invoke(window, [folder, null])!;
        var entries = (List<FileEntry>)Field("currentEntries")!;
        grid.Select(entries.Single(e => e.Name == "02.mov")); await (Task)Call("OpenSelectedEntry")!;
        await WaitVideo(() => Host()?.IsCreated == true);
        var nativeWindow = window.TryGetPlatformHandle()!.Handle;
        var log = new List<string>();
        for (var route = 0; route < 6; route++)
        {
            var direction = route is 0 or 1 or 5 ? 1 : -1;
            await Task.Delay(150);
            var before = reading.Index;
            var from = reading.Current!.Name;
            var starts = 0; var resets = 0; var players = 0;
            void Changed(object? _, AvaloniaPropertyChangedEventArgs e)
            {
                if (e.Property == Visual.IsVisibleProperty && effect.IsVisible) starts++;
            }
            effect.PropertyChanged += Changed;
            var clock = Stopwatch.StartNew();
            var previousProgress = 0d; var previousVisible = false;
            MacMediaPreviewHost? previousHost = Host();
            try
            {
                if (Host() is { } host) await MediaMouse.Click(host, nativeWindow, direction < 0);
                else Call("MovePhysical", direction);
                for (var frame = 0; clock.ElapsedMilliseconds < 900; frame++)
                {
                    var currentHost = Host();
                    if (currentHost is not null && !ReferenceEquals(previousHost, currentHost)) players++;
                    previousHost = currentHost;
                    if (effect.IsVisible && previousVisible && effect.Progress + .001 < previousProgress) resets++;
                    log.Add($"{route},{clock.ElapsedMilliseconds},{from},{reading.Current?.Name},{Field("pageRequest")},{starts},{effect.IsVisible},{effect.Progress:F3},{effect.ContentReady},{effect.CurrentLeft.Image is not null},{Host() is not null}");
                    if (effect.IsVisible && Environment.GetEnvironmentVariable("LAZYCAT_MEDIA_TURN_FRAMES") is not null)
                    {
                        using var pixels = new RenderTargetBitmap(new PixelSize((int)effect.Bounds.Width, (int)effect.Bounds.Height));
                        pixels.Render(effect); pixels.Save(Path.Combine(folder, $"turn-{route}-{frame:D2}.png"));
                    }
                    previousVisible = effect.IsVisible; previousProgress = effect.Progress;
                    await Task.Delay(24);
                }
                Console.WriteLine($"TURN CYCLE {from}->{reading.Current?.Name}: starts={starts} resets={resets} players={players} moves={reading.Index-before}");
                var mediaOnly = FileFormats.IsMedia(from) && FileFormats.IsMedia(reading.Current!.Name);
                Check(starts == (mediaOnly ? 0 : 1) && resets == 0 && reading.Index == before + direction,
                    $"One input advances exactly once with {(mediaOnly ? "no blank paper turn" : "one uninterrupted image turn")}: {from} to {reading.Current?.Name}");
                Check(players == (FileFormats.IsVideo(reading.Current!.Name) ? 1 : 0), "Only the target media player attaches during this navigation");
            }
            finally { effect.PropertyChanged -= Changed; }
        }
        var rapidStarts = 0;
        void RapidChanged(object? _, AvaloniaPropertyChangedEventArgs e)
        { if (e.Property == Visual.IsVisibleProperty && effect.IsVisible) rapidStarts++; }
        effect.PropertyChanged += RapidChanged;
        try
        {
            // All three accepted moves stay within media. Later input can arrive
            // while the previous player is gone and its replacement is pending.
            Call("HandleMediaKey", Avalonia.Input.Key.Right);
            Call("HandleMediaKey", Avalonia.Input.Key.Left);
            Call("HandleMediaKey", Avalonia.Input.Key.Right);
            await WaitVideo(() => reading.Current?.Name == "03.mov" && Host()?.IsCreated == true);
            await Task.Delay(400);
            Check(rapidStarts == 0 && reading.Current?.Name == "03.mov" && !effect.IsVisible,
                "Rapid video-only navigation retains all moves without queued or late paper animations");
        }
        finally { effect.PropertyChanged -= RapidChanged; }
        File.WriteAllLines(Path.Combine(folder, "timeline.csv"), new[] { "route,ms,from,to,request,starts,visible,progress,ready,outgoingImage,media" }.Concat(log));
    }
}
