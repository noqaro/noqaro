using Avalonia;
using Avalonia.Controls;

namespace Noqaro.Jewel.Controls;

public class PopupAd : ContentControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<PopupAd, string?>(nameof(Text));

    protected override Type StyleKeyOverride => typeof(PopupAd);

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}
