using Avalonia.Styling;
using LazyCat.Core;

namespace LazyCat.Services;

internal static class ThemePresentation
{
    public static ThemeVariant Variant(AppearanceMode mode) => mode switch
    {
        AppearanceMode.Light => ThemeVariant.Light,
        AppearanceMode.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Light
    };
}
