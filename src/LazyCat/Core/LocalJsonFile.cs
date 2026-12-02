using System.Text.Json;

namespace LazyCat.Core;

// Write mechanics only. Each store retains its own validation, locking,
// migration and malformed-input policy (especially fail-closed bookmarks).
public static class LocalJsonFile
{
    public static void Write<T>(string path,T value,CancellationToken token=default,JsonSerializerOptions? options=null,long? maximumBytes=null)
    {
        token.ThrowIfCancellationRequested();
        var full=Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temporary=full+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var file=File.Create(temporary))
            using(Stream output=maximumBytes is { } limit?new LimitedOutput(file,limit):file)
                JsonSerializer.Serialize(output,value,options);
            token.ThrowIfCancellationRequested();
            File.Move(temporary,full,true);
        }
        finally
        {
            try{File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    // Bounded streaming rejects the temporary output before atomic replacement.
    private sealed class LimitedOutput(Stream target,long limit):Stream
    {
        private long written;
        public override bool CanRead=>false;
        public override bool CanSeek=>false;
        public override bool CanWrite=>true;
        public override long Length=>written;
        public override long Position {get=>written;set=>throw new NotSupportedException();}
        public override void Flush()=>target.Flush();
        public override void Write(byte[] buffer,int offset,int count)=>Write(buffer.AsSpan(offset,count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if(buffer.Length>limit-written)throw new InvalidDataException("书签记录超过存储上限，原记录已保留。");
            target.Write(buffer);written+=buffer.Length;
        }
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
    }

}
