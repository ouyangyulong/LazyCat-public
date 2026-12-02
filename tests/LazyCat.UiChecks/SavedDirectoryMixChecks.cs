using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LazyCat;
using LazyCat.Core;

internal static partial class Program
{
    private static void CheckSavedDirectoryMix(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "saved-mix")).FullName;
        var first = Directory.CreateDirectory(Path.Combine(area, "first")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(first, "child")).FullName;
        var store = new SortSettingsStore(Path.Combine(area, "sort.json"));
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        MainWindow Create() => new(new RecentFilesStore(Path.Combine(area, "recent.json")), sortSettings: store,
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(area, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(area, "playback.json")))
            { ShowInTaskbar = false, Opacity = 0 };
        void Open(MainWindow window, string path) => Pump((Task)typeof(MainWindow).GetMethod("OpenDirectory", flags,
            null, new[] { typeof(string), typeof(string) }, null)!.Invoke(window, new object?[] { path, null })!);
        MenuItem Mix(MainWindow window) => window.FindControl<MenuItem>("SortMenu")!.Items.OfType<MenuItem>()
            .Single(item => item.Header as string == "文件夹参与排序");
        void Click(MainWindow window, string label) => window.FindControl<MenuItem>("SortMenu")!.Items.OfType<MenuItem>()
            .Single(item => item.Header as string == label).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var window = Create(); window.Show();
        try
        {
            Open(window, first); Click(window, "文件夹参与排序");
            Check(store.LoadMixDirectories(), "Enabling directory mixing saves the preference to isolated local settings");
            Click(window, "降序"); Open(window, child);
            var options = (ContentSortOptions)typeof(MainWindow).GetField("sortOptions", flags)!.GetValue(window)!;
            Check(Mix(window).IsChecked && options.MixDirectories && !options.Descending && options.Field == ContentSortField.Name,
                "New locations use saved mixing while sort direction and field stay location-specific");
            Open(window, first);
            options = (ContentSortOptions)typeof(MainWindow).GetField("sortOptions", flags)!.GetValue(window)!;
            Check(options.Descending && options.MixDirectories, "Returning restores location sort direction and retains saved directory mixing");
        }
        finally { window.Close(); }
        window = Create(); window.Show();
        try
        {
            Open(window, first);
            var options = (ContentSortOptions)typeof(MainWindow).GetField("sortOptions", flags)!.GetValue(window)!;
            Check(Mix(window).IsChecked && options.MixDirectories && !options.Descending,
                "Reopening restores directory mixing without persisting location sort direction");
            Click(window, "文件夹参与排序");
            Check(!store.LoadMixDirectories(), "Disabling directory mixing saves false as well as true");
        }
        finally { window.Close(); }
        window = Create(); window.Show();
        try { Open(window, child); Check(!Mix(window).IsChecked, "Reopening after disabling mixing retains the unchecked preference"); }
        finally { window.Close(); }
    }
}
