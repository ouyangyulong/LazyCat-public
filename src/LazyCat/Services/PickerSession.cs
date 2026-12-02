using Avalonia.Platform.Storage;

namespace LazyCat.Services;

/// <summary>Picker locations live only for the current window, independently of recent files.</summary>
public sealed class PickerSession
{
    public string? LastDirectory { get; private set; }
    public void Remember(string directory) => LastDirectory = directory;

    public async Task<IStorageFolder?> GetStartLocationAsync(IStorageProvider provider)
    {
        var candidates = new[] { LastDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AppContext.BaseDirectory };
        foreach (var path in candidates)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                var folder = await provider.TryGetFolderFromPathAsync(path);
                if (folder is not null) return folder;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return null;
    }
}
