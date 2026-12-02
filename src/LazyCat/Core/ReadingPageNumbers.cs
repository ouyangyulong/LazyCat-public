using System.Globalization;

namespace LazyCat.Core;

// Reading order, independent of authored labels and navigation anchors.
public readonly record struct ReadingPageNumbers(int? First,int? Last,int? Total)
{
    public string Range=>First is not { } first?"—":Last>first?$"{first}–{Last}":first.ToString(CultureInfo.InvariantCulture);
    public string Footer(int progress,string? error)=>Total is null
        ?error is null?$"页码：— / 计算中（{progress}%）":"页码：— / —"
        :Total==0?"0 / 0":$"页码：{Range} / {Total}";
    public static string Label(int? page,bool available=true)=>page?.ToString(CultureInfo.InvariantCulture)??(available?"…":"");
}

// Hold the displayed result while its replacement is preparing/animating.
// An old owner's release cannot clear a newer presentation.
public sealed class ReadingPresentation<T> where T:struct
{
    private object? owner;
    private T held;
    public bool IsHeld=>owner is not null;
    public T Current(T value)=>owner is null?value:held;
    public IDisposable Hold(T value)
    {var identity=new object();owner=identity;held=value;return new Release(()=>{if(ReferenceEquals(owner,identity))owner=null;});}
    public void Reset()=>owner=null;
    private sealed class Release(Action release):IDisposable
    {private Action? action=release;public void Dispose()=>Interlocked.Exchange(ref action,null)?.Invoke();}
}

public static class ReadingBookmarkSelection
{
    // A visible spread can contain several independent anchors after reflow.
    public static T? Unique<T>(IEnumerable<T> items,Func<T,bool> visible) where T:class
    {T? result=null;foreach(var item in items){if(!visible(item))continue;if(result is not null)return null;result=item;}return result;}
}
