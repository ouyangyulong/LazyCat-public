using LazyCat.Core;
using System.Xml.Linq;
internal static class ReadingMarkupRecoveryChecks
{
    public static void Run()
    {
        void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS markup recovery "+name);}
        var doc=ReadingMarkupRecovery.Recover("<html xmlns='http://www.w3.org/1999/xhtml'><body><p>before<img src='a>b.jpg'><img src='two.jpg'></p><p>after</p></body></html>");
        Check(doc.Descendants().Count(e=>e.Name.LocalName=="img")==2&&doc.ToString().Contains("after"),"HTML void images retain neighbours and quoted greater-than");
        Check(!doc.ToString().Contains(ReadingMarkupRecovery.FailureText),"Compatible HTML is recovered without false warning");
        doc=ReadingMarkupRecovery.Recover("<html><body><p>before<span>broken</p><p>after</p></body></html>");
        Check(!doc.ToString().Contains("broken")&&doc.ToString().Contains("before")&&doc.ToString().Contains("after")&&doc.ToString().Contains(ReadingMarkupRecovery.FailureText),"Only malformed subtree is replaced");
        doc=ReadingMarkupRecovery.Recover("<html><body><p>A &amp; B</p><bad a='1' a='2'/><p>end</p></body></html>");
        Check(doc.ToString().Contains("A &amp; B")&&doc.ToString().Contains("end")&&doc.ToString().Contains(ReadingMarkupRecovery.FailureText),"Invalid attributes are local failures");
        doc=ReadingMarkupRecovery.Recover("<html xmlns='http://www.w3.org/1999/xhtml' xmlns:epub='http://www.idpf.org/2007/ops'><body><section epub:type='chapter'><img src='x'></section></body></html>");
        Check(doc.Descendants().Any(e=>e.Attribute(XName.Get("type","http://www.idpf.org/2007/ops"))?.Value=="chapter"),"Namespace context survives recovery");
    }
}
