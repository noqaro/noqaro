using Avalonia;
using Avalonia.Controls.Primitives;

namespace Noqaro.Jewel.Controls;

public class GroupHeader : TemplatedControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<GroupHeader, string?>(nameof(Text));

    public static readonly StyledProperty<object?> RightContentProperty =
        AvaloniaProperty.Register<GroupHeader, object?>(nameof(RightContent));

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public object? RightContent
    {
        get => GetValue(RightContentProperty);
        set => SetValue(RightContentProperty, value);
    }
}
