using System.IO.Compression;
using System.Text;
using System.Security.Cryptography;
using LazyCat.Services;
using LazyCat.Core;

internal static class CompatibilityChecks
{
    internal const string Quote="A unique bookmark passage survives chapter renaming and inserted markup safely.";
    internal static string Fixture(string name,bool renamed=false,bool duplicate=false,bool cycle=false)
    {
        var path=Path.Combine(Program.Root,name+".epub");
        using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
        void Add(string key,string value){using var writer=new StreamWriter(zip.CreateEntry(key).Open(),new UTF8Encoding(false));writer.Write(value);}
        Add("META-INF/container.xml","<container><rootfiles><rootfile full-path='EPUB/book.opf' media-type='application/oebps-package+xml'/><rootfile full-path='EPUB/alternate.opf' media-type='application/oebps-package+xml' label='另一个版本'/></rootfiles></container>");
        var chapter=renamed?"renamed.xhtml":"chapter.xhtml";
        Add("EPUB/book.opf",$"<package unique-identifier='uid'><metadata><identifier id='uid'>urn:compatibility-book</identifier><title>Compatibility</title><meta property='rendition:flow'>scrolled-doc</meta></metadata><manifest><item id='foreign' href='foreign.bin' media-type='application/x-foreign' fallback='{(cycle?"foreign":"body")}'/><item id='body' href='{chapter}' media-type='application/xhtml+xml'/><item id='aux' href='aux.xhtml' media-type='application/xhtml+xml'/></manifest><spine><itemref idref='foreign'/><itemref idref='aux' linear='no' properties='rendition:spread-none rendition:flow-paginated'/></spine></package>");
        Add("EPUB/alternate.opf","<package><metadata><title>Alternate</title></metadata><manifest><item id='other' href='alternate.xhtml' media-type='application/xhtml+xml'/></manifest><spine><itemref idref='other'/></spine></package>");
        Add("EPUB/alternate.xhtml","<html><head/><body><p>Alternate rendition content.</p></body></html>");
        var text=string.Concat(Enumerable.Range(0,120).Select(i=>$"<p id='p{i}'>Paragraph {i}: 中文内容与原文定位。 The paragraph provides native pagination coverage for this publication.</p>"));
        Add("EPUB/"+chapter,"<html><head><title>Chapter</title></head><body>"+(renamed?"<h2>Inserted heading</h2>":"")+"<p id='unique'>"+Quote+"</p>"+text+"<a href='aux.xhtml#note'>Auxiliary note</a></body></html>");
        Add("EPUB/aux.xhtml","<html><head/><body><p id='note'>"+(duplicate?Quote:"An auxiliary resource that remains readable.")+"</p></body></html>");
        return path;
    }
    internal static async Task RunAsync()
    {
        var path=Fixture("compatibility");
        using(var archive=ZipFile.Open(path,ZipArchiveMode.Update))
        {
            var entry=archive.GetEntry("EPUB/book.opf")!;string opf;
            using(var reader=new StreamReader(entry.Open()))opf=reader.ReadToEnd();entry.Delete();
            using(var writer=new StreamWriter(archive.CreateEntry("EPUB/book.opf").Open()))writer.Write(opf.Replace("</manifest>","<item id='foreign-image' href='foreign-image.bin' media-type='application/x-foreign-image' fallback='svg-fallback'/><item id='svg-fallback' href='Images/fallback.svg' media-type='image/svg+xml'/></manifest>"));
            using var svg=new StreamWriter(archive.CreateEntry("EPUB/Images/fallback.svg").Open());svg.Write("<svg xmlns='http://www.w3.org/2000/svg' width='30' height='20'><rect width='30' height='20'/></svg>");
        }
        var hash=SHA256.HashData(File.ReadAllBytes(path));
        var book=await EpubDocument.OpenAsync(path,default);
        Program.Check(book.Spine.Count==2&&book.IndexOf("EPUB/aux.xhtml#note")==1&&!book.LinearItems[1],"Non-linear spine resource retained and navigable");
        Program.Check(book.Spine[0]=="EPUB/chapter.xhtml"&&book.ResolveReadingTarget("EPUB/foreign.bin#unique")=="EPUB/chapter.xhtml#unique","Foreign spine resource uses declared fallback with fragment");
        using(var server=new EpubResourceServer(book))
        using(var client=new HttpClient())
        using(var response=await client.GetAsync(server.Url("EPUB/foreign-image.bin")))
            Program.Check(response.IsSuccessStatusCode&&response.Content.Headers.ContentType?.MediaType=="image/svg+xml"&&response.RequestMessage!.RequestUri!.AbsolutePath.EndsWith("Images/fallback.svg"),"Static resource fallback redirects to the real resource base and MIME type");
        Program.Check(book.PresentationAt(0).Flow==EpubFlow.ScrolledDocument&&book.PresentationAt(1).Flow==EpubFlow.Paginated,"Package flow and per-item override");
        Program.Check(book.PackagePath=="EPUB/book.opf"&&!book.Spine.Contains("EPUB/alternate.xhtml"),
            "A multi-package EPUB uses the declared default package");
        var cfi=book.CreateCfi(book.Spine[0],"/4/2/1:17");
        Program.Check(cfi=="epubcfi(/6/2[foreign]!/4/2/1:17)"&&book.ResolveCfi(cfi) is {Location.CharacterOffset:17},"Source package CFI roundtrip");
        Program.Check(EpubCfi.Parse("epubcfi(/6/2[a^]b]!/4/2[id]/1:4[be^,fore,after;s=b])") is {Before:"be,fore",After:"after"},"CFI escaped assertions and side bias");
        Program.Check(EpubCfi.Parse("epubcfi(/6/2!/4/2,/1:2,/1:8)") is {CharacterOffset:2},"CFI range navigates to start");
        Program.Check(EpubCfi.Parse("epubcfi(/6/2!/4/2/1:-1)")==null&&EpubCfi.Parse("epubcfi(/6/2!/4/2/1:1[bad)")==null,"Malformed CFI refused");
        var old=new EpubReadingPosition(book.Spine[0],0,0,Cfi:cfi,Before:"",After:Quote,PublicationId:book.Identifier,PackagePath:book.PackagePath);
        Program.Check(await book.MigrateBookmarkAsync(old with { PackagePath="EPUB/alternate.opf" },default) is null,
            "A bookmark from a still-declared alternate package never resolves into the default package");
        var revised=await EpubDocument.OpenAsync(Fixture("revised",renamed:true),default);
        var migrated=await revised.MigrateBookmarkAsync(old,default);
        Program.Check(migrated is {ChapterPath:"EPUB/renamed.xhtml",Cfi:not null,DomPath:null},"Changed chapter path migrates by unique content");
        var ambiguous=await EpubDocument.OpenAsync(Fixture("ambiguous",renamed:true,duplicate:true),default);
        Program.Check(await ambiguous.MigrateBookmarkAsync(old,default)==null,"Duplicate passage never silently migrates");
        Program.Check(await revised.MigrateBookmarkAsync(old with{PublicationId="other-book"},default)==null,"Different publication identity refused");
        Program.Check(await revised.MigrateBookmarkAsync(old with{Before=null,After=null},default)==null,"Legacy bookmark without evidence retained");
        var storePath=Path.Combine(Program.Root,"compatibility-bookmarks.json");var store=new EpubBookmarksStore(storePath);
        var added=await store.AddAsync(revised.Path,new(old,new(true,1,DateTime.UnixEpoch),"Original name"));
        await store.RenameAsync(revised.Path,added.Bookmark.Id,"Personal name");
        await store.UpdateAnchorAsync(revised.Path,added.Bookmark.Id,added.Bookmark.Anchor with{Position=migrated!,Source=new(true,revised.SourceLength,revised.SourceModifiedUtc)});
        var saved=(await new EpubBookmarksStore(storePath).ReadAsync(revised.Path)).Single();
        Program.Check(saved.Id==added.Bookmark.Id&&saved.CreatedAt==added.Bookmark.CreatedAt&&saved.Name=="Personal name"&&saved.Anchor.Position.Cfi==migrated!.Cfi,"Migrated bookmark persists identity, name, date and CFI");
        var prior=File.ReadAllBytes(storePath);
        using(var cancelWrite=new CancellationTokenSource()){cancelWrite.Cancel();try{await store.UpdateAnchorAsync(revised.Path,saved.Id,saved.Anchor,cancelWrite.Token);}catch(OperationCanceledException){}}
        Program.Check(prior.SequenceEqual(File.ReadAllBytes(storePath)),"Cancelled bookmark migration leaves saved record intact");
        var used=ResourceBudget.Shared.Used;
        using(var pressure=ResourceBudget.Shared.Reserve("migration-budget-check",ResourceBudget.Shared.Limit-used))
        {try{await revised.MigrateBookmarkAsync(old,default);throw new Exception("budget ignored");}catch(ResourceLimitException){Program.Check(true,"Migration obeys resource budget refusal");}}
        Program.Check(ResourceBudget.Shared.Used==used,"Migration budget refusal releases reservations");
        using(var cancel=new CancellationTokenSource()){cancel.Cancel();try{await revised.MigrateBookmarkAsync(old,cancel.Token);throw new Exception("cancel ignored");}catch(OperationCanceledException){Program.Check(true,"Migration observes cancellation");}}
        var cyclePath = Fixture("cycle", cycle: true);
        using (var fallback = await EpubDocument.OpenAsync(cyclePath, default))
        {
            Program.Check(fallback.PackagePath == "EPUB/alternate.opf" && fallback.Spine.Single() == "EPUB/alternate.xhtml",
                "A broken default package opens its readable alternate");
            Program.Check(await fallback.MigrateBookmarkAsync(old, default) is null,
                "A bookmark belonging to the broken default package is kept separate from the alternate");
        }
        var unreadablePath = Fixture("unreadable-versions", cycle: true);
        using (var archive = ZipFile.Open(unreadablePath, ZipArchiveMode.Update))
            archive.GetEntry("EPUB/alternate.xhtml")!.Delete();
        try
        {
            using var _ = await EpubDocument.OpenAsync(unreadablePath, default);
            throw new Exception("Unreadable versions accepted");
        }
        catch (InvalidDataException)
        {
            Program.Check(true, "The parser reports failure when both packages are unreadable");
        }
        var fallbackCoverPath = Fixture("fallback-cover");
        using (var archive = ZipFile.Open(fallbackCoverPath, ZipArchiveMode.Update))
        {
            archive.GetEntry("EPUB/book.opf")!.Delete();
            var entry = archive.GetEntry("EPUB/alternate.opf")!;
            string opf;
            using (var reader = new StreamReader(entry.Open())) opf = reader.ReadToEnd();
            entry.Delete();
            using (var writer = new StreamWriter(archive.CreateEntry("EPUB/alternate.opf").Open()))
                writer.Write(opf.Replace("</manifest>", "<item id='cover' href='cover.svg' properties='cover-image' media-type='image/svg+xml'/></manifest>"));
            using var svg = new StreamWriter(archive.CreateEntry("EPUB/cover.svg").Open());
            svg.Write("<svg xmlns='http://www.w3.org/2000/svg' width='20' height='20'/>");
        }
        using var fallbackCover = await EpubDocument.ReadCoverAsync(fallbackCoverPath, default);
        Program.Check(fallbackCover is { Name: "EPUB/cover.svg" }, "A missing default manifest falls back for cover extraction");
        Program.Check(hash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(path))),"Compatibility and migration preserve source bytes");
    }
}
