using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void CheckTextByteOffsets(string fixture)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var raw=TextByteMap.Decode(new byte[]{0xff,0x41,0xff,0x42,0xe2,0x82},Encoding.UTF8,true);
        Check(raw.Text=="AB"&&raw.Offsets.SequenceEqual(new[]{1,3,6}),"Skipped prefix/interior/truncated bytes retain exact original boundaries");
        var scalar=TextByteMap.Decode(Encoding.UTF8.GetBytes("😀私有符号\uf022e\u0301"),Encoding.UTF8,true);
        Check(scalar.Text=="😀私有符号\uf022e\u0301"&&scalar.ByteAt(1)==0&&scalar.ByteAt(2)==4,"Legal supplementary/private/combining characters survive and surrogate interiors never split source bytes");
        Check(TextByteMap.CompleteLength(new byte[]{0x41,0xe2,0x82},Encoding.UTF8)==1,"Partial non-final sequences remain for the next decode window");
        foreach(var name in new[]{"utf-8","utf-16","unicodeFFFE","utf-32","utf-32BE","gb18030","gbk","big5","shift_jis","windows-1252"})
        {
            var encoding=Encoding.GetEncoding(name);
            byte[] invalid=encoding.CodePage switch
            {
                65001=>[0xff,0xe1,0x80],1200=>[0x00,0xdc],1201=>[0xdc,0x00],
                12000=>[0x00,0xd8,0x00,0x00],12001=>[0x00,0x00,0xd8,0x00],
                54936 or 936 or 950=>[0x81,0x20],932=>[0x81,0x20],_=>[]
            };
            var before=encoding.GetBytes("BEGIN ");var after=encoding.GetBytes(" TARGET END");
            var bytes=before.Concat(invalid).Concat(after).ToArray();
            var path=Path.Combine(fixture,name+".txt");File.WriteAllBytes(path,bytes);var hash=SHA256.HashData(bytes);
            var decoded=TextByteMap.Decode(bytes,encoding,true);
            var open=TextDocument.OpenAsync(path,name,default);Pump(open);using var doc=open.Result;
            var read=doc.ReadPageWindowAsync(0,4096,false,default);Pump(read);
            Check(read.Result.Text==decoded.Text&&read.Result.ByteAt(read.Result.Text.Length)==bytes.Length,"Source mapping reaches actual EOF after skipped bytes: "+name);
            var expected=before.Length+invalid.Length+encoding.GetByteCount(" ");
            var find=doc.FindAsync("TARGET",0,false,default,true);Pump(find);
            var back=doc.FindAsync("TARGET",doc.Length,true,default,true);Pump(back);
            Check(find.Result==expected&&back.Result==expected,"Forward/backward search returns original bytes after malformed data: "+name);
            var cross=doc.FindAsync("N "+(invalid.Length==2&&encoding.CodePage is 54936 or 936 or 950 or 932?" ":"")+" TARGET",0,false,default,true);Pump(cross);
            Check(cross.Result==encoding.GetByteCount("BEGI"),"Search can cross omitted malformed bytes: "+name);
            var bookmark=doc.CaptureBookmarkAsync(expected);Pump(bookmark);var resolve=doc.ResolveBookmarkAsync(bookmark.Result!);Pump(resolve);
            Check(bookmark.Result?.Position==expected&&resolve.Result.Position==expected,"Bookmarks capture and resolve the original byte boundary: "+name);
            var stale=doc.ResolveBookmarkAsync(bookmark.Result! with{Position=Math.Max(0,expected-1)});Pump(stale);
            Check(stale.Result.Position==expected&&stale.Result.Searched,"A previously shifted bookmark can recover through its unique text context: "+name);
            Check(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(hash),"Malformed source remains byte-identical: "+name);
            doc.Dispose();var introduction=encoding.GetBytes("INTRO ");File.WriteAllBytes(path,introduction.Concat(bytes).ToArray());
            var changed=TextDocument.OpenAsync(path,name,default);Pump(changed);using var shifted=changed.Result;
            var recovered=shifted.ResolveBookmarkAsync(bookmark.Result!);Pump(recovered);
            Check(recovered.Result.Position==expected+introduction.Length&&recovered.Result.Searched,"Bookmark context recovery after a source shift also counts skipped bytes: "+name);
        }
        var blockFile=Path.Combine(fixture,"invalid-block.txt");
        var blockBytes=Enumerable.Repeat((byte)'A',8191).Concat(new byte[]{0xe1,0x80,0xff}).Concat(Encoding.UTF8.GetBytes("TARGET")).ToArray();
        File.WriteAllBytes(blockFile,blockBytes);var blockOpen=TextDocument.OpenAsync(blockFile,"utf-8",default);Pump(blockOpen);
        using(var blockDoc=blockOpen.Result)
        {
            var found=blockDoc.FindAsync("ATARGET",0,false,default,true);Pump(found);
            var backwards=blockDoc.FindAsync("TARGET",blockDoc.Length,true,default,true);Pump(backwards);
            Check(found.Result==8190&&backwards.Result==8194,"Search preserves matches and source offsets across malformed sparse-index/block boundaries");
        }
        // A legal legacy mapping need not round-trip to the same bytes.
        foreach(var name in new[]{"big5","shift_jis","gb18030"})
        {
            var encoding=Encoding.GetEncoding(name,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);byte[]? alias=null;
            for(var lead=0x81;lead<=0xfe&&alias is null;lead++)for(var trail=0x40;trail<=0xfe;trail++)
            {
                byte[] candidate=[(byte)lead,(byte)trail];
                try{var text=encoding.GetString(candidate);if(!encoding.GetBytes(text).SequenceEqual(candidate)){alias=candidate;break;}}
                catch(ArgumentException){}
            }
            if(alias is null)continue;
            var bytes=alias.Concat(encoding.GetBytes("TARGET")).ToArray();var file=Path.Combine(fixture,name+"-alias.txt");File.WriteAllBytes(file,bytes);
            var open=TextDocument.OpenAsync(file,name,default);Pump(open);using var doc=open.Result;
            var find=doc.FindAsync("TARGET",0,false,default,true);Pump(find);
            Check(find.Result==alias.Length,"Non-roundtrip legacy character does not shift following search: "+name);
        }
        var utf8=new UTF8Encoding(false);var prefix=string.Concat(Enumerable.Repeat("中文😀\r\n",2000));
        var data=utf8.GetBytes(prefix+"LEFT").Concat(new byte[]{0xff,0xc0,0x80}).Concat(utf8.GetBytes("RIGHT\r\n尾声😀")).Concat(new byte[]{0xe2,0x82}).ToArray();
        var source=Path.Combine(fixture,"paged-invalid.txt");File.WriteAllBytes(source,data);
        var opening=TextDocument.OpenAsync(source,"utf-8",default);Pump(opening);using var document=opening.Result;
        var view=new TextReaderView{TurnAnimationEnabled=false};using var host=new TestWindow(view);Layout(host.Window,1100,820);
        Pump(view.OpenAsync(document,false,0,default));
        var all=new StringBuilder();var starts=new List<long>();
        while(true)
        {
            starts.Add(view.Surface.Position);all.Append(view.Surface.LeftPageText);
            if(!view.Surface.CanTurnNext)break;
            Pump(view.Surface.TurnPagesAsync(1));
        }
        Check(all.ToString()==prefix+"LEFTRIGHT\r\n尾声😀"&&view.Surface.PageRanges!.Value.RightEnd==data.Length,"Pagination skips invalid/truncated UTF-8 without loss, duplicate text or EOF loop");
        var spec=(TextPageLayout)typeof(TextReadingSurface).GetProperty("PageSpec",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(view.Surface)!;
        var count=Task.Run(()=>TextPageIndex.BuildAsync(document,spec,null,default));Pump(count,60000);using var index=count.Result;
        Check(index.Count==starts.Count&&starts.Select((p,i)=>index.Start(i)==p).All(x=>x),"Whole-book page table and visible pages share malformed-byte boundaries");
        var crossMatch=document.FindAsync("LEFTRIGHT",0,false,default,true);Pump(crossMatch);
        Check(crossMatch.Result==utf8.GetByteCount(prefix),"Search across skipped bytes near a decoded window boundary uses the original source position");
        var last=document.ReadPageWindowAsync(document.Length,4096,true,default);Pump(last);
        Check(last.Result.Text.EndsWith("尾声😀")&&last.Result.ByteAt(last.Result.Text.Length)==data.Length,"Backward EOF window retains exact truncated-byte boundary");
        view.Clear();
    }
}
