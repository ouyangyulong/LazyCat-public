namespace LazyCat.Core;

// Scheduling classifications, never file-open limits. Native archive replay
// can be expensive even with a small on-disk size; ordinary ZIPs share the
// configured parallel preview stages instead of losing a worker by default.
public static class PreviewWorkPolicy
{
    public const long LargeSourceBytes = 64L << 20;
    public const int ValidationSliceBytes = 4 << 20;
    public static bool IsSlow(ContentItem item) => FileFormats.IsRarOrSevenZip(item.Location.FilePath)
        || Path.GetExtension(item.Name).ToLowerInvariant() is ".dwg" or ".dxf" or ".eps" or ".epsf" or ".epsi"
        || item.Size >= LargeSourceBytes;
}
