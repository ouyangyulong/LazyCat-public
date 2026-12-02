using System.Globalization;

namespace LazyCat.Core;

// Shared paper contract. Adapters supply layout capability and cover semantics;
// this layer does not know file extensions, decoders, byte offsets or DOM paths.
public readonly record struct ReadingPageChrome(bool Reflowable,bool Cover=false)
{
    public const int MinimumMargin=24;
    public static int FontSize=>OperatingSystem.IsWindows()?14:12;
    public static int LineHeight=>OperatingSystem.IsWindows()?20:16;
    public static int Clearance=>OperatingSystem.IsWindows()?2:4;
    public const string LightInk="#666666";
    public const string DarkInk="#AFB2B6";
    public static bool IsDark(byte red,byte green,byte blue)=>red*299+green*587+blue*114<128000;
    public bool Numbered=>Reflowable&&!Cover;
    public double Margin(double preferred)=>Math.Clamp(Numbered?Math.Max(MinimumMargin,preferred):preferred,0,96);
    public string? Label(int? number, string? sourceLabel = null)
    {
        if (!Numbered) return null;
        if (!string.IsNullOrWhiteSpace(sourceLabel)) return $"— {sourceLabel} —";
        return number is >0 ? $"— {number.Value.ToString("D2", CultureInfo.InvariantCulture)} —" : null;
    }
    public double FooterTop(double height,double preferred)=>height-Margin(preferred);
    public double ContentHeight(double height,double preferred)=>Math.Max(1,height-2*Margin(preferred));
}
