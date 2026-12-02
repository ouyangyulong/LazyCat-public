namespace LazyCat.Core;

public interface IReadingBookmark
{
    Guid Id {get;}
    string Name {get;}
    long EstimatedBytes {get;}
}

// Anchor type stays with its format; reflowed display page numbers are never persisted.
public record ReadingBookmark<TAnchor>(Guid Id,string Name,TAnchor Anchor,DateTimeOffset CreatedAt,bool? CustomName=null):IReadingBookmark
{
    [System.Text.Json.Serialization.JsonIgnore]
    public virtual long EstimatedBytes=>256L+Name.Length*2L;
}
