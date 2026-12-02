namespace LazyCat.Core;

// Display substitutions only, one UTF-16 code unit for one code unit. Source
// files, character offsets and the logical meaning of stored quotes are kept.
public static class ReadingVerticalPunctuation
{
    public static IReadOnlyDictionary<string,string> Quotes {get;}=new Dictionary<string,string>
    {
        ["“"]="﹁",["‘"]="﹁",["「"]="﹁",["『"]="﹁",["﹃"]="﹁",
        ["”"]="﹂",["’"]="﹂",["」"]="﹂",["』"]="﹂",["﹄"]="﹂"
    };
}
