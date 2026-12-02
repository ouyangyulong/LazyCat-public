using System.Collections.Specialized;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LazyCat.Services;

// Both menu presentations use the same command handlers and live state.
internal sealed class MacNativeMenuBridge : IDisposable
{
    private readonly Window window;
    private readonly Menu source;
    private readonly Action update;
    private readonly Action menuStateChanged;
    private readonly List<Item> items = new();
    private readonly NativeMenu menu = new();
    private Item? about;
    private NativeMenu? applicationMenu;
    private bool menuOpen;
    private bool applicationMenuOpen;
    private bool disposed;
    public bool IsOpen => menuOpen || applicationMenuOpen || items.Any(item => item.IsOpen) || about?.IsOpen == true;

    public MacNativeMenuBridge(Window window, Menu source, Action update, Action menuStateChanged)
    {
        this.window = window;
        this.source = source;
        this.update = update;
        this.menuStateChanged = menuStateChanged;
        foreach (var entry in source.Items.OfType<MenuItem>())
        {
            var item = new Item(entry, menuStateChanged);
            items.Add(item);
            menu.Add(item.Native);
        }
        menu.NeedsUpdate += NeedsUpdate;
        menu.Opening += MenuOpening;
        menu.Closed += MenuClosed;
        window.PropertyChanged += WindowChanged;
        NativeMenu.SetMenu(window, menu);
        UpdateVisibility();
    }

    private void NeedsUpdate(object? sender, EventArgs e) => update();
    // AppKit menu tracking can suspend dispatcher timers. Notify on both edges
    // so even a menu opened and closed between ticks resets the reading interval.
    private void MenuOpening(object? sender, EventArgs e) { menuOpen = true; menuStateChanged(); }
    private void MenuClosed(object? sender, EventArgs e) { menuOpen = false; menuStateChanged(); }
    private void ApplicationMenuOpening(object? sender, EventArgs e) { applicationMenuOpen = true; menuStateChanged(); }
    private void ApplicationMenuClosed(object? sender, EventArgs e) { applicationMenuOpen = false; menuStateChanged(); }
    private void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == NativeMenu.IsNativeMenuExportedProperty) UpdateVisibility();
    }
    private void UpdateVisibility() => source.IsVisible = !NativeMenu.GetIsNativeMenuExported(window);

    public void InstallApplicationMenu(Application application, MenuItem aboutSource)
    {
        var previousAbout = about?.Native;
        about?.Dispose();
        if (applicationMenu is not null)
        {
            applicationMenu.Opening -= ApplicationMenuOpening;
            applicationMenu.Closed -= ApplicationMenuClosed;
        }
        applicationMenuOpen = false;
        about = new Item(aboutSource, menuStateChanged);
        // Preserve the application menu and the standard Hide/Services/Quit items
        // that Avalonia installs when it creates its native peer.
        applicationMenu = NativeMenu.GetMenu(application);
        if (applicationMenu is null)
        {
            applicationMenu = new NativeMenu();
            NativeMenu.SetMenu(application, applicationMenu);
        }
        applicationMenu.Opening += ApplicationMenuOpening;
        applicationMenu.Closed += ApplicationMenuClosed;
        foreach (var item in applicationMenu.Items.OfType<NativeMenuItem>()
            .Where(item => item == previousAbout || item.Header == "About Avalonia").ToArray()) applicationMenu.Items.Remove(item);
        applicationMenu.Items.Insert(0, about.Native);
        foreach (var item in applicationMenu.Items.OfType<NativeMenuItem>())
        {
            if (item.Header == "Services") item.Header = "服务";
            else if (item.Header?.StartsWith("Hide ", StringComparison.Ordinal) == true && item.Header != "Hide Others") item.Header = "隐藏 " + ProductIdentity.Name;
            else if (item.Header == "Hide Others")
            {
                item.Header = "隐藏其他";
                item.Gesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.H, Avalonia.Input.KeyModifiers.Meta | Avalonia.Input.KeyModifiers.Alt);
            }
            else if (item.Header == "Show All") item.Header = "显示全部";
            else if (item.Header == "Quit") item.Header = "退出 " + ProductIdentity.Name;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        window.PropertyChanged -= WindowChanged;
        menu.NeedsUpdate -= NeedsUpdate;
        menu.Opening -= MenuOpening;
        menu.Closed -= MenuClosed;
        if (applicationMenu is not null)
        {
            applicationMenu.Opening -= ApplicationMenuOpening;
            applicationMenu.Closed -= ApplicationMenuClosed;
        }
        menuOpen = applicationMenuOpen = false;
        // Native peers own these menu identities until their window/application dies.
        // Setting Menu to null creates a replacement model in Avalonia 11's exporter,
        // which aborts the real desktop lifetime during window-close callbacks.
        // Release our subscriptions; let the native lifetime release its menus.
        about?.Dispose();
        foreach (var item in items) item.Dispose();
    }

    private sealed class Item : IDisposable
    {
        private readonly MenuItem source;
        private readonly Action menuStateChanged;
        private readonly List<Item> children = new();
        private NativeMenu? submenu;
        private bool menuOpen;
        public NativeMenuItem Native { get; } = new();
        public bool IsOpen => menuOpen || children.Any(child => child.IsOpen);
        public Item(MenuItem source, Action menuStateChanged)
        {
            this.source = source;
            this.menuStateChanged = menuStateChanged;
            Sync();
            RebuildChildren();
            source.PropertyChanged += SourceChanged;
            source.Items.CollectionChanged += ChildrenChanged;
            Native.Click += Clicked;
        }
        private void Clicked(object? sender, EventArgs e)
        {
            if (!source.IsEnabled || !source.IsVisible) return;
            source.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Sync();
        }
        private void SourceChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == MenuItem.HeaderProperty || e.Property == MenuItem.IsEnabledProperty
                || e.Property == MenuItem.IsCheckedProperty || e.Property == MenuItem.ToggleTypeProperty
                || e.Property == MenuItem.InputGestureProperty || e.Property == MenuItem.IsVisibleProperty) Sync();
        }
        private void Sync()
        {
            // Text headers are display content (including literal filenames), not access-key markup.
            Native.Header = source.Header is TextBlock text ? text.Text ?? ""
                : Regex.Replace(source.Header?.ToString() ?? "", @"\(_[^)]\)", "");
            Native.IsEnabled = source.IsEnabled;
            Native.IsVisible = source.IsVisible;
            Native.Gesture = source.InputGesture;
            Native.ToggleType = (NativeMenuItemToggleType)source.ToggleType;
            Native.IsChecked = source.IsChecked;
        }
        private void ChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildChildren();
        private void MenuOpening(object? sender, EventArgs e) { menuOpen = true; menuStateChanged(); }
        private void MenuClosed(object? sender, EventArgs e) { menuOpen = false; menuStateChanged(); }
        private void RebuildChildren()
        {
            foreach (var child in children) child.Dispose();
            children.Clear();
            if (submenu is null && source.Items.Count == 0) return;
            if (submenu is null)
            {
                submenu = new NativeMenu();
                submenu.Opening += MenuOpening;
                submenu.Closed += MenuClosed;
            }
            submenu.Items.Clear();
            foreach (var entry in source.Items)
            {
                if (entry is Separator) submenu.Add(new NativeMenuItemSeparator());
                else if (entry is MenuItem child && child.Name != "ExitMenu")
                {
                    var mirror = new Item(child, menuStateChanged);
                    children.Add(mirror);
                    submenu.Add(mirror.Native);
                }
            }
            // The macOS application menu supplies About and the standard Quit command.
            if (submenu.Items.LastOrDefault() is NativeMenuItemSeparator) submenu.Items.RemoveAt(submenu.Items.Count - 1);
            // Keep the native submenu identity stable while a dynamic source is cleared/refilled.
            // Avalonia 11's macOS exporter retains the native peer for this menu item.
            if (Native.Menu is not null || submenu.Items.Count > 0) Native.Menu = submenu;
        }
        public void Dispose()
        {
            source.PropertyChanged -= SourceChanged;
            source.Items.CollectionChanged -= ChildrenChanged;
            Native.Click -= Clicked;
            if (submenu is not null)
            {
                submenu.Opening -= MenuOpening;
                submenu.Closed -= MenuClosed;
            }
            menuOpen = false;
            foreach (var child in children) child.Dispose();
        }
    }
}
