using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LazyCat.Core;

namespace LazyCat.Services;

// Reader-native presentation only: never open or unpack the unsupported member.
public static class FilePlaceholderPages
{
    public const int Width = 256;
    public const int Height = 256;
    private sealed record Marker(string Name, bool SourceChanged);
    private static readonly ConditionalWeakTable<Bitmap, Marker> markers = new();
    private static readonly ISystemIconProvider icons = new PlatformSystemIconProvider();
    public static bool IsPlaceholder(Bitmap? bitmap) => bitmap is not null && markers.TryGetValue(bitmap, out _);
    public static string? FileName(Bitmap? bitmap) => bitmap is not null && markers.TryGetValue(bitmap, out var marker) ? marker.Name : null;
    public static bool IsSourceChanged(Bitmap bitmap) => markers.TryGetValue(bitmap, out var marker) && marker.SourceChanged;
    public static bool IsUnsupported(ContentLocation location) =>
        location.DocumentPageIndex is null && !FileFormats.CanReadInternally(location.IsLocal ? location.FilePath : location.MemberPath!);

    public static Task<Bitmap> FromFailureAsync(ContentLocation location, Exception error, CancellationToken token,
        SourceVersion? expected = null)
    {
        token.ThrowIfCancellationRequested();
        if (error is ContentSourceChangedException)
        {
            ContentDisplayIssues.Set(location, ContentDisplayScope.Reading, null, ContentDisplayIssues.Capture(location));
            return CreateAsync(location, token, sourceChanged: true);
        }
        ContentDisplayIssues.Set(location, ContentDisplayScope.Reading, ContentDisplayIssues.Reason(location, error),
            expected ?? ContentDisplayIssues.Capture(location));
        return CreateAsync(location, token);
    }

    public static async Task<Bitmap> CreateAsync(ContentLocation location, CancellationToken token, bool sourceChanged = false)
    {
        var name = location.IsLocal ? Path.GetFileName(location.FilePath) : location.MemberPath!.Split('/').Last();
        using var icon = await icons.ReadTypeAsync(new ContentItem(location, name, false, null), token);
        token.ThrowIfCancellationRequested();
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            Control artwork = icon is not null ? new Image { Source = icon, Width = 96, Height = 96, Stretch = Stretch.Uniform }
                : new Border { Width = 72, Height = 96, Background = Brushes.WhiteSmoke, BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1),
                    Child = new TextBlock { Text = Path.GetExtension(name).TrimStart('.').ToUpperInvariant(), Foreground = Brushes.DimGray,
                        FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            artwork.HorizontalAlignment = HorizontalAlignment.Center;
            artwork.VerticalAlignment = VerticalAlignment.Center;
            var card = new Grid { Width = Width, Height = Height, Children = { artwork } };
            // Render at 2x into a 96-DPI image. Non-default bitmap DPI would make
            // Avalonia's image source rectangle crop the icon.
            var surface = new Viewbox { Width = Width * 2, Height = Height * 2, Stretch = Stretch.Fill, Child = card };
            surface.Measure(new Size(Width * 2, Height * 2)); surface.Arrange(new Rect(0, 0, Width * 2, Height * 2));
            var rendered = new RenderTargetBitmap(new PixelSize(Width * 2, Height * 2));
            try { rendered.Render(surface); markers.Add(rendered, new Marker(name, sourceChanged)); return (Bitmap)rendered; }
            catch { rendered.Dispose(); throw; }
        });
    }
}
