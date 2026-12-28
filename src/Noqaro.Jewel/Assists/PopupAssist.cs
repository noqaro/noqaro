using Avalonia;
using Avalonia.Controls;

namespace Noqaro.Jewel.Assists;

public sealed class PopupAssist
{
    public static readonly AttachedProperty<string?> AdTextProperty =
        AvaloniaProperty.RegisterAttached<PopupAssist, Control, string?>("AdText");

    public static readonly AttachedProperty<object?> AdContentProperty =
        AvaloniaProperty.RegisterAttached<PopupAssist, Control, object?>("AdContent");

    private PopupAssist()
    {
    }

    public static string? GetAdText(Control element) => element.GetValue(AdTextProperty);

    public static void SetAdText(Control element, string? value) => element.SetValue(AdTextProperty, value);

    public static object? GetAdContent(Control element) => element.GetValue(AdContentProperty);

    public static void SetAdContent(Control element, object? value) => element.SetValue(AdContentProperty, value);
}
