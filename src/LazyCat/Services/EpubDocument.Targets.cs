using LazyCat.Core;

namespace LazyCat.Services;

public sealed partial class EpubDocument
{
    public async Task<bool> HasFragmentAsync(string path,string fragment,CancellationToken token)
    {
        var id=Uri.UnescapeDataString(fragment);if(id.Length==0)return true;
        using var input=await ReadWebResourceAsync(path,token);
        using var budget=ResourceBudget.Shared.Reserve("epub-target-xml",checked(input.Value.Length*12L+32768));
        return await Task.Run(()=>
        {
            var xml=ParseWebXml(input.Value,recoverDisplay:convertedPackage is not null);
            foreach(var node in xml.Descendants())
            {
                token.ThrowIfCancellationRequested();
                if(node.AncestorsAndSelf().Any(e=>e.Name.LocalName.ToLowerInvariant() is "script" or "iframe" or "object" or "embed" or "base" or "form"))continue;
                if(node.Attributes().Any(a=>a.Name.LocalName is "id" or "name"&&a.Value==id))return true;
            }
            return false;
        },token);
    }
}
