namespace LazyCat.Core;

// Lightweight source observation, not a content hash or an identity across moves.
public readonly record struct SourceVersion(bool Exists,long Length,DateTime Modified)
{
    public static SourceVersion Capture(string path)
    {
        try
        {
            var file=new FileInfo(path);
            return file.Exists?new(true,file.Length,file.LastWriteTimeUtc):default;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {return default;}
    }
}
