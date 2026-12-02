namespace LazyCat.Core;

// Observed failures only; an unmarked archive has not necessarily been verified.
public static class ArchiveHealth
{
    private sealed record Failure(long Length, DateTime Modified, string Member);
    private static readonly Dictionary<string, Failure> failures = new(FileOrdering.PathComparer);
    private static readonly object gate = new();
    public static event Action<string>? Changed;
    public static string? DamagedMember(string path)
    {
        lock (gate)
        {
            if (!failures.TryGetValue(path, out var failure)) return null;
            var file = new FileInfo(path);
            if (file.Exists && file.Length == failure.Length && file.LastWriteTimeUtc == failure.Modified)
                return failure.Member;
            failures.Remove(path);
            return null;
        }
    }
    public static void Mark(ContentLocation location)
    {
        var file = new FileInfo(location.FilePath);
        if (!file.Exists) return;
        lock (gate) failures[location.FilePath] = new(file.Length, file.LastWriteTimeUtc, location.MemberPath ?? "");
        Changed?.Invoke(location.FilePath);
    }
    public static async Task<T> Observe<T>(ContentLocation location, Func<Task<T>> read)
    {
        try { return await read().ConfigureAwait(false); }
        catch (InvalidDataException) { Mark(location); throw; }
    }
}
