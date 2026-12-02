using System.Buffers;
using System.Text;

namespace LazyCat.Core;

// Decode bounded windows once. Positions always refer to consumed source bytes,
// including malformed bytes omitted from the displayed/searchable text.
public sealed class TextByteMap(string text, int[] offsets)
{
    public string Text { get; } = text;
    public int[] Offsets { get; } = offsets;
    public int ByteAt(int character) => Offsets[Math.Clamp(character,0,Text.Length)];
    public int CharacterAt(int sourceByte)
    {
        var low=0;var high=Offsets.Length;
        while(low<high){var mid=(low+high)/2;if(Offsets[mid]<=sourceByte)low=mid+1;else high=mid;}
        var index=Math.Max(0,low-1);
        while(index>0&&Offsets[index]==Offsets[index-1])index--;
        return index;
    }
    public static int CompleteLength(ReadOnlySpan<byte> bytes,Encoding encoding)
    {
        var at=0;Span<char> chars=stackalloc char[2];
        var strict=Strict(encoding);
        while(at<bytes.Length)
        {
            var count=Unit(bytes[at..],strict,false,chars,out _);
            if(count==0)break;at+=count;
        }
        return at;
    }
    public static TextByteMap Decode(ReadOnlySpan<byte> bytes,Encoding encoding,bool final)
    {
        var text=new StringBuilder(bytes.Length);var offsets=new List<int>(bytes.Length+1){0};
        var at=0;Span<char> chars=stackalloc char[2];var strict=Strict(encoding);
        while(at<bytes.Length)
        {
            var consumed=Unit(bytes[at..],strict,final,chars,out var written);
            if(consumed==0)break;
            // Omitting invalid bytes moves this boundary forward without inventing
            // encoded bytes for replacement text. Surrogate interiors stay at the start.
            offsets[^1]=at;
            if(written==0){at+=consumed;offsets[^1]=at;continue;}
            text.Append(chars[..written]);
            for(var i=1;i<written;i++)offsets.Add(at);
            at+=consumed;offsets.Add(at);
        }
        return new(text.ToString(),offsets.ToArray());
    }
    private static Encoding Strict(Encoding encoding)=>Encoding.GetEncoding(encoding.CodePage,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    private static int Unit(ReadOnlySpan<byte> bytes,Encoding encoding,bool final,Span<char> chars,out int written)
    {
        written=0;var first=bytes[0];var code=encoding.CodePage;
        if(code==65001)
        {
            var status=Rune.DecodeFromUtf8(bytes,out var rune,out var used);
            if(status==OperationStatus.NeedMoreData)return final?bytes.Length:0;
            if(status!=OperationStatus.Done)return Math.Max(1,used);
            written=rune.EncodeToUtf16(chars);return used;
        }
        if(code is 1200 or 1201)
        {
            if(bytes.Length<2)return final?bytes.Length:0;
            var head=(char)(code==1200?bytes[0]|bytes[1]<<8:bytes[0]<<8|bytes[1]);
            if(char.IsHighSurrogate(head))
            {
                if(bytes.Length<4)return final?bytes.Length:0;
                var tail=(char)(code==1200?bytes[2]|bytes[3]<<8:bytes[2]<<8|bytes[3]);if(!char.IsLowSurrogate(tail))return 2;
                chars[0]=head;chars[1]=tail;written=2;return 4;
            }
            if(char.IsLowSurrogate(head))return 2;
            chars[0]=head;written=1;return 2;
        }
        if(code is 12000 or 12001)
        {
            if(bytes.Length<4)return final?bytes.Length:0;
            var value=code==12000?System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes):System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes);
            if(Rune.TryCreate(value,out var rune))written=rune.EncodeToUtf16(chars);
            return 4;
        }
        var length=1;
        if(code is 54936 or 936 or 950 && first is >=0x81 and <=0xfe)
        {
            if(bytes.Length<2)return final?1:0;
            length=code==54936&&bytes[1] is >=0x30 and <=0x39?4:2;
        }
        else if(code==932&&first is >=0x81 and <=0x9f or >=0xe0 and <=0xfc)length=2;
        if(bytes.Length<length)return final?1:0;
        try{written=encoding.GetChars(bytes[..length],chars);return length;}
        catch(DecoderFallbackException){return 1;}
    }
}
