using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using LazyCat.Core;
using LazyCat.Services;

internal static partial class Program
{
    private static void ResourcePackage(string path, Dictionary<string, string> entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, value) in entries)
        { using var writer = new StreamWriter(zip.CreateEntry(name).Open()); writer.Write(value); }
    }
    private static void CheckOfficeResourceBounds(string fixture)
    {
        CheckOfficeFontLoading(fixture);
        const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        string Workbook(string name, int count, string address, string text, bool shared = false, string extra = "")
        {
            var entries = new Dictionary<string, string>
            {
                ["xl/workbook.xml"] = $"<workbook xmlns='{ns}' xmlns:r='http://schemas.openxmlformats.org/officeDocument/2006/relationships'><sheets>"+
                    string.Concat(Enumerable.Range(1,count).Select(i=>$"<sheet name='Sheet{i}' sheetId='{i}' r:id='r{i}'/>"))+"</sheets></workbook>",
                ["xl/_rels/workbook.xml.rels"] = "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'>"+
                    string.Concat(Enumerable.Range(1,count).Select(i=>$"<Relationship Id='r{i}' Target='worksheets/sheet{i}.xml'/>"))+"</Relationships>"
            };
            if(shared) entries["xl/sharedStrings.xml"]=$"<sst xmlns='{ns}'><si><t>{text}</t></si></sst>";
            for(var i=1;i<=count;i++) entries[$"xl/worksheets/sheet{i}.xml"]=$"<worksheet xmlns='{ns}'><sheetData><row r='1'><c r='{address}' t='{(shared ? "s" : "inlineStr")}'>{(shared ? "<v>0</v>" : $"<is><t>{text}</t></is>")}</c></row></sheetData>{extra}</worksheet>";
            var path=Path.Combine(fixture,name); ResourcePackage(path,entries); return path;
        }
        void Rejected(string path, string reason)
        {
            var hash=SHA256.HashData(File.ReadAllBytes(path));
            try { SpreadsheetDocument.Read(path,default); throw new Exception("Unbounded spreadsheet accepted: "+reason); }
            catch(NotSupportedException) { Check(true,reason); }
            Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))),"Rejected workbook source remains unchanged");
        }
        var normal=Workbook("normal.xlsx",2,"C10","LazyCat 中文",shared:true);
        var before=SHA256.HashData(File.ReadAllBytes(normal));
        var book=SpreadsheetDocument.Read(normal,default);
        Check(book.Sheets.Count==2 && book.Sheets[0].Cells[(9,2)].Text=="LazyCat 中文" && book.Sheets[0].RowHeights.Length==10,
            "Normal shared-string workbooks retain content, sheet order and dimensions");
        Check(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(normal))),"Normal workbook reading never writes its source");
        Rejected(Workbook("sparse.xlsx",32,"XFD100000","x"),"Sparse cells cannot exceed the aggregate workbook dimension budget");
        Rejected(Workbook("long-cell.xlsx",1,"A1",new string('x',1_000_000)),"A million-character inline cell is rejected before UI text layout");
        Rejected(Workbook("long-shared.xlsx",1,"A1",new string('x',1_000_000),shared:true),"Oversized shared strings cannot bypass the cell text budget");
        Rejected(Workbook("aggregate-text.xlsx",80,"A1",new string('x',60000)),"Text across otherwise-small sheets has one aggregate display budget");
        Rejected(Workbook("node-budget.xlsx",1,"A1","x",extra:string.Concat(Enumerable.Repeat("<ignored/>",500010))),
            "XML node limits interrupt parsing before an oversized DOM is retained");
        var csv=Path.Combine(fixture,"long-cell.csv"); File.WriteAllText(csv,new string('x',1_000_000));
        Rejected(csv,"CSV cannot bypass the shared spreadsheet text limits");

        var outputType=typeof(OfficeDocumentPages).Assembly.GetType("LazyCat.Services.OfficeConversionOutput")!;
        using(var output=(Stream)Activator.CreateInstance(outputType,[CancellationToken.None,16L])!)
        {
            output.Write(new byte[12]);
            try { output.Write(new byte[5]); throw new Exception("Unbounded conversion output accepted"); }
            catch(NotSupportedException) { Check(output.Length==12,"Office PDF output rejects overflow before committing or allocating its next chunk"); }
            output.WriteByte(0); Check(output.Length==13,"Rejected output write leaves the bounded stream consistent");
        }
        using(var cancellation=new CancellationTokenSource())
        using(var output=(Stream)Activator.CreateInstance(outputType,[cancellation.Token,16L])!)
        {
            cancellation.Cancel();
            try { output.WriteByte(1); throw new Exception("Canceled conversion write accepted"); }
            catch(OperationCanceledException) { Check(output.Length==0,"Canceled Office output never allocates or publishes additional bytes"); }
        }

        var docx=Path.Combine(fixture,"worker.docx");
        var document="<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body><w:p><w:r><w:t>LazyCat 中文 Office</w:t></w:r></w:p><w:p><w:r><w:br w:type='page'/></w:r></w:p><w:p><w:r><w:t>第二页不同内容</w:t></w:r></w:p></w:body></w:document>";
        ResourcePackage(docx,new(){["[Content_Types].xml"]="<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Override PartName='/word/document.xml' ContentType='application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml'/></Types>",["word/document.xml"]=document});
        var sourceHash=SHA256.HashData(File.ReadAllBytes(docx));
        var open=OfficeDocumentPages.OpenAsync(docx,default); Pump(open,30000);
        var pages=open.Result;
        try
        {
            var worker=typeof(OfficeDocumentPages).GetField("worker",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(pages)!;
            var id=(int)worker.GetType().GetProperty("ProcessId",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(worker)!;
            Check(id!=Environment.ProcessId && !pages.IsPdf && pages.Sizes.Count==2,"Office conversion runs in an isolated child while preserving Office reading identity and page count");
            var render=pages.RenderAsync(0,new(400,600),default); Pump(render,30000);
            using(render.Result)
            {
                var second=pages.RenderAsync(1,new(400,600),default); Pump(second,30000);
                using(second.Result)
                using(var a=new MemoryStream())
                using(var b=new MemoryStream())
                {
                    render.Result.Save(a); second.Result.Save(b);
                    Check(!a.ToArray().SequenceEqual(b.ToArray()),"Isolated Office conversion preserves distinct actual pixels for independently navigated pages");
                }
            }
        }
        finally { Pump(pages.DisposeAsync().AsTask(),10000); }
        Check(sourceHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(docx))),"Isolated conversion never modifies or exports over the source document");

        var pptx=Path.Combine(fixture,"slides.pptx");
        string Slide(string color) => $"<p:sld xmlns:p='http://schemas.openxmlformats.org/presentationml/2006/main' xmlns:a='http://schemas.openxmlformats.org/drawingml/2006/main'><p:cSld><p:bg><p:bgPr><a:solidFill><a:srgbClr val='{color}'/></a:solidFill></p:bgPr></p:bg><p:spTree><p:sp><p:spPr><a:xfrm><a:off x='600000' y='600000'/><a:ext cx='10000000' cy='1600000'/></a:xfrm></p:spPr><p:txBody><a:bodyPr/><a:p><a:r><a:t>LazyCat 中文幻灯片</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>";
        ResourcePackage(pptx,new()
        {
            ["[Content_Types].xml"]="<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Override PartName='/ppt/presentation.xml' ContentType='application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml'/></Types>",
            ["ppt/presentation.xml"]="<p:presentation xmlns:p='http://schemas.openxmlformats.org/presentationml/2006/main' xmlns:r='http://schemas.openxmlformats.org/officeDocument/2006/relationships'><p:sldIdLst><p:sldId id='256' r:id='r1'/><p:sldId id='257' r:id='r2'/></p:sldIdLst><p:sldSz cx='12192000' cy='6858000'/></p:presentation>",
            ["ppt/_rels/presentation.xml.rels"]="<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='r1' Target='slides/a.xml'/><Relationship Id='r2' Target='slides/b.xml'/></Relationships>",
            ["ppt/slides/a.xml"]=Slide("2255AA"),["ppt/slides/b.xml"]=Slide("AA5522")
        });
        var slideHash=SHA256.HashData(File.ReadAllBytes(pptx));
        var slides=OfficeDocumentPages.OpenAsync(pptx,default); Pump(slides,30000);
        try
        {
            Check(!slides.Result.IsPdf && slides.Result.Sizes.Count==2 && slides.Result.Sizes[0].Width>slides.Result.Sizes[0].Height,
                "Isolated presentations retain two independent landscape slides");
            var first=slides.Result.RenderAsync(0,new(500,300),default); Pump(first,30000);
            var second=slides.Result.RenderAsync(1,new(500,300),default); Pump(second,30000);
            using(first.Result) using(second.Result) using(var a=new MemoryStream()) using(var b=new MemoryStream())
            { first.Result.Save(a); second.Result.Save(b); Check(!a.ToArray().SequenceEqual(b.ToArray()),"Slide navigation preserves distinct backgrounds and rendered content"); }
        }
        finally { Pump(slides.Result.DisposeAsync().AsTask(),10000); }
        Check(slideHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(pptx))),"Presentation conversion preserves the original file bytes");

        var longDoc=Path.Combine(fixture,"cancel.docx");
        ResourcePackage(longDoc,new(){["[Content_Types].xml"]="<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Override PartName='/word/document.xml' ContentType='application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml'/></Types>",
            ["word/document.xml"]="<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body>"+string.Concat(Enumerable.Repeat("<w:p><w:r><w:t>Long conversion cancellation sample</w:t></w:r></w:p>",30000))+"</w:body></w:document>"});
        var sessionType=typeof(OfficeDocumentPages).Assembly.GetType("LazyCat.Services.PdfWorkerSession")!;
        var requestType=typeof(OfficeDocumentPages).Assembly.GetType("LazyCat.Services.PdfWorkerRequest")!;
        var request=Activator.CreateInstance(requestType,["open",null,null,0,0,0,false,false])!;
        object Session() => Activator.CreateInstance(sessionType,[longDoc,null,false])!;
        object? Connection(object session) => sessionType.GetField("connection",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(session);
        using(var cancel=new CancellationTokenSource())
        {
            var session=Session();
            var pending=(Task)sessionType.GetMethod("SendAsync")!.Invoke(session,[request,cancel.Token,false])!;
            try
            {
                WaitUntil(()=>Connection(session) is {} connection && (long)connection.GetType().GetField("conversionStarted",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(connection)!!=0,10000);
                var timer=Stopwatch.StartNew(); cancel.Cancel();
                try { Pump(pending,10000); throw new Exception("Canceled Office conversion published"); }
                catch(OperationCanceledException) { Check(timer.Elapsed<TimeSpan.FromSeconds(5),"Cancellation terminates an in-flight Office conversion without waiting for its synchronous parser"); }
            }
            finally { cancel.Cancel(); Pump(((IAsyncDisposable)session).DisposeAsync().AsTask(),10000); }
        }
        {
            var session=Session();
            var connectionType=sessionType.GetNestedType("Connection",BindingFlags.NonPublic)!;
            var connection=connectionType.GetMethod("Start")!.Invoke(null,[CancellationToken.None])!;
            var id=(int)connectionType.GetProperty("Id")!.GetValue(connection)!;
            sessionType.GetField("connection",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(session,connection);
            try
            {
                // A tiny injected budget tests the real supervisor/kill path without exhausting the machine.
                connectionType.GetMethod("WatchOfficeResources")!.Invoke(connection,[1L]);
                var pending=(Task)sessionType.GetMethod("SendAsync")!.Invoke(session,[request,CancellationToken.None,false])!;
                try { Pump(pending,10000); throw new Exception("Office worker memory guard did not stop conversion"); }
                catch(OutOfMemoryException) { Check(true,"Office supervisor terminates an over-budget child and preserves a resource failure instead of reporting file corruption"); }
            }
            finally { Pump(((IAsyncDisposable)session).DisposeAsync().AsTask(),10000); }
            var alive=false;
            try { using var child=Process.GetProcessById(id); alive=!child.HasExited; } catch(ArgumentException) { }
            Check(!alive,"An over-budget Office child is reaped before its process slot is reusable");
        }
    }
}
