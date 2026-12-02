using System.Collections;

namespace LazyCat.Core;

// Session-only navigation. Adapters own the payload and perform real navigation
// before selecting an existing entry, so failed navigation cannot move the cursor.
public sealed class ReadingHistory<T> : IReadOnlyList<T>
{
    private readonly List<T> entries=[];
    private readonly int capacity;
    public ReadingHistory(int capacity)
    {ArgumentOutOfRangeException.ThrowIfLessThan(capacity,1);this.capacity=capacity;}
    public int Count=>entries.Count;
    public int Index {get;private set;}=-1;
    public T this[int index] {get=>entries[index];set=>entries[index]=value;}
    public bool CanBack=>Index>0;
    public bool CanForward=>Index>=0&&Index+1<Count;
    public void Select(int index)
    {if(index < -1 || index>=Count)throw new ArgumentOutOfRangeException(nameof(index));Index=index;}
    public void Append(T entry)
    {
        if(Index+1<Count)entries.RemoveRange(Index+1,Count-Index-1);
        entries.Add(entry);
        if(Count>capacity)entries.RemoveAt(0);
        Index=Count-1;
    }
    public void RemoveAt(int index)
    {entries.RemoveAt(index);if(index<=Index)Index--;}
    public void Clear(){entries.Clear();Index=-1;}
    public IEnumerator<T> GetEnumerator()=>entries.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
}

// Format-specific positions stay typed; only bounded storage and source-version
// invalidation are shared. No disk persistence or content identity is invented.
public sealed class ReadingPositionHistory<TPosition> where TPosition:class
{
    private sealed record Entry(SourceVersion Version,TPosition Position,LinkedListNode<string> Order);
    private readonly LinkedList<string> recency=[];
    private readonly Dictionary<string,Entry> entries;
    private readonly int capacity;
    public ReadingPositionHistory(int capacity,IEqualityComparer<string>? comparer=null)
    {ArgumentOutOfRangeException.ThrowIfLessThan(capacity,1);this.capacity=capacity;entries=new(comparer??StringComparer.Ordinal);}
    public int Count=>entries.Count;
    public void Remember(string key,SourceVersion version,TPosition position)
    {
        Remove(key);
        if(!version.Exists)return;
        entries.Add(key,new(version,position,recency.AddLast(key)));
        if(entries.Count>capacity)Remove(recency.First!.Value);
    }
    public bool TryRestore(string key,SourceVersion version,out TPosition? position)
    {
        position=null;
        if(!entries.TryGetValue(key,out var saved))return false;
        if(!version.Exists||saved.Version!=version){Remove(key);return false;}
        position=saved.Position;return true;
    }
    private void Remove(string key)
    {if(entries.Remove(key,out var entry))recency.Remove(entry.Order);}
    public void RewriteKeys(Func<string,string?> map)
    {
        // Resolve every key before mutating storage, preserving original recency.
        var mapped=recency.Select(key=>(Key:map(key),Entry:entries[key])).ToArray();
        Clear();
        foreach(var item in mapped)
            if(item.Key is { } key)Remember(key,item.Entry.Version,item.Entry.Position);
    }
    public void Clear(){entries.Clear();recency.Clear();}
}
