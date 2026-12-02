using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckP2ArchivePriority(string fixture)
    {
        var assembly = typeof(ThumbnailService).Assembly;
        var pixels = assembly.GetType("LazyCat.Services.ImageReadGate")!;
        var archives = assembly.GetType("LazyCat.Services.ArchiveReadGate")!;
        var priorityType = pixels.GetNestedType("Priority", BindingFlags.NonPublic)!;
        object Priority() => Activator.CreateInstance(priorityType, [true])!;
        IDisposable Scope(object priority) => (IDisposable)pixels.GetMethod("PriorityScope")!.Invoke(null, [priority])!;
        Task<IDisposable> Archive(bool foreground) => ((ValueTask<IDisposable>)archives.GetMethod("EnterAsync")!.Invoke(null, [CancellationToken.None, foreground])!).AsTask();
        void Promote(object priority) => priorityType.GetMethod("Promote")!.Invoke(priority, null);
        int SpeculativeCount()
        {
            return ContentWorkScheduler.Shared.Snapshot().Single(s => s.Lane == "archive")
                .Queued.GetValueOrDefault(ContentWorkPriority.Prefetch);
        }
        var picture = SchedulingImage(fixture);
        var path = Path.Combine(fixture, "priority.7z"); File.WriteAllText(path, "synthetic archive identity");
        var source = new BufferedSlowArchive(File.ReadAllBytes(picture)); source.Release.SetResult();
        var decoder = new ImagePageDecoder(new ContentSources(source));
        var firstPriority = Priority();
        Task<Bitmap> speculative;
        using (var held = Archive(false).GetAwaiter().GetResult())
        {
            using (Scope(firstPriority)) speculative = decoder.DecodeAsync(new(path, "first.png"), default);
            WaitUntil(() => SpeculativeCount() == 1);
            var visible = Archive(false); var current = Archive(true);
            held.Dispose(); Pump(current);
            Check(source.Started == 0 && !visible.IsCompleted && !speculative.IsCompleted,
                "A real current archive page bypasses queued speculative preparation");
            current.Result.Dispose(); Pump(visible);
            Check(source.Started == 0, "Visible covers precede unrequested archive prefetch without expanding concurrency");
            visible.Result.Dispose(); Pump(speculative); speculative.Result.Dispose();
        }
        var promotedPriority = Priority();
        var promotedSource = new BufferedSlowArchive(File.ReadAllBytes(picture));
        var promotedDecoder = new ImagePageDecoder(new ContentSources(promotedSource));
        using (var held = Archive(false).GetAwaiter().GetResult())
        {
            using (Scope(promotedPriority)) speculative = promotedDecoder.DecodeAsync(new(path, "promoted.png"), default);
            WaitUntil(() => SpeculativeCount() == 1);
            var visible = Archive(false);
            Promote(promotedPriority); held.Dispose(); WaitUntil(() => promotedSource.Started == 1);
            Check(!visible.IsCompleted && !speculative.IsCompleted, "Promoting an existing page crosses the preparation stage before queued covers");
            promotedSource.Release.SetResult(); Pump(speculative); speculative.Result.Dispose();
            Check(promotedSource.Started == 1, "Promotion reuses one member preparation instead of restarting it");
            Pump(visible); visible.Result.Dispose();
        }
        using (var held = Archive(false).GetAwaiter().GetResult())
        using (var cancellation = new CancellationTokenSource())
        {
            var priority = Priority(); Task<Bitmap> canceled;
            using (Scope(priority)) canceled = decoder.DecodeAsync(new(path, "cancel.png"), cancellation.Token);
            WaitUntil(() => SpeculativeCount() == 1);
            cancellation.Cancel();
            try { Pump(canceled); throw new Exception("Speculative cancellation ignored"); }
            catch (OperationCanceledException) { Check(true, "Canceled preparation removes its queue registration"); }
            Promote(priority); held.Dispose();
            var usable = Archive(true); Pump(usable); usable.Result.Dispose();
            Check(source.Started == 1, "Late promotion cannot resurrect a canceled archive task or leak its permit");
        }
        // Check the same promotion token still works at the next resource stage.
        var enterPixels = pixels.GetMethod("EnterAsync")!;
        var enterReading = pixels.GetMethod("EnterReadingAsync")!;
        using (var held = ((ValueTask<IDisposable>)enterPixels.Invoke(null, [CancellationToken.None])!).AsTask().GetAwaiter().GetResult())
        {
            var priority = Priority(); Task<IDisposable> prefetch;
            using (Scope(priority)) prefetch = ((ValueTask<IDisposable>)enterReading.Invoke(null, [CancellationToken.None])!).AsTask();
            var cover = ((ValueTask<IDisposable>)enterPixels.Invoke(null, [CancellationToken.None])!).AsTask();
            Promote(priority); held.Dispose(); Pump(prefetch);
            Check(!cover.IsCompleted, "Promotion remains effective in the pixel queue after preparation");
            prefetch.Result.Dispose(); Pump(cover); cover.Result.Dispose();
        }
    }

    private static void CheckP2AnimationVersions(string fixture)
    {
        var bytes = Convert.FromBase64String(AnimationFixtures["01.gif"]);
        foreach (var mode in new[] { "local", "buffered" })
        {
            var path = Path.Combine(fixture, mode == "local" ? "version.gif" : "version.7z");
            File.WriteAllBytes(path, bytes);
            var version = File.GetLastWriteTimeUtc(path);
            var archive = new BufferedSlowArchive(bytes); archive.Release.SetResult();
            var sources = mode == "local" ? new ContentSources(new LocalContentSource()) : new ContentSources(archive);
            var location = mode == "local" ? ContentLocation.Local(path) : new ContentLocation(path, "animation.gif");
            var frames = 0; Exception? failure = null;
            using var playback = new AnimatedImagePlayback(sources, location, new(48, 32), frame =>
            {
                frames++; frame.Dispose(); File.SetLastWriteTimeUtc(path, version.AddMinutes(1)); return true;
            }, error => failure = error);
            Pump(playback.Completion, 10000);
            Check(frames == 1 && failure?.GetType().Name == "ContentSourceChangedException",
                mode + ": source replacement stops continuation instead of publishing newer frames under the old identity");
            Check(File.ReadAllBytes(path).SequenceEqual(bytes), mode + ": animation version checks never rewrite source content");
        }
        var beforeStart = Path.Combine(fixture, "before-start.gif"); File.WriteAllBytes(beforeStart, bytes);
        var locationBefore = ContentLocation.Local(beforeStart);
        var versionBefore = ContentDisplayIssues.Capture(locationBefore);
        File.SetLastWriteTimeUtc(beforeStart, versionBefore.Modified.AddMinutes(1));
        var published = 0; Exception? errorBefore = null;
        using var rejected = new AnimatedImagePlayback(new ContentSources(new LocalContentSource()), locationBefore, new(48, 32),
            frame => { published++; frame.Dispose(); return true; }, error => errorBefore = error, expectedSourceVersion: versionBefore);
        Pump(rejected.Completion);
        Check(published == 0 && errorBefore?.GetType().Name == "ContentSourceChangedException",
            "Animation startup uses the displayed first frame's version instead of silently accepting a replacement");
    }

    private static void CheckP2OfficeVersions(string fixture)
    {
        var csv = Path.Combine(fixture, "versions.csv"); File.WriteAllText(csv, "name,value\nBook,123");
        var model = SpreadsheetDocument.Read(csv, default); var time = File.GetLastWriteTimeUtc(csv);
        model.ValidateSource(); Check(model.Sheets.Count == 1, "Spreadsheet sessions retain their parsed source identity");
        File.SetLastWriteTimeUtc(csv, time.AddMinutes(1));
        try { model.ValidateSource(); throw new Exception("Changed spreadsheet accepted"); }
        catch (IOException error) when (error.GetType().Name == "ContentSourceChangedException") { Check(true, "An existing spreadsheet session rejects a changed source"); }
        File.SetLastWriteTimeUtc(csv, time);
        try { model.ValidateSource(); throw new Exception("Changed session silently accepted again"); }
        catch (IOException error) when (error.GetType().Name == "ContentSourceChangedException") { Check(true, "A rejected spreadsheet session requires explicit reopen even if timestamps are restored"); }
        SpreadsheetDocument.Read(csv, default).ValidateSource(); Check(true, "Explicit spreadsheet reopen establishes a new source baseline");

        var path = Path.Combine(fixture, "version.docx");
        ResourcePackage(path, new()
        {
            ["[Content_Types].xml"] = "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Override PartName='/word/document.xml' ContentType='application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml'/></Types>",
            ["word/document.xml"] = "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body><w:p><w:r><w:t>LazyCat version sample</w:t></w:r></w:p></w:body></w:document>"
        });
        var before = SHA256.HashData(File.ReadAllBytes(path));
        var open = OfficeDocumentPages.OpenAsync(path, default); Pump(open, 30000);
        try
        {
            File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(1));
            var render = open.Result.RenderAsync(0, new(300, 500), default);
            try { Pump(render); render.Result.Dispose(); throw new Exception("Stale Office page published"); }
            catch (IOException error) when (error.GetType().Name == "ContentSourceChangedException")
            { Check(true, "Converted Office pages reject a changed source before publishing pixels"); }
        }
        finally { Pump(open.Result.DisposeAsync().AsTask(), 10000); }
        Check(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(before), "Office version checks leave document bytes unchanged");
        var sessionType = typeof(OfficeDocumentPages).Assembly.GetType("LazyCat.Services.PdfWorkerSession")!;
        var connectionType = sessionType.GetNestedType("Connection", BindingFlags.NonPublic)!;
        var requestType = typeof(OfficeDocumentPages).Assembly.GetType("LazyCat.Services.PdfWorkerRequest")!;
        var heldWorkers = new List<object>();
        var queuedSession = Activator.CreateInstance(sessionType, [path, null, false])!;
        using (var cancellation = new CancellationTokenSource())
        {
            try
            {
                for (var i = 0; i < 3; i++) heldWorkers.Add(connectionType.GetMethod("Start")!.Invoke(null, [CancellationToken.None])!);
                var request = Activator.CreateInstance(requestType, ["open", null, null, 0, 0, 0, false, false])!;
                var queuedOpen = (Task)sessionType.GetMethod("SendAsync")!.Invoke(queuedSession, [request, cancellation.Token, false])!;
                WaitUntil(() => (int)connectionType.GetField("waiting", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)! > 0);
                File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddMinutes(1));
                Pump((Task)connectionType.GetMethod("CloseAsync")!.Invoke(heldWorkers[0], null)!, 10000);
                try { Pump(queuedOpen, 30000); throw new Exception("Queued Office open accepted a replacement"); }
                catch (IOException error) when (error.GetType().Name == "ContentSourceChangedException")
                { Check(true, "Office opening retains its original source version across worker admission and conversion"); }
            }
            finally
            {
                cancellation.Cancel();
                Pump(((IAsyncDisposable)queuedSession).DisposeAsync().AsTask(), 10000);
                foreach (var held in heldWorkers) Pump((Task)connectionType.GetMethod("CloseAsync")!.Invoke(held, null)!, 10000);
            }
        }
        var optimization = typeof(MiniSoftware.MiniPdf).Assembly.GetCustomAttribute<DebuggableAttribute>();
        Check(optimization?.IsJITOptimizerDisabled != true, "Release checks actually load an optimized OfficeRenderer assembly");
    }

    private static void CheckP2PropertiesAndSheets(string fixture)
    {
        var surface = new SpreadsheetSurface();
        const BindingFlags cacheFlags = BindingFlags.NonPublic | BindingFlags.Instance;
        var measure = typeof(SpreadsheetSurface).GetMethod("CachedText", cacheFlags)!;
        var cache = (System.Collections.IDictionary)typeof(SpreadsheetSurface).GetField("textCache", cacheFlags)!.GetValue(surface)!;
        var cells = Enumerable.Range(0, 2049).Select(i => new SpreadsheetCell("Cache " + i)).ToArray();
        object MeasureCell(int index) => measure.Invoke(surface, [cells[index], 100d])!;
        var hot = MeasureCell(0);
        for (var i = 1; i < 2048; i++) MeasureCell(i);
        Check(ReferenceEquals(hot, MeasureCell(0)), "Spreadsheet cache reuses and promotes a recently visible measurement");
        MeasureCell(2048);
        Check(cache.Count == 2048 && ReferenceEquals(hot, MeasureCell(0)) && !cache.Contains((cells[1], 0d)),
            "Spreadsheet cache evicts only the oldest measurement at capacity instead of clearing the visible working set");
        surface.SetSheet(null);
        Check(cache.Count == 0, "Closing a spreadsheet releases its measured text cache");
        var a = new ContentItem(ContentLocation.Local(Path.Combine(fixture, "a.txt")), "a.txt", false, null);
        var b = new ContentItem(ContentLocation.Local(Path.Combine(fixture, "b.txt")), "b.txt", false, null);
        var reader = new ControlledProperties(); using var panel = new FilePropertiesPanel(reader);
        using var owner = new TestWindow(panel);
        var old = panel.SelectAsync(a); var current = panel.SelectAsync(b);
        var unrelated = panel.PauseReadAsync([Path.Combine(fixture, "unrelated.txt")]); Pump(unrelated);
        Check(!old.IsCompleted && !current.IsCompleted, "Unrelated native property handlers do not delay another file's operation");
        var relevant = panel.PauseReadAsync([a.Location.FilePath]);
        Check(!relevant.IsCompleted, "An older canceled property handler for the actual target must finish before its file changes");
        reader.Complete(a.Name); Pump(relevant);
        Check(!current.IsCompleted, "Releasing the target does not wait for another selected file's metadata");
        using (var cancellation = new CancellationTokenSource())
        {
            var waiting = panel.PauseReadAsync([b.Location.FilePath], cancellation.Token); cancellation.Cancel();
            try { Pump(waiting); throw new Exception("Property wait cancellation ignored"); }
            catch (OperationCanceledException) { Check(!current.IsCompleted, "Canceling a file-operation wait does not pretend its native handler has released the source"); }
        }
        reader.Complete(b.Name); Pump(Task.WhenAll(old, current));

        var csv = Path.Combine(fixture, "ui-versions.csv"); File.WriteAllText(csv, "A,B\n1,2");
        var model = SpreadsheetDocument.Read(csv, default);
        var view = new SpreadsheetViewer(); using var sheetWindow = new TestWindow(view);
        view.Open(model); Layout(view); string? notice = null; view.Notice += text => notice = text;
        File.SetLastWriteTimeUtc(csv, File.GetLastWriteTimeUtc(csv).AddMinutes(1));
        view.SetZoom(2);
        Check(notice?.Contains("文件内容已改变") == true && view.ZoomFactor == 1 && !view.Surface.IsEnabled,
            "Changed spreadsheet source blocks new zoom/layout and explains the required refresh");
        view.Clear(); view.Open(SpreadsheetDocument.Read(csv, default)); view.SetZoom(2);
        Check(view.Surface.IsEnabled && view.ZoomFactor == 2, "Explicit spreadsheet reopen restores ordinary read-only interaction");
        view.Clear();

        var area = Directory.CreateDirectory(Path.Combine(fixture, "operation-settings")).FullName;
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(area, "sort.json")), thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(area, "theme.json")), playbackSettings: new PlaybackSettingsStore(Path.Combine(area, "play.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(area, "window.json")), locationProvider: () => [])
            { Opacity = 0, ShowInTaskbar = false, Position = new PixelPoint(-20000, -20000) };
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var properties = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
        var controlled = new ControlledProperties(); typeof(FilePropertiesPanel).GetField("reader", flags)!.SetValue(properties, controlled);
        try
        {
            window.Show(); var pending = properties.SelectAsync(a);
            var original = controlled.Requests[a.Name];
            var unrelatedPath = Path.Combine(fixture, "actual-unrelated.txt"); File.WriteAllText(unrelatedPath, "synthetic");
            var movedPath = Path.Combine(fixture, "actual-renamed.txt");
            var fastOperation = (Task<bool>)typeof(MainWindow).GetMethod("RunFileOperationAsync", flags)!.Invoke(window,
                [(Func<CancellationToken, Task<FileChange>>)(_ => { File.Move(unrelatedPath, movedPath); return Task.FromResult(new FileChange(unrelatedPath, movedPath, false)); }), unrelatedPath])!;
            Pump(fastOperation);
            Check(fastOperation.Result && File.Exists(movedPath) && !pending.IsCompleted,
                "A real unrelated rename completes while an older noninterruptible property handler remains alive");
            original.SetResult(new(a, new Dictionary<PropertyField, string>())); Pump(pending);
            // Create a fresh target selection after the operation's normal refresh.
            pending = properties.SelectAsync(a); original = controlled.Requests[a.Name];
            var ran = false;
            Task Action(CancellationToken token) { ran = true; return Task.CompletedTask; }
            var operation = (Task<bool>)typeof(MainWindow).GetMethod("RunFileOperationAsync", flags)!.Invoke(window,
                [(Func<CancellationToken, Task<FileChange>>)(async token => { await Action(token); return new(a.Location.FilePath, null, false); }), a.Location.FilePath])!;
            Check(!operation.IsCompleted && !ran, "A target property lease prevents the file action from starting early");
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Pump(operation);
            Check(!operation.Result && !ran && window.FindControl<TextBlock>("StatusText")!.Text == "已取消文件操作。",
                "Escape cancels the waiting operation before any filesystem action runs");
            original.SetResult(new(a, new Dictionary<PropertyField, string>())); Pump(pending);
            // Resume creates a fresh selection; finish it as well before closing.
            foreach (var completion in controlled.Requests.Values) if (!completion.Task.IsCompleted) completion.TrySetResult(new(a, new Dictionary<PropertyField, string>()));
            typeof(FilePropertiesPanel).GetField("reader", flags)!.SetValue(properties, new FilePropertyReader());
            var animationPath = Path.Combine(fixture, "visible-version.gif"); File.WriteAllBytes(animationPath, Convert.FromBase64String(AnimationFixtures["01.gif"]));
            var opening = (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [animationPath])!; Pump(opening, 30000);
            WaitUntil(() => typeof(MainWindow).GetField("animatedFirstFrame", flags)!.GetValue(window) is not null
                && typeof(MainWindow).GetField("firstImageAnimation", flags)!.GetValue(window) is not null
                && Equals(typeof(MainWindow).GetField("requestedPageSize", flags)!.GetValue(window),
                    typeof(MainWindow).GetMethod("GetPageDecodeSize", flags)!.Invoke(window, null)));
            var displayed = typeof(MainWindow).GetField("animatedFirstFrame", flags)!.GetValue(window);
            File.SetLastWriteTimeUtc(animationPath, File.GetLastWriteTimeUtc(animationPath).AddMinutes(1));
            try { WaitUntil(() => window.FindControl<TextBlock>("StatusText")!.Text?.Contains("文件内容已改变") == true); }
            catch
            {
                var playback = (AnimatedImagePlayback?)typeof(MainWindow).GetField("firstImageAnimation", flags)!.GetValue(window);
                Console.WriteLine($"Animation version probe: status={window.FindControl<TextBlock>("StatusText")!.Text}, completion={playback?.Completion.Status}, stamp={ContentDisplayIssues.Capture(ContentLocation.Local(animationPath))}");
                throw;
            }
            Check(ReferenceEquals(displayed, typeof(MainWindow).GetField("animatedFirstFrame", flags)!.GetValue(window)),
                "Visible animation retains its last accepted frame and reports refresh when the source changes");
        }
        finally { window.Close(); }
    }
}
