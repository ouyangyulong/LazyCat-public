using System.Globalization;
using LazyCat.Core;

namespace LazyCat.Services;

public sealed record EpubBookmarkAnchor(EpubReadingPosition Position,SourceVersion Source,string SuggestedName,double? Percent=null)
{
    public double? RecordedPercent()
    {
        if(Percent is >= 0 and <= 100)return Percent;
        // Older records keep the generated name independently of any user rename.
        if(SuggestedName is null||!SuggestedName.EndsWith('%'))return null;
        var number=SuggestedName[..^1].Replace(',','.');
        return double.TryParse(number,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var progress)
            && progress is >= 0 and <= 100 ? progress : null;
    }
}
public sealed record EpubBookmark(Guid Id,string Name,EpubBookmarkAnchor Anchor,DateTimeOffset CreatedAt,bool? CustomName=null)
    :ReadingBookmark<EpubBookmarkAnchor>(Id,Name,Anchor,CreatedAt,CustomName)
{
    [System.Text.Json.Serialization.JsonIgnore] public override long EstimatedBytes=>base.EstimatedBytes+256L+(Anchor.Position.ChapterPath.Length+(Anchor.Position.DomPath?.Length??0)+Anchor.SuggestedName.Length
        +(Anchor.Position.Cfi?.Length??0)+(Anchor.Position.Before?.Length??0)+(Anchor.Position.After?.Length??0)+(Anchor.Position.PublicationId?.Length??0)+(Anchor.Position.PackagePath?.Length??0))*2L;
}
public sealed class EpubBookmarksStore(string? path):ReadingBookmarksStore<EpubBookmark,EpubBookmarkAnchor>(path,
    a=>new(Guid.NewGuid(),a.SuggestedName,a,DateTimeOffset.UtcNow,false),
    (a,b)=>a.Source==b.Source&&a.Position.PackagePath==b.Position.PackagePath&&a.Position.ChapterPath==b.Position.ChapterPath&&a.Position.DomPath==b.Position.DomPath&&a.Position.CharacterOffset==b.Position.CharacterOffset,
    b=>b.Anchor?.Position is {ChapterPath:{Length:>0},CharacterOffset:>=0}&&b.Anchor.Source.Exists,
    b=>b,(b,name)=>b with{Name=name,CustomName=true},(b,a)=>b with
    {
        Anchor=a.Percent is null&&a.Source==b.Anchor.Source ? a with{Percent=b.Anchor.RecordedPercent()} : a
    })
{
    private const string FileName = "epub-bookmarks.json";
    public Task<Guid[]> SaveProgressAsync(string book,IReadOnlyDictionary<Guid,(EpubBookmarkAnchor Expected,EpubBookmarkAnchor Updated)> changes,
        CancellationToken token)=>UpdateMatchingAnchorsAsync(book,changes,token);
    public static EpubBookmarksStore ForCurrentUser()=>new(Path.Combine(ReadingBookmarkStorage.DirectoryPath,FileName))
        { LegacyPath = ReadingBookmarkStorage.LegacyFilePath(FileName), PreviousPath = ReadingBookmarkStorage.PreviousFilePath(FileName) };
}
