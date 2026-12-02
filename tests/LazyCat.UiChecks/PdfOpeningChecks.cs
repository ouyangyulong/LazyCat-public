using System.Diagnostics;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private sealed class DeferredDocumentDirectory : IContentSource
    {
        private readonly LocalContentSource local = new();
        public int Listings;
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CanHandle(ContentLocation location) => location.IsLocal;
        public async Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false)
        {
            if (directoriesOnly) return [];
            Listings++;
            await Release.Task.WaitAsync(token);
            return await local.ListAsync(location, token);
        }
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token) => local.OpenReadAsync(location, token);
        public ContentLocation? GetParent(ContentLocation location) => local.GetParent(location);
    }

    private static void CheckPdfOpening(string fixture)
    {
        var path = Path.Combine(fixture, "direct.pdf");
        var objects = new[] { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 500] /Resources <<>> >>" };
        var pdf = new StringBuilder("%PDF-1.7\n"); var offsets = new List<int> { 0 };
        for (var i = 0; i < objects.Length; i++) { offsets.Add(pdf.Length); pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        var xref = pdf.Length; pdf.Append($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(path, pdf.ToString(), Encoding.ASCII);
        File.WriteAllText(Path.Combine(fixture, "sibling.txt"), "directory context");
        var source = new DeferredDocumentDirectory();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent.json")),
            contentSources: new ContentSources(source), locationProvider: () => [],
            sortSettings: new SortSettingsStore(Path.Combine(fixture, "sort.json")), thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(fixture, "thumb.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(fixture, "theme.json")), playbackSettings: new PlaybackSettingsStore(Path.Combine(fixture, "play.json")),
            windowSettings: new WindowSettingsStore(Path.Combine(fixture, "window.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        object? Field(string name) => typeof(MainWindow).GetField(name, flags)!.GetValue(window);
        Task Call(string name, params object[] args) => (Task)typeof(MainWindow).GetMethod(name, flags)!.Invoke(window, args)!;
        void Loaded() => WaitUntil(() => Field("displayedPageNumbers") is not null && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible, 30000);
        try
        {
            window.Show(); Layout(window, 1100, 800);
            var watch = Stopwatch.StartNew();
            var opening = Call("OpenFilePath", path);
            Check(!window.FindControl<FileGrid>("FileList")!.IsVisible && source.Listings == 0,
                "The shared menu/toolbar document entry shows loading without exposing or listing its folder");
            Pump(opening, 30000); Loaded();
            Check(source.Listings == 0 && Field("officeOriginal") is ContentLocation target && target.FilePath == path,
                "PDF reaches reading while its containing directory is still blocked");
            Console.WriteLine($"DIRECT first pixels {watch.Elapsed.TotalMilliseconds:F1} ms (directory deliberately unavailable)");
            var grid = window.FindControl<FileGrid>("FileList")!;
            var backspace = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back };
            window.RaiseEvent(backspace);
            WaitUntil(() => source.Listings == 1);
            Check(backspace.Handled && !grid.IsVisible, "Backspace schedules the PDF's first directory discovery without exposing an incomplete list");
            source.Release.SetResult(); WaitUntil(() => grid.IsVisible && grid.SelectedEntry?.Location.FilePath == path, 30000);
            Check(Field("currentDirectory") is ContentLocation folder && folder.Matches(ContentLocation.Local(fixture))
                && ((IEnumerable<FileEntry>)Field("currentEntries")!).Any(entry => entry.Name == "sibling.txt"),
                "Backspace returns to the PDF's own directory and exposes its siblings");
            var entries = Field("currentEntries");
            Pump(Call("OpenFilePath", path), 30000); Loaded();
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            WaitUntil(() => grid.IsVisible && grid.SelectedEntry?.Location.FilePath == path, 30000);
            Check(source.Listings == 1 && ReferenceEquals(entries, Field("currentEntries")),
                "Opening and returning within an already loaded directory reuses its list without an automatic refresh");
            var other = Path.Combine(Directory.CreateDirectory(Path.Combine(fixture, "other")).FullName, "other.pdf");
            File.Copy(path, other, true);
            var abandoned = Call("OpenFilePath", path);
            var latest = Call("OpenFilePath", other);
            Pump(Task.WhenAll(abandoned, latest), 30000); Loaded();
            Check(Field("officeOriginal") is ContentLocation current && current.FilePath == other && source.Listings == 1,
                "A later direct document request cancels earlier work without a stale folder or document commit");
        }
        finally { source.Release.TrySetResult(); window.Close(); }
        CheckPdfPasswordSession(fixture);
    }

    private static void CheckPdfPasswordSession(string fixture)
    {
        var path = Path.Combine(fixture, "session-password.pdf"); File.WriteAllBytes(path, PdfPasswordFixture());
        var type = typeof(OfficeDocumentPages).GetNestedType("PdfOpening", BindingFlags.NonPublic)!;
        using var opening = (IDisposable)Activator.CreateInstance(type, [path, false])!;
        var worker = type.GetField("worker", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(opening)!;
        int? Id() => (int?)worker.GetType().GetProperty("ProcessId", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(worker);
        Task<OfficeDocumentPages> Open(string? password, CancellationToken token = default) =>
            (Task<OfficeDocumentPages>)type.GetMethod("OpenAsync")!.Invoke(opening, [password, token])!;
        var first = Open(null);
        try { Pump(first, 30000); throw new Exception("Password required"); }
        catch (PdfPasswordException) { }
        var pid = Id();
        foreach (var password in new[] { "wrong", "still-wrong" })
        {
            var wrong = Open(password);
            try { Pump(wrong, 30000); throw new Exception("Wrong password accepted"); }
            catch (PdfPasswordException) { }
            Check(pid is not null && Id() == pid, "Wrong passwords reuse the same isolated PDF session without process startup");
        }
        var watch = Stopwatch.StartNew(); var valid = Open(PdfFixturePassword); Pump(valid, 30000);
        using (var pages = valid.Result)
        {
            Check(Id() == pid && pages.Sizes.Count == 1, "Correct password transfers the original worker to the readable document");
            Console.WriteLine($"PASSWORD successful retry {watch.Elapsed.TotalMilliseconds:F1} ms");
            var rendering = pages.RenderAsync(0, new(400, 600), default); Pump(rendering, 30000);
            using (rendering.Result) Check(true, "Password-session reuse still renders the decrypted page");
        }
        var waiting = (IDisposable)Activator.CreateInstance(type, [path, false])!;
        try
        {
            var task = (Task<OfficeDocumentPages>)type.GetMethod("OpenAsync")!.Invoke(waiting, [null, CancellationToken.None])!;
            try { Pump(task, 30000); throw new Exception("Password required"); } catch (PdfPasswordException) { }
            var pendingWorker = type.GetField("worker", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(waiting)!;
            var pendingId = (int)pendingWorker.GetType().GetProperty("ProcessId", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pendingWorker)!;
            waiting.Dispose();
            Pump(((IAsyncDisposable)waiting).DisposeAsync().AsTask(), 10000);
            var exited = false;
            try { using var process = Process.GetProcessById(pendingId); exited = process.HasExited; }
            catch (ArgumentException) { exited = true; }
            Check(exited,
                "Canceling a password prompt releases its locked PDF worker instead of retaining a credential session");
        }
        finally { waiting.Dispose(); }
        using var changed = (IDisposable)Activator.CreateInstance(type, [path, false])!;
        var locked = (Task<OfficeDocumentPages>)type.GetMethod("OpenAsync")!.Invoke(changed, [null, CancellationToken.None])!;
        try { Pump(locked, 30000); throw new Exception("Password required"); } catch (PdfPasswordException) { }
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        var changedOpen = (Task<OfficeDocumentPages>)type.GetMethod("OpenAsync")!.Invoke(changed, [PdfFixturePassword, CancellationToken.None])!;
        try { Pump(changedOpen, 30000); throw new Exception("Changed source accepted"); }
        catch (IOException error) when (error.GetType().Name == "ContentSourceChangedException")
        { Check(true, "Password retries reject a changed source rather than unlocking stale parsed data"); }
    }
}
