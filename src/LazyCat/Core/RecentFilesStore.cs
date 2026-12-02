using System.Text.Json;

namespace LazyCat.Core;

// History is a list of explicit file opens, never a startup directory or reading position.
public sealed class RecentFilesStore(string path)
{
    public const int Limit = 5;
    private List<string> files = new();
    public IReadOnlyList<string> Files => files.AsReadOnly();
    public string? SaveError { get; private set; }
    public static RecentFilesStore ForCurrentUser() => new(Path.Combine(
        ProjectStorage.RoamingDirectory, "recent-files.json"));
    public void Load()
    {
        files = new();
        SaveError = null;
        try
        {
            var saved = JsonSerializer.Deserialize<string?[]>(File.ReadAllText(path));
            foreach (var value in saved ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value)) continue;
                try
                {
                    var normalized = Path.GetFullPath(value);
                    if (!files.Contains(normalized, FileOrdering.PathComparer)) files.Add(normalized);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
                if (files.Count == Limit) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
    }
    public void Record(string filePath)
    {
        var normalized = Path.GetFullPath(filePath);
        files.RemoveAll(value => FileOrdering.PathComparer.Equals(value, normalized));
        files.Insert(0, normalized);
        files = files.Take(Limit).ToList();
        Save();
    }
    public void Remove(string filePath)
    {
        files.RemoveAll(value => FileOrdering.PathComparer.Equals(value, filePath));
        Save();
    }
    public void Clear() { files.Clear(); Save(); }
    public void ApplyPathChange(string before, string? after, bool directory)
    {
        files = files.Select(path => FilePathChanges.Rewrite(path, before, after, directory))
            .OfType<string>().Distinct(FileOrdering.PathComparer).Take(Limit).ToList();
        Save();
    }
    private void Save()
    {
        SaveError = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(files, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        { SaveError = "最近浏览记录仅在本次使用中生效，无法保存到本机。"; }
    }
}
