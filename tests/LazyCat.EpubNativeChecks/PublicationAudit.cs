using LazyCat.Services;

internal static class PublicationAudit
{
    public static async Task<int> RunAsync(string directory)
    {
        var failed=0;
        using var client=new HttpClient();
        foreach(var path in Directory.EnumerateFiles(directory,"*.epub"))
        {
            try
            {
                using var originalSource=File.OpenRead(path);
                var original=await System.Security.Cryptography.SHA256.HashDataAsync(originalSource);
                var book=await EpubDocument.OpenAsync(path,default);
                using var cover=await EpubDocument.ReadCoverAsync(path,default);
                if(cover is null)throw new IOException("No declared cover found");
                using var server=new EpubResourceServer(book);
                foreach(var chapter in book.Spine)
                {
                    using var response=await client.GetAsync(server.Url(chapter));
                    if(!response.IsSuccessStatusCode)
                    {
                        using var input=await book.ReadWebResourceAsync(chapter,default);
                        try{EpubResourceServer.Sanitize(input.Value);}
                        catch(Exception error){throw new IOException(chapter+": "+error.Message,error);}
                        throw new IOException(chapter+": "+response.StatusCode);
                    }
                }
                using var source=File.OpenRead(path);
                var final=await System.Security.Cryptography.SHA256.HashDataAsync(source);
                if(!original.SequenceEqual(final))throw new IOException("Source bytes changed");
                Console.WriteLine("PASS publication "+Path.GetFileName(path)+" chapters="+book.Spine.Count+" cover="+cover.Bytes.Length+" source unchanged");
            }
            catch(Exception error){failed++;Console.WriteLine("FAIL publication "+Path.GetFileName(path)+": "+error.Message);}
        }
        return failed==0?0:1;
    }
}
