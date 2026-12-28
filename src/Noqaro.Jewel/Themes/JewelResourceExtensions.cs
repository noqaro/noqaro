using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace Noqaro.Jewel.Themes;

public static class JewelResourceExtensions
{
    public static T? TryFindJewelResource<T>(this StyledElement element, string key, ThemeVariant? variant = null)
    {
        var effectiveVariant = variant ?? element.ActualThemeVariant;
        if (element.TryFindResource(key, effectiveVariant, out var value) && value is T typed)
        {
            return typed;
        }

        if (Application.Current is { } app &&
            app.TryFindResource(key, effectiveVariant, out var appValue) &&
            appValue is T appTyped)
        {
            return appTyped;
        }

        return default;
    }

    public static IBrush? TryFindJewelBrush(this StyledElement element, string key, ThemeVariant? variant = null) =>
        element.TryFindJewelResource<IBrush>(key, variant);

    public static Color? TryFindJewelColor(this StyledElement element, string key, ThemeVariant? variant = null) =>
        element.TryFindJewelResource<Color?>(key, variant);
}
