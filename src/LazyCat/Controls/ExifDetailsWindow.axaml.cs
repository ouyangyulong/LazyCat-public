using Avalonia.Controls;
using Avalonia.Input;
using LazyCat.Core;

namespace LazyCat.Controls;

public partial class ExifDetailsWindow : Window
{
    public ExifDetailsWindow()
    {
        InitializeComponent();
        if (OperatingSystem.IsMacOS()) Classes.Add("mac");
    }

    internal ExifDetailsWindow(string fileName, IReadOnlyList<ExifEntry> entries) : this()
    {
        Title = $"EXIF 明细 · {fileName}";
        ExifRows.ItemsSource = entries;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }
}
