using System.Globalization;
using System.Text.Json.Serialization;

namespace LazyCat.Core;

public sealed record TextBookmarkAnchor(long Position,long SourceLength,long ModifiedTicks,int CodePage,
    string Before,string Character,string After,int PreambleBytes=0)
{
    [JsonIgnore] public string Context=>Before+Character+After;
    [JsonIgnore] public double Percent=>SourceLength<=PreambleBytes?0:Math.Clamp((Position-PreambleBytes)*100d/(SourceLength-PreambleBytes),0,100);
    public string SuggestedName()=>Percent.ToString("0.##",CultureInfo.CurrentCulture)+"%";

}

public sealed record TextBookmark(Guid Id,string Name,TextBookmarkAnchor Anchor,DateTimeOffset CreatedAt,bool? CustomName=null)
    : ReadingBookmark<TextBookmarkAnchor>(Id,Name,Anchor,CreatedAt,CustomName)
{
    [JsonIgnore] public override long EstimatedBytes=>base.EstimatedBytes+256L+(Anchor.Before.Length+Anchor.Character.Length+Anchor.After.Length)*2L;
    public TextBookmark UpgradeDefaultName()
    {
        if(CustomName is not null)return this;
        var text=string.Join(" ",(Anchor.Character+Anchor.After).Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        var starts=StringInfo.ParseCombiningCharacters(text);
        var legacy=starts.Length==0?$"书签 {Anchor.Percent:0.##}%":starts.Length<=24?text:text[..starts[24]]+"…";
        var automatic=Name==legacy||Name==Anchor.SuggestedName();
        return this with{Name=automatic?Anchor.SuggestedName():Name,CustomName=!automatic};
    }
}
public sealed record TextBookmarkResolution(long? Position,bool Ambiguous=false,bool Searched=false);
