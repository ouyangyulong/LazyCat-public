using System.Runtime.CompilerServices;
using System.Text;
using LazyCat.Core;

namespace LazyCat.Services;

public sealed class TextWindow
{
    public string Text {get;}
    public long StartByte {get;}
    public int AnchorCharacter {get;}
    public bool AtEnd {get;}
    public Encoding Encoding {get;}
    private readonly int[] sourceOffsets;
    private TextWindow(string text,long startByte,int anchor,bool atEnd,Encoding encoding,int[] offsets)
    {Text=text;StartByte=startByte;AnchorCharacter=anchor;AtEnd=atEnd;Encoding=encoding;sourceOffsets=offsets;}
    internal static TextWindow Slice(TextByteMap decoded,long sourceStart,int first,int length,int anchor,bool end,Encoding encoding)
    {
        var origin=decoded.ByteAt(first);var offsets=new int[length+1];
        for(var i=0;i<=length;i++)offsets[i]=decoded.ByteAt(first+i)-origin;
        return new(decoded.Text.Substring(first,length),sourceStart+origin,anchor,end,encoding,offsets);
    }
    public long ByteAt(int character) => StartByte + sourceOffsets[Math.Clamp(character,0,Text.Length)];
    public int CharacterAt(long position)
    {
        var low=0;var high=Text.Length+1;
        while(low<high){var mid=(low+high)/2;if(ByteAt(mid)<=position)low=mid+1;else high=mid;}
        var index=Math.Max(0,low-1);while(index>0&&ByteAt(index)==ByteAt(index-1))index--;return index;
    }
}

// Read-only sparse byte index. No whole-book string, layout, or on-disk index.
public sealed partial class TextDocument : IDisposable
{
    private const int BlockBytes = 8192;
    private const int MaxCheckpoints = 4096;
    private readonly string path;
    private readonly SourceVersion stamp;
    private readonly CancellationTokenSource lifetime = new();
    private readonly object gate = new();
    private readonly List<long> starts = [];
    private readonly SemaphoreSlim indexGate = new(1);
    private long blocks, stride = 1;
    private int disposed;
    private long indexedThrough;
    public Encoding Encoding { get; }
    public string EncodingChoice { get; }
    public string EncodingLabel => (EncodingChoice == "auto" ? "自动 · " : "") + Encoding.WebName;
    public long Length { get; }
    internal SourceVersion Version => stamp;
    public int PreambleBytes { get; }
    public long BodyLength => Length - PreambleBytes;
    public Task Indexing { get; private set; } = Task.CompletedTask;
    public long IndexedBytes { get { lock (gate) return indexedThrough - PreambleBytes; } }
    public int CheckpointCount { get { lock (gate) return starts.Count; } }

    static TextDocument() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    private TextDocument(string path, Encoding encoding, string choice, int preamble, long length)
    {
        this.path = path; Encoding = encoding; EncodingChoice = choice; PreambleBytes = preamble; Length = length;
        stamp = ContentDisplayIssues.Capture(ContentLocation.Local(path));
        starts.Add(preamble); indexedThrough = preamble;
        // Indexing starts only when a reader actually requests a position.
    }
    internal static Task<TextDocument> OpenInEncodingAsync(string path,int codePage,CancellationToken token) =>
        OpenAsync(path,Encoding.GetEncoding(codePage).WebName,token);

    public static Task<TextDocument> OpenAsync(string path, string choice, CancellationToken token) => Task.Run(async () =>
    {
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Text, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        using var file = OpenFile(path);
        var bytes = new byte[(int)Math.Min(65536, file.Length)]; file.ReadExactly(bytes);
        var (encoding, preamble) = Detect(bytes, choice);
        token.ThrowIfCancellationRequested();
        return new TextDocument(path, encoding, choice, preamble, file.Length);
    }, token);

    internal static (Encoding, int) Detect(byte[] sample, string choice)
    {
        var bom = sample.AsSpan(); Encoding? detected = null; var skip = 0;
        if (bom.StartsWith(new byte[] { 0xff, 0xfe, 0, 0 })) { detected = new UTF32Encoding(false, true); skip = 4; }
        else if (bom.StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) { detected = new UTF32Encoding(true, true); skip = 4; }
        else if (bom.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) { detected = Encoding.UTF8; skip = 3; }
        else if (bom.StartsWith(new byte[] { 0xff, 0xfe })) { detected = Encoding.Unicode; skip = 2; }
        else if (bom.StartsWith(new byte[] { 0xfe, 0xff })) { detected = Encoding.BigEndianUnicode; skip = 2; }
        if (choice != "auto")
        {
            var selected = Encoding.GetEncoding(choice);
            return (selected, detected?.CodePage == selected.CodePage ? skip : 0);
        }
        if (detected is not null) return (detected, skip);
        if (sample.Length > 16)
        {
            var even = 0; var odd = 0;
            for (var i = 0; i < sample.Length; i++) if (sample[i] == 0) { if (i % 2 == 0) even++; else odd++; }
            if (odd > sample.Length / 5 && even < sample.Length / 20) return (Encoding.Unicode, 0);
            if (even > sample.Length / 5 && odd < sample.Length / 20) return (Encoding.BigEndianUnicode, 0);
        }
        try
        {
            var strict = new UTF8Encoding(false, true).GetDecoder();
            strict.Convert(sample, new char[sample.Length + 1], false, out _, out _, out _);
            return (Encoding.UTF8, 0);
        }
        catch (DecoderFallbackException) { return (Encoding.GetEncoding("gb18030"), 0); }
    }
    private static FileStream OpenFile(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
        8192, FileOptions.Asynchronous | FileOptions.SequentialScan);
    public void ValidateSource()
    {
        if (ContentDisplayIssues.Capture(ContentLocation.Local(path)) != stamp) throw new ContentSourceChangedException();
    }
    private async Task BuildIndex(long target, CancellationToken token)
    {
        await indexGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            long position; lock (gate) position = indexedThrough;
            if (position >= target) return;
            using var file = OpenFile(path); var buffer = new byte[BlockBytes];
            while (position < target)
            {
                token.ThrowIfCancellationRequested(); ValidateSource(); file.Position = position;
                var count = (int)Math.Min(buffer.Length, Length - position);
                await file.ReadExactlyAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                var length = position + count == Length ? count : CompleteLength(buffer.AsSpan(0, count));
                if (length == 0) throw new InvalidDataException("文本编码边界无效。");
                position += length;
                lock (gate)
                {
                    blocks++;
                    if (blocks % stride == 0)
                    {
                        if (starts.Count == MaxCheckpoints)
                        {
                            var kept = 0;
                            for (var i = 0; i < starts.Count; i += 2) starts[kept++] = starts[i];
                            starts.RemoveRange(kept, starts.Count - kept); stride *= 2;
                        }
                        if (blocks % stride == 0) starts.Add(position);
                    }
                    indexedThrough = position;
                }
            }
        }
        finally { indexGate.Release(); }
    }
    private async Task<long?> DirectStart(long target, CancellationToken token)
    {
        if (Encoding.CodePage is not (65001 or 1200 or 1201 or 12000 or 12001)) return null;
        var start = Math.Max(PreambleBytes, target - BlockBytes * 2);
        using var file = OpenFile(path);
        var unit = Encoding.CodePage is 12000 or 12001 ? 4 : Encoding.CodePage is 1200 or 1201 ? 2 : 1;
        start -= (start - PreambleBytes) % unit;
        file.Position = start;
        var prefix = new byte[(int)Math.Min(4, Length - start)];
        await file.ReadExactlyAsync(prefix, token).ConfigureAwait(false);
        if (Encoding.CodePage == 65001)
        {
            var skip = 0; while (skip < prefix.Length && (prefix[skip] & 0xc0) == 0x80) skip++;
            start += skip;
        }
        else if (unit == 2 && prefix.Length >= 2)
        {
            var value = Encoding.CodePage == 1200 ? prefix[0] | prefix[1] << 8 : prefix[0] << 8 | prefix[1];
            if (value is >= 0xdc00 and <= 0xdfff) start += 2;
        }
        return start;
    }
    private int CompleteLength(ReadOnlySpan<byte> bytes)=>TextByteMap.CompleteLength(bytes,Encoding);
    private async Task<long> StartNear(long position, CancellationToken token)
    {
        long through; lock (gate) through = indexedThrough;
        if (position - through > BlockBytes * 8 && await Task.Run(() => DirectStart(position, token), token).ConfigureAwait(false) is { } direct) return direct;
        var indexing = Task.Run(() => BuildIndex(position, token), token);
        lock (gate) Indexing = indexing;
        await indexing.ConfigureAwait(false);
        long start;
        lock (gate)
        {
            var index = starts.BinarySearch(position); if (index < 0) index = ~index - 1;
            start = starts[Math.Max(0, index - 1)];
        }
        if (position - start <= BlockBytes * 2) return start;
        using var file = OpenFile(path);
        var buffer = new byte[BlockBytes];
        while (position - start > BlockBytes * 2)
        {
            token.ThrowIfCancellationRequested(); ValidateSource(); file.Position = start;
            await file.ReadExactlyAsync(buffer, token).ConfigureAwait(false);
            var length = CompleteLength(buffer);
            if (length == 0) throw new InvalidDataException("文本编码边界无效。");
            start += length;
        }
        return start;
    }
    public async Task<TextWindow> ReadWindowAsync(long position, CancellationToken token)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        token = pending.Token;
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Text, token).ConfigureAwait(false);
        ValidateSource(); position = Math.Clamp(position, PreambleBytes, Length);
        var start = await StartNear(position, token).ConfigureAwait(false);
        return await Task.Run(async () =>
        {
            using var file = OpenFile(path); file.Position = start;
            var data = new byte[(int)Math.Min(BlockBytes * 4, Length - start)];
            await file.ReadExactlyAsync(data, token).ConfigureAwait(false);
            var count = start + data.Length == Length ? data.Length : CompleteLength(data);
            var decoded=TextByteMap.Decode(data.AsSpan(0,count),Encoding,start+count==Length);
            var text=decoded.Text;var anchorCharacter=decoded.CharacterAt((int)Math.Min(position-start,count));
            // Keep layout work bounded even for a huge paragraph or an entirely unbroken file.
            var characterStart = Math.Max(0, anchorCharacter - 2048);
            if (characterStart > 0)
            {
                var newline = text.LastIndexOf('\n', characterStart - 1, Math.Min(512, characterStart));
                if (newline >= 0) characterStart = newline + 1;
                if (char.IsLowSurrogate(text[characterStart])) characterStart--;
            }
            var length = Math.Min(8192, text.Length - characterStart);
            if (length > 0 && char.IsHighSurrogate(text[characterStart + length - 1])) length--;
            var result = TextWindow.Slice(decoded,start,characterStart,length,anchorCharacter-characterStart,start+count==Length&&characterStart+length==text.Length,Encoding);
            token.ThrowIfCancellationRequested(); ValidateSource(); return result;
        }, token).ConfigureAwait(false);
    }
    // Bounded source windows for pagination. Starts/ends remain original-file byte positions.
    public async Task<TextWindow> ReadPageWindowAsync(long position, int characters, bool before, CancellationToken token)
    {
        using var pending=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);token=pending.Token;
        using var admission = await ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.Text, token).ConfigureAwait(false);
        ValidateSource();position=Math.Clamp(position,PreambleBytes,Length);characters=Math.Clamp(characters,1024,65536);
        var near=before?Math.Max(PreambleBytes,position-characters*4L):position;
        var start=await StartNear(near,token).ConfigureAwait(false);
        return await Task.Run(async()=>
        {
            using var file=OpenFile(path);file.Position=start;
            var limit=before?position:Math.Min(Length,position+characters*4L+8);
            var data=new byte[(int)(limit-start)];await file.ReadExactlyAsync(data,token).ConfigureAwait(false);
            var count=limit==Length?data.Length:CompleteLength(data);
            var mapped=TextByteMap.Decode(data.AsSpan(0,count),Encoding,limit==Length);
            var decoded=mapped.Text;var at=mapped.CharacterAt((int)Math.Min(position-start,count));
            int first,length;
            if(before){first=Math.Max(0,at-characters);if(first>0&&char.IsLowSurrogate(decoded[first]))first--;length=at-first;}
            else{first=at;length=Math.Min(characters,decoded.Length-first);if(length>0&&char.IsHighSurrogate(decoded[first+length-1]))length--;}
            var end=limit==Length&&first+length==decoded.Length;
            if(!before&&!end&&length>0&&decoded[first+length-1]=='\r')length--;
            var result=TextWindow.Slice(mapped,start,first,length,0,end,Encoding);
            token.ThrowIfCancellationRequested();ValidateSource();return result;
        },token).ConfigureAwait(false);
    }
    public long PositionAt(double percent) => PreambleBytes + (long)(BodyLength * Math.Clamp(percent, 0, 100) / 100);
    public double PercentAt(long position) => BodyLength == 0 ? 0 : Math.Clamp((position - PreambleBytes) * 100d / BodyLength, 0, 100);

    public async Task<long?> FindAsync(string query, long from, bool previous, CancellationToken token, bool matchCase = false)
    {
        if (query.Length == 0) return null;
        long? found = null;
        await foreach (var position in FindMatchesAsync(query, previous ? PreambleBytes : from, previous ? from : Length, matchCase, token)
            .ConfigureAwait(false))
        {
            if (!previous) { ValidateSource(); return position; }
            found = position;
        }
        return found;
    }

    public async Task<long> CountMatchesAsync(string query, CancellationToken token, bool matchCase = false) =>
        (await CountMatchesAsync(query, null, token, matchCase).ConfigureAwait(false)).Total;

    internal async Task<(long Ordinal, long Total)> CountMatchesAsync(string query, long? anchor,
        CancellationToken token, bool matchCase)
    {
        if (query.Length == 0) return (0, 0);
        long ordinal = 0, total = 0;
        await foreach (var position in FindMatchesAsync(query, PreambleBytes, Length, matchCase, token).ConfigureAwait(false))
        {
            total++;
            if (position == anchor) ordinal = total;
        }
        return (ordinal, total);
    }

    private async IAsyncEnumerable<long> FindMatchesAsync(string query, long start, long before, bool matchCase,
        [EnumeratorCancellation] CancellationToken token)
    {
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        token = pending.Token;
        var position = start;
        var tail = "";
        long[] tailOffsets = [];
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        // A match can start in the preceding window and finish beyond 'before'.
        while (position < Length)
        {
            token.ThrowIfCancellationRequested();
            var window = await ReadPageWindowAsync(position, 8192, false, token).ConfigureAwait(false);
            var tailLength = tail.Length;
            var text = tail + window.Text;
            long ByteAt(int index) => index < tailLength ? tailOffsets[index] : window.ByteAt(index - tailLength);

            // A surrogate pair can extend the retained tail by one UTF-16 unit.
            // Start where a match must use at least one character from this window.
            var index = Math.Max(0, tailLength - query.Length + 1);
            while ((index = text.IndexOf(query, index, comparison)) >= 0)
            {
                var location = ByteAt(index);
                if (location >= before) { ValidateSource(); yield break; }
                if (location >= start)
                {
                    token.ThrowIfCancellationRequested();
                    yield return location;
                }
                index++;
            }

            var advance = Math.Max(0, text.Length - query.Length + 1);
            if (advance > 0 && advance < text.Length && char.IsLowSurrogate(text[advance])) advance--;
            var next = window.ByteAt(window.Text.Length);
            if (next <= position) throw new InvalidDataException("文本位置未能前进。");
            if (window.AtEnd || ByteAt(advance) >= before) break;
            var nextOffsets = new long[text.Length - advance];
            for (var i = 0; i < nextOffsets.Length; i++) nextOffsets[i] = ByteAt(advance + i);
            tail = text[advance..];
            tailOffsets = nextOffsets;
            position = next;
        }
        token.ThrowIfCancellationRequested();
        ValidateSource();
    }
    // Advance through decoded characters using the same source mapping as display/search.
    public async Task<long> ByteAfterAsync(long position,int characters,CancellationToken token=default)
    {
        while(characters>0)
        {
            var window=await ReadPageWindowAsync(position,Math.Min(65536,Math.Max(1024,characters)),false,token).ConfigureAwait(false);
            var take=Math.Min(characters,window.Text.Length);var next=window.ByteAt(take);
            if(next<=position)throw new InvalidDataException("文本位置未能前进。");
            characters-=take;position=next;if(window.AtEnd&&take==window.Text.Length)break;
        }
        return position;
    }
    public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) == 0) { lifetime.Cancel(); lifetime.Dispose(); } }
}
