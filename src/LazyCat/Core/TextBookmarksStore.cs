namespace LazyCat.Core;

// Backwards-compatible TXT JSON schema, now using the shared CRUD/path handling.
public sealed class TextBookmarksStore(string? path):ReadingBookmarksStore<TextBookmark,TextBookmarkAnchor>(path,
    a=>new(Guid.NewGuid(),a.SuggestedName(),a,DateTimeOffset.UtcNow,false),
    (a,b)=>a.Position==b.Position&&a.Context==b.Context,
    b=>b.Anchor is {Position:>=0,SourceLength:>=0,Before:not null,Character:{Length:>0},After:not null},
    b=>b.UpgradeDefaultName(),(b,name)=>b with{Name=name,CustomName=true},(b,a)=>b with{Anchor=a})
{
    private const string FileName = "txt-bookmarks.json";
    public static TextBookmarksStore ForCurrentUser()=>new(Path.Combine(ReadingBookmarkStorage.DirectoryPath,FileName))
        { LegacyPath = ReadingBookmarkStorage.LegacyFilePath(FileName), PreviousPath = ReadingBookmarkStorage.PreviousFilePath(FileName) };
}
