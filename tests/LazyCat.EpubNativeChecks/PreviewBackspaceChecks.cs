using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

public partial class DesktopChecks
{
    private static async Task PreviewBackspaceChecks(MainWindow window, Func<NativeWebView> web)
    {
        var windows = OperatingSystem.IsWindows();
        if (!windows && !OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var path = Program.SamplePath ?? (windows ? throw new ArgumentException("--sample") : CreateBook());
        var folder = Path.GetDirectoryName(path)!;
        var parent = Directory.GetParent(folder)!.FullName;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var directory = typeof(MainWindow).GetField("currentDirectory", flags)!;
        var imageViewer = window.FindControl<ScrollViewer>("ImageViewer")!;
        var grid = window.FindControl<FileGrid>("FileList")!;
        var search = window.FindControl<TextBox>("SearchInput")!;
        var restoreSearchFocus = false;
        imageViewer.PropertyChanged += (_, e) =>
        {
            // Exercise a toolbar focus restoration during reader teardown,
            // before the file list becomes visible.
            if (restoreSearchFocus && e.Property == Visual.IsVisibleProperty && !imageViewer.IsVisible)
            {
                restoreSearchFocus = false;
                if (!search.Focus()) throw new InvalidOperationException("Could not restore the toolbar focus during the test.");
            }
        };
        var winHandle = IntPtr.Zero;
        string? DirectoryPath() => (directory.GetValue(window) as ContentLocation)?.FilePath;
        string Focus() => window.FocusManager?.GetFocusedElement() is Control focus ? $"{focus.GetType().Name}/{focus.Name}" : "(none)";
        async Task Wait(Func<bool> predicate, string step, int timeout = 12000)
        {
            var watch = Stopwatch.StartNew();
            while (!predicate() && watch.ElapsedMilliseconds < timeout) await Task.Delay(10);
            if (!predicate()) throw new TimeoutException($"{step}; folder={DirectoryPath()}, focus={Focus()}, selected={grid.SelectedEntry?.Name}");
        }
        async Task BackspaceAsync(bool fromWeb = false)
        {
            if (!windows)
            {
                if (fromWeb)
                    await web().InvokeReadingScript("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'Backspace',bubbles:true,cancelable:true}));true");
                else if (window.FocusManager?.GetFocusedElement() is InputElement focused)
                    focused.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back });
                else throw new InvalidOperationException("The Mac keyboard test requires a focused control.");
                return;
            }
            if (PrepareForeground() == winHandle)
            {
                PrepareKey(0x08, 0, 0, IntPtr.Zero);
                PrepareKey(0x08, 0, 2, IntPtr.Zero);
            }
            else if (fromWeb)
                await web().InvokeReadingScript("document.body.dispatchEvent(new KeyboardEvent('keydown',{key:'Backspace',bubbles:true,cancelable:true}));true");
            else if (!PostPreviewKey(winHandle, 0x0100, (IntPtr)0x08, (IntPtr)1)
                || !PostPreviewKey(winHandle, 0x0101, (IntPtr)0x08, (IntPtr)unchecked((int)0xc0000001)))
                throw new InvalidOperationException("Could not post Backspace to the test window.");
        }
        window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Back)
                Console.WriteLine($"PREVIEW_BACK routed handled={e.Handled} source={(e.Source as Control)?.Name} focus={Focus()}");
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.Topmost = true;
        foreach (var (fromList, restoreFocus) in new[] { (true, false), (false, false), (false, true) })
        {
            if (fromList)
            {
                await (Task)typeof(MainWindow).GetMethod("OpenDirectory", flags, null, [typeof(string), typeof(string)], null)!
                    .Invoke(window, [folder, null])!;
                var entries = (IEnumerable<FileEntry>)typeof(MainWindow).GetField("currentEntries", flags)!.GetValue(window)!;
                grid.Select(entries.Single(entry => FileOrdering.PathComparer.Equals(entry.Location.FilePath, path)));
                await (Task)typeof(MainWindow).GetMethod("OpenSelectedEntry", flags)!.Invoke(window, null)!;
            }
            else await (Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, [path])!;
            await Wait(() => imageViewer.IsVisible && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible,
                "show preview");
            window.Activate();
            winHandle = window.TryGetPlatformHandle()!.Handle;
            if (windows)
            {
                if (PrepareForeground() != winHandle) SetPreviewActiveWindow(winHandle);
                await Wait(() => PrepareForeground() == winHandle || GetPreviewActiveWindow() == winHandle, "activate the test window");
            }
            var nativeBook = window.FindControl<EpubReaderView>("EpubView")!.IsVisible;
            if (nativeBook)
            {
                Program.Check(ReadingWebViewEnvironment.FocusReading(web()), "The native document accepts focus");
                if (!windows && web().TryGetPlatformHandle() is IAppleWKWebViewPlatformHandle handle)
                {
                    var nativeWindow = FocusNative.Send(handle.WKWebView, FocusNative.Sel("window"));
                    FocusNative.Arg(nativeWindow, FocusNative.Sel("makeFirstResponder:"), handle.WKWebView);
                    for (var i = 0; i < 100 && await web().InvokeReadingScript("document.hasFocus()") != "true"; i++)
                        await Task.Delay(20);
                    Program.Check(await web().InvokeReadingScript("document.hasFocus()") == "true",
                        "Backspace starts inside the focused WKWebView document");
                }
                if (windows && PrepareForeground() == winHandle)
                    Program.Check(await web().InvokeReadingScript("document.hasFocus()") == "true",
                        "The first Backspace starts inside the focused native document");
            }
            restoreSearchFocus = restoreFocus;
            await BackspaceAsync(fromWeb: nativeBook);
            await Wait(() => grid.IsVisible && !imageViewer.IsVisible && grid.SelectedEntry?.Location.Matches(ContentLocation.Local(path)) == true,
                "first Backspace returns to the selected file");
            Program.Check(FileOrdering.PathComparer.Equals(DirectoryPath(), folder), "First Backspace stays in the file's directory");
            Program.Check(grid.IsKeyboardFocusWithin && (!windows || GetPreviewKeyboardFocus() == winHandle),
                "The file list regains keyboard focus after preview");
            await BackspaceAsync();
            await Wait(() => FileOrdering.PathComparer.Equals(DirectoryPath(), parent) && grid.SelectedEntry?.Location.Matches(ContentLocation.Local(folder)) == true,
                "second Backspace reaches the parent without clicking a sibling");
            var mode = fromList ? "opened from the list" : restoreFocus ? "toolbar focus restored during exit" : "opened directly";
            Program.Check(grid.IsVisible, $"Second Backspace reaches the parent ({mode})");
        }
        window.Topmost = false;

        static string CreateBook()
        {
            var original = Program.Fixture("preview-backspace");
            var folder = Directory.CreateDirectory(Path.Combine(Program.Root, "return-test")).FullName;
            var copy = Path.Combine(folder, Path.GetFileName(original));
            File.Copy(original, copy);
            return copy;
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetFocus")]
    private static extern IntPtr GetPreviewKeyboardFocus();
    [DllImport("user32.dll", EntryPoint = "GetActiveWindow")]
    private static extern IntPtr GetPreviewActiveWindow();
    [DllImport("user32.dll", EntryPoint = "SetActiveWindow")]
    private static extern IntPtr SetPreviewActiveWindow(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostPreviewKey(IntPtr window, uint message, IntPtr key, IntPtr flags);
}
