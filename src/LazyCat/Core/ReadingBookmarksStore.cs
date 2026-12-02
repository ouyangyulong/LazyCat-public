using System.Text.Json;

namespace LazyCat.Core;

public static class ReadingBookmarkStorage
{
    private static string ApplicationDirectory => ProjectStorage.RoamingDirectory;
    public static string DirectoryPath => ProjectStorage.PortableDirectory is { } root
        ? Path.Combine(root, "bookmark") : Path.Combine(ProjectStorage.DirectoryPath ?? ApplicationDirectory, "Bookmarks");
    internal static string? PreviousFilePath(string fileName) => ProjectStorage.DirectoryPath is not null
        ? Path.Combine(ApplicationDirectory, "Bookmarks", fileName) : null;
    internal static string? LegacyFilePath(string fileName) => ProjectStorage.PortableDirectory is null
        ? Path.Combine(ApplicationDirectory, fileName) : null;
}

public class ReadingBookmarksStore<TBookmark,TAnchor>(string? path,
    Func<TAnchor,TBookmark> create,Func<TAnchor,TAnchor,bool> same,Func<TBookmark,bool> valid,
    Func<TBookmark,TBookmark> upgrade,Func<TBookmark,string,TBookmark> rename,Func<TBookmark,TAnchor,TBookmark> update)
    where TBookmark:ReadingBookmark<TAnchor>
{
    public const long MaximumBytes=16L*1024*1024;
    internal string? LegacyPath { get; init; }
    internal string? PreviousPath { get; init; }
    private static readonly object gate=new();
    private Dictionary<string,List<TBookmark>> memory=new(FileOrdering.PathComparer);
    public Task<IReadOnlyList<TBookmark>> ReadAsync(string book,CancellationToken token=default)=>Run(book,(data,key)=>
        (IReadOnlyList<TBookmark>)data.GetValueOrDefault(key,[]).ToArray(),false,token);
    public Task<TResult[]> ReadBooksAsync<TResult>(Func<string,IReadOnlyList<TBookmark>,TResult> project,CancellationToken token=default)
        =>Run(data=>data.Where(book=>book.Value.Count>0).Select(book=>
        {
            token.ThrowIfCancellationRequested();
            return project(book.Key,book.Value);
        }).ToArray(),false,token);
    public Task<(TBookmark Bookmark,bool Added)> AddAsync(string book,TAnchor anchor,CancellationToken token=default)=>Run(book,(data,key)=>
    {
        if(!data.TryGetValue(key,out var items))data[key]=items=[];
        var old=items.FindIndex(b=>same(b.Anchor,anchor));
        if(old>=0){var updated=update(items[old],anchor);items[old]=updated;return(updated,false);}
        var bookmark=create(anchor);
        items.Add(bookmark);return(bookmark,true);
    },true,token);
    public Task<bool> RenameAsync(string book,Guid id,string name,CancellationToken token=default)
    {
        name=name.Trim();if(name.Length==0)throw new ArgumentException("书签名称不能为空。");
        return Run(book,(data,key)=>
        {
            if(!data.TryGetValue(key,out var items))return false;
            var index=items.FindIndex(b=>b.Id==id);if(index<0)return false;
            items[index]=rename(items[index],name);return true;
        },true,token);
    }
    public Task<bool> DeleteAsync(string book,Guid id,CancellationToken token=default)=>Run(book,(data,key)=>
        data.TryGetValue(key,out var items)&&items.RemoveAll(b=>b.Id==id)>0,true,token);
    public Task<bool> UpdateAnchorAsync(string book,Guid id,TAnchor anchor,CancellationToken token=default)=>Run(book,(data,key)=>
    {
        if(!data.TryGetValue(key,out var items))return false;
        var index=items.FindIndex(b=>b.Id==id);if(index<0)return false;
        items[index]=update(items[index],anchor);return true;
    },true,token);
    protected async Task<Guid[]> UpdateMatchingAnchorsAsync(string book,
        IReadOnlyDictionary<Guid,(TAnchor Expected,TAnchor Updated)> changes,CancellationToken token)
    {
        var updated=new List<Guid>();
        await Run(book,(data,key)=>
        {
            if(!data.TryGetValue(key,out var items))return false;
            for(var index=0;index<items.Count;index++)
            {
                var item=items[index];
                if(!changes.TryGetValue(item.Id,out var change)||!EqualityComparer<TAnchor>.Default.Equals(item.Anchor,change.Expected))continue;
                items[index]=update(item,change.Updated);updated.Add(item.Id);
            }
            return updated.Count>0;
        },true,token).ConfigureAwait(false);
        return updated.ToArray();
    }
    public Task<bool> ApplyPathChangeAsync(string before,string? after,bool directory,CancellationToken token=default)
    {
        if(after is null)return Task.FromResult(false); // Retain bookmarks when a book goes to the trash.
        return Run(before,(data,_)=>
        {
            var changed=false;
            foreach(var old in data.Keys.ToArray())
            {
                var target=FilePathChanges.Rewrite(old,before,after,directory);
                if(target is null||FileOrdering.PathComparer.Equals(old,target))continue;
                MoveBook(data,old,target,data[old]);
                changed=true;
            }
            return changed;
        },true,token);
    }
    internal Task<bool> AssociateBookAsync(string before,string after,IReadOnlyList<TBookmark> verified,
        Func<bool> pathsMatch,Func<TBookmark,TBookmark> associate,CancellationToken token)=>Run(before,(data,old)=>
    {
        var target=Path.GetFullPath(after);
        if(FileOrdering.PathComparer.Equals(old,target)||!data.TryGetValue(old,out var saved)||!saved.SequenceEqual(verified)||!pathsMatch())return false;
        MoveBook(data,old,target,saved.Select(associate).ToList());
        return true;
    },true,token);
    private static void MoveBook(Dictionary<string,List<TBookmark>> data,string old,string destination,List<TBookmark> items)
    {
        data.Remove(old);
        if(data.TryGetValue(destination,out var existing))
        {
            var ids=existing.Select(bookmark=>bookmark.Id).ToHashSet();
            existing.AddRange(items.Where(bookmark=>ids.Add(bookmark.Id)));
        }
        else data[destination]=items;
    }
    private async Task<T> Run<T>(string book,Func<Dictionary<string,List<TBookmark>>,string,T> action,bool save,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();var key=Path.GetFullPath(book);
        if((path is not null&&FileOrdering.PathComparer.Equals(key,Path.GetFullPath(path)))
            ||(PreviousPath is not null&&FileOrdering.PathComparer.Equals(key,Path.GetFullPath(PreviousPath)))
            ||(LegacyPath is not null&&FileOrdering.PathComparer.Equals(key,Path.GetFullPath(LegacyPath))))
            throw new InvalidOperationException("书签保存位置不能与原文相同。");
        return await Run(data=>action(data,key),save,token).ConfigureAwait(false);
    }
    private Task<T> Run<T>(Func<Dictionary<string,List<TBookmark>>,T> action,bool save,CancellationToken token)=>Task.Run(()=>
    {
        lock(gate)
        {
            token.ThrowIfCancellationRequested();var data=Load(token);var result=action(data);
            if(save&&!(result is bool changed&&!changed)){token.ThrowIfCancellationRequested();Save(data,token);}
            return result;
        }
    },token);
    private Dictionary<string,List<TBookmark>> Load(CancellationToken token)
    {
        if(path is null)return memory.ToDictionary(p=>p.Key,p=>p.Value.Select(upgrade).ToList(),FileOrdering.PathComparer);
        // A malformed/unreadable file is reported, never overwritten with an empty list.
        long bytes;
        try{bytes=new FileInfo(path).Length;}
        catch(Exception error)when(error is FileNotFoundException or DirectoryNotFoundException)
        {
            if(!ImportLegacyFile(path,token))return new(FileOrdering.PathComparer);
            bytes=new FileInfo(path).Length;
        }
        if(bytes>MaximumBytes)throw new InvalidDataException("书签记录超过 16 MiB，原记录已保留。");
        using var reservation=ResourceBudget.Shared.Reserve("reading-bookmarks-json",checked(32768L+bytes*8L));
        var json=File.ReadAllText(path);
        var saved=JsonSerializer.Deserialize<Dictionary<string,List<TBookmark>>>(json)
            ??throw new InvalidDataException("书签文件内容无效。");
        var result=new Dictionary<string,List<TBookmark>>(FileOrdering.PathComparer);
        foreach(var pair in saved)
        {
            if(!Path.IsPathFullyQualified(pair.Key)||pair.Value is null)continue;
            result[Path.GetFullPath(pair.Key)]=pair.Value.Where(b=>b is not null&&b.Id!=Guid.Empty&&!string.IsNullOrWhiteSpace(b.Name)&&valid(b))
                .DistinctBy(b=>b.Id).Select(upgrade).ToList();
        }
        return result;
    }
    private bool ImportLegacyFile(string destination,CancellationToken token) =>
        PreviousPath is { } previous && ImportFile(previous, destination, keepOriginal: true, token)
        || LegacyPath is { } legacy && ImportFile(legacy, destination, keepOriginal: PreviousPath is not null, token);

    private static bool ImportFile(string original,string destination,bool keepOriginal,CancellationToken token)
    {
        long bytes;
        try{bytes = new FileInfo(original).Length;}
        catch(Exception error)when(error is FileNotFoundException or DirectoryNotFoundException){return false;}
        if(bytes>MaximumBytes)throw new InvalidDataException("书签记录超过 16 MiB，原记录已保留。");

        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        token.ThrowIfCancellationRequested();
        // Rename the original JSON intact. Never replace a destination created by another instance.
        if(!keepOriginal)
        {
            try{File.Move(original,destination,overwrite:false);}
            catch(IOException)when(File.Exists(destination)){ }
            return true;
        }

        // The project can live on another volume. Import once and keep the
        // previous application data intact, including on a failed import.
        var temporary = destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.Copy(original,temporary);
            token.ThrowIfCancellationRequested();
            File.Move(temporary,destination,overwrite:false);
        }
        catch(IOException)when(File.Exists(destination)){ }
        finally
        {
            try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return true;
    }
    private void Save(Dictionary<string,List<TBookmark>> data,CancellationToken token)
    {
        if(path is null){memory=data;return;}
        using var budget=ResourceBudget.Shared.Reserve("reading-bookmarks-write",checked(65536L+data.Sum(p=>p.Key.Length*8L+p.Value.Sum(b=>b.EstimatedBytes*4L))));
        LocalJsonFile.Write(path,data,token,new JsonSerializerOptions{WriteIndented=true},MaximumBytes);
    }
}
