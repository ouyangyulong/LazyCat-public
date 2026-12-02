using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using LazyCat.Core;

namespace LazyCat.Services;

// Reduced images retain their original aspect/extent without keeping original pixels.
public static class DecodedPageInfo
{
    private sealed record Dimensions(ReadingImageSize Size);
    private static readonly ConditionalWeakTable<Bitmap, Dimensions> sizes = new();
    public static void Register(Bitmap bitmap, ReadingImageSize size) => sizes.Add(bitmap, new(size));
    public static ReadingImageSize Size(Bitmap? bitmap) => bitmap is null ? default
        : sizes.TryGetValue(bitmap, out var dimensions) ? dimensions.Size
        : new(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
}
