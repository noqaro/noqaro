using Avalonia;
using Avalonia.Controls;

namespace Noqaro.Jewel.Assists;

public sealed class TabAssist
{
    public static readonly AttachedProperty<bool> ShowDividerProperty =
        AvaloniaProperty.RegisterAttached<TabAssist, Control, bool>("ShowDivider", defaultValue: true);

    public static readonly AttachedProperty<object?> RightContentProperty =
        AvaloniaProperty.RegisterAttached<TabAssist, Control, object?>("RightContent");

    public static readonly AttachedProperty<bool> IsActiveProperty =
        AvaloniaProperty.RegisterAttached<TabAssist, Control, bool>("IsActive", defaultValue: true, inherits: true);

    private TabAssist()
    {
    }

    public static bool GetShowDivider(Control element) => element.GetValue(ShowDividerProperty);

    public static void SetShowDivider(Control element, bool value) => element.SetValue(ShowDividerProperty, value);

    public static object? GetRightContent(Control element) => element.GetValue(RightContentProperty);

    public static void SetRightContent(Control element, object? value) => element.SetValue(RightContentProperty, value);

    public static bool GetIsActive(Control element) => element.GetValue(IsActiveProperty);

    public static void SetIsActive(Control element, bool value) => element.SetValue(IsActiveProperty, value);
}
