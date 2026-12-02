using System.Text.Json;

namespace LazyCat.Core;

// Local TXT typography and shared TXT/EPUB paper colors; never stored beside a source book.
public sealed class TextAppearanceSettingsStore(string? path)
{
    private static readonly object gate=new();
    private TextAppearanceSettings memory=new();
    public static TextAppearanceSettingsStore ForCurrentUser()=>new(Path.Combine(
        ProjectStorage.RoamingDirectory, "txt-appearance.json"));
    public TextAppearanceSettings Load()
    {
        lock(gate)
        {
            try{return Normalize(path is null?memory:JsonSerializer.Deserialize<TextAppearanceSettings>(File.ReadAllText(path))??new());}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {return new();}
        }
    }
    public Task SaveAsync(TextAppearanceSettings value,CancellationToken token=default)=>Task.Run(()=>
    {
        value=Normalize(value);
        lock(gate)
        {
            token.ThrowIfCancellationRequested();
            if(path is null){memory=value;return;}
            LocalJsonFile.Write(path,value,token);
        }
    },token);
    private static TextAppearanceSettings Normalize(TextAppearanceSettings value)=>new(
        string.IsNullOrWhiteSpace(value.Font)||value.Font.Length>256?"系统默认":value.Font,
        Math.Clamp(value.Size,TextAppearanceSettings.MinimumFontSize,TextAppearanceSettings.MaximumFontSize),Math.Clamp(value.LetterSpacing,0,10),Math.Clamp(value.LineSpacing,1,3),
        ReadingPaperColors.Normalize(value.Background,false),Math.Clamp(value.PageMargin,TextAppearanceSettings.MinimumTextPageMargin,96),
        ReadingPaperColors.Normalize(value.DarkBackground,true),value.Vertical,value.UseSourcePageLabels);
}
