using LazyCat.Core;

namespace LazyCat.Services;

internal static class BookmarkBookLocation
{
    public static ReadingTargetStatus Probe(string path, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) != 0) return ReadingTargetStatus.Invalid;
            return FileAvailability.CanPreviewPath(path) ? ReadingTargetStatus.None : ReadingTargetStatus.Unavailable;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return ProbeMissingPath(path, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return ReadingTargetStatus.Unavailable;
        }
    }

    private static ReadingTargetStatus ProbeMissingPath(string path, CancellationToken token)
    {
        var externalMacVolume = OperatingSystem.IsMacOS() && path.StartsWith("/Volumes/", StringComparison.Ordinal);
        for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
        {
            token.ThrowIfCancellationRequested();
            if (externalMacVolume && parent == "/Volumes") return ReadingTargetStatus.Unavailable;
            try
            {
                if ((File.GetAttributes(parent) & FileAttributes.Directory) == 0) return ReadingTargetStatus.Invalid;
                var availability = FileAvailability.Read(parent);
                return availability.CanPreview && !availability.Managed
                    ? ReadingTargetStatus.Invalid : ReadingTargetStatus.Unavailable;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { return ReadingTargetStatus.Unavailable; }
        }
        return ReadingTargetStatus.Unavailable;
    }
}
