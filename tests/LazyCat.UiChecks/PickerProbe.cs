using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;

internal sealed class PickerProbeApp : App
{
    public static string FilePath = "";
    public static string Output = "";
    protected override MainWindow CreateMainWindow()
    {
        var window = new PickerProbeWindow(Output) { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Opened += async (_, _) =>
        {
            try
            {
                foreach (var name in new[] { "OpenFileMenu", "OpenFileButton" })
                {
                    typeof(MainWindow).GetMethod("ShowFolderView", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                    var automating = Task.Run(() => CompletePicker(FilePath));
                    var target = window.FindControl<Control>(name)!;
                    target.RaiseEvent(new RoutedEventArgs(target is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));
                    await automating;
                    var until = DateTime.UtcNow.AddSeconds(30);
                    bool Reading() => FileFormats.IsText(FilePath) ? window.FindControl<TextReaderView>("TextView")!.IsVisible
                        : window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible
                            && typeof(MainWindow).GetMethod("CurrentOperationTarget", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null) is FileEntry entry
                            && FileOrdering.PathComparer.Equals(entry.Location.FilePath, FilePath);
                    while ((!Reading() || FileFormats.IsText(FilePath) && window.FindControl<TextReaderView>("TextView")!.Surface.IsLoading)
                        && DateTime.UtcNow < until) await Task.Delay(50);
                    Console.WriteLine(name + " TXT=" + window.FindControl<TextReaderView>("TextView")!.IsVisible + " STATUS=" + window.FindControl<TextBlock>("StatusText")!.Text);
                    if (!Reading()) throw new Exception("Native picker did not enter document reading: " + FilePath);
                    await Task.Delay(1000);
                }
                if (!FileFormats.IsText(FilePath)) { ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).Shutdown(0); return; }
                var reader = window.FindControl<TextReaderView>("TextView")!;
                await reader.JumpAsync(0);
                var content = await reader.Document!.ReadWindowAsync(0, default);
                var query = content.Text.TrimStart()[..6];
                reader.ShowFind();
                reader.FindInput.Text = query;
                await reader.FindAsync(false);
                if (reader.Surface.Highlight is null) throw new Exception("In-page search could not locate text in the document from the native picker");
                Console.WriteLine("PASS in-page search locates source text after native picker open");
                reader.HideFind(); reader.ShowFind();
                await Task.Delay(250);
                if (!reader.FindVisible) throw new Exception("In-page search did not reopen after closing");
                typeof(MainWindow).GetMethod("ShowFolderView", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
                await Task.Delay(250);
                if (reader.FindVisible) throw new Exception("Find stayed open after leaving TXT");
                Console.WriteLine("PASS in-page search closes on folder navigation and can reopen");
                ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).Shutdown(0);
            }
            catch (Exception error) { Console.Error.WriteLine(error); ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).Shutdown(1); }
        };
        return window;
    }
    private sealed class PickerProbeWindow(string output) : MainWindow(new RecentFilesStore(Path.Combine(output, "recent.json")),
        sortSettings: new SortSettingsStore(Path.Combine(output, "sort.json")), thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(output, "thumb.json")),
        themeSettings: new ThemeSettingsStore(Path.Combine(output, "theme.json")), playbackSettings: new PlaybackSettingsStore(Path.Combine(output, "play.json")),
        windowSettings: new WindowSettingsStore(Path.Combine(output, "window.json")))
    {
        protected override async Task<IReadOnlyList<IStorageFile>> ChooseFilesAsync(FilePickerOpenOptions options)
        {
            Console.WriteLine("ENTER PICKER");
            var files = await base.ChooseFilesAsync(options);
            foreach (var file in files) Console.WriteLine("PICKED uri=" + file.Path + " local=" + file.TryGetLocalPath());
            return files;
        }
    }
    private static void CompletePicker(string path)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until)
        {
            IntPtr dialog = default;
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out var pid);
                var name = new StringBuilder(128); GetClassName(window, name, name.Capacity);
                if (pid == Environment.ProcessId && name.ToString() == "#32770") dialog = window;
                return true;
            }, default);
            if (dialog != default)
            {
                IntPtr edit = default;
                EnumChildWindows(dialog, (child, _) =>
                {
                    var name = new StringBuilder(128); GetClassName(child, name, name.Capacity);
                    if (name.ToString() == "Edit" && GetDlgCtrlID(child) == 1148) edit = child;
                    return true;
                }, default);
                if (edit != default)
                {
                    Thread.Sleep(500); SendMessageText(edit, 0x000c, default, path);
                    PostMessage(dialog, 0x111, new IntPtr(1), GetDlgItem(dialog, 1)); return;
                }
            }
            Thread.Sleep(50);
        }
        throw new TimeoutException("Native picker automation did not find its filename control");
    }
    private delegate bool EnumCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr window, EnumCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr window, int id);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageText(IntPtr window, uint message, IntPtr parameter, string text);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr parameter, IntPtr data);
}
