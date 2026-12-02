using System.Globalization;
using LazyCat.Core;

namespace LazyCat.Services;

public sealed partial class TextDocument
{
    public string SourcePath=>path;
    internal long ModifiedTicks=>stamp.Modified.Ticks;
    public async Task<TextBookmarkAnchor?> CaptureBookmarkAsync(long position,CancellationToken token=default)
    {
        TextWindow? prefix=null,suffix=null;int[] before=[],after=[];
        for(var count=4096;count<=65536;count*=2)
        {
            suffix=await ReadPageWindowAsync(position,count,false,token).ConfigureAwait(false);
            if(suffix.Text.Length==0)return null;
            after=StringInfo.ParseCombiningCharacters(suffix.Text);
            if(after.Length>=52||suffix.AtEnd)break;
        }
        if(suffix is null||after.Length<52&&!suffix.AtEnd)throw new InvalidDataException("此处文字组合过长，暂时无法添加书签。");
        position=suffix.StartByte;
        for(var count=4096;count<=65536;count*=2)
        {
            prefix=await ReadPageWindowAsync(position,count,true,token).ConfigureAwait(false);
            before=StringInfo.ParseCombiningCharacters(prefix.Text);
            if(before.Length>=51||prefix.StartByte<=PreambleBytes)break;
        }
        if(prefix is null||before.Length<51&&prefix.StartByte>PreambleBytes)throw new InvalidDataException("此处文字组合过长，暂时无法添加书签。");
        var previous=before.Length<=50?prefix.Text:prefix.Text[before[^50]..];
        var firstEnd=after.Length>1?after[1]:suffix.Text.Length;
        var contextEnd=after.Length>51?after[51]:suffix.Text.Length;
        token.ThrowIfCancellationRequested();ValidateSource();
        return new(position,Length,stamp.Modified.Ticks,Encoding.CodePage,previous,suffix.Text[..firstEnd],suffix.Text[firstEnd..contextEnd],PreambleBytes);
    }
    public async Task<TextBookmarkResolution> ResolveBookmarkAsync(TextBookmarkAnchor anchor,CancellationToken token=default)
    {
        using var pending=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);token=pending.Token;
        ValidateSource();
        if(anchor.SourceLength==Length&&anchor.ModifiedTicks==stamp.Modified.Ticks&&anchor.CodePage==Encoding.CodePage
            &&anchor.Position>=PreambleBytes&&anchor.Position<Length)
        {
            if(await MatchBookmarkAtSavedOffsetAsync(anchor,token).ConfigureAwait(false) is not null)return new(anchor.Position);
        }
        var query=anchor.Context;
        if(query.Length==0)return new(null,Searched:true);
        var first=await FindAsync(query,PreambleBytes,false,token,true).ConfigureAwait(false);
        if(first is not { } found)return new(null,Searched:true);
        var second=await FindAsync(query,found+1,false,token,true).ConfigureAwait(false);
        if(second is not null)return new(null,Ambiguous:true,Searched:true);
        token.ThrowIfCancellationRequested();ValidateSource();
        return new(await ByteAfterAsync(found,anchor.Before.Length,token).ConfigureAwait(false),Searched:true);
    }

    internal async Task<TextBookmarkAnchor?> MatchBookmarkAtSavedOffsetAsync(TextBookmarkAnchor anchor,CancellationToken token)
    {
        if(anchor.SourceLength!=Length||anchor.CodePage!=Encoding.CodePage||anchor.Position<PreambleBytes||anchor.Position>=Length)return null;
        var here=await CaptureBookmarkAsync(anchor.Position,token).ConfigureAwait(false);
        return here is not null && here.Position==anchor.Position && here.Before==anchor.Before
            && here.Character==anchor.Character && here.After==anchor.After ? here : null;
    }
}
