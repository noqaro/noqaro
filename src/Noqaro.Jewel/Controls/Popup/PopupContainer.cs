using Avalonia;
using Avalonia.Controls;

namespace Noqaro.Jewel.Controls;

public class PopupContainer : ContentControl
{
    public static readonly StyledProperty<string?> AdTextProperty =
        AvaloniaProperty.Register<PopupContainer, string?>(nameof(AdText));

    public static readonly StyledProperty<object?> AdContentProperty =
        AvaloniaProperty.Register<PopupContainer, object?>(nameof(AdContent));

    public static readonly StyledProperty<bool> HasShadowProperty =
        AvaloniaProperty.Register<PopupContainer, bool>(nameof(HasShadow), true);

    protected override Type StyleKeyOverride => typeof(PopupContainer);

    public string? AdText
    {
        get => GetValue(AdTextProperty);
        set => SetValue(AdTextProperty, value);
    }

    public object? AdContent
    {
        get => GetValue(AdContentProperty);
        set => SetValue(AdContentProperty, value);
    }

    public bool HasShadow
    {
        get => GetValue(HasShadowProperty);
        set => SetValue(HasShadowProperty, value);
    }
}
