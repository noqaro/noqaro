using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Assists;

public sealed class ButtonAssist
{
    public static readonly AttachedProperty<IconKey?> IconProperty =
        AvaloniaProperty.RegisterAttached<ButtonAssist, Control, IconKey?>("Icon");

    public static readonly AttachedProperty<IconKey?> EndIconProperty =
        AvaloniaProperty.RegisterAttached<ButtonAssist, Control, IconKey?>("EndIcon");

    public static readonly AttachedProperty<double> IconSizeProperty =
        AvaloniaProperty.RegisterAttached<ButtonAssist, Control, double>("IconSize", 16.0);

    public static readonly AttachedProperty<bool> FocusOnPointerPressProperty =
        AvaloniaProperty.RegisterAttached<ButtonAssist, Control, bool>("FocusOnPointerPress");

    static ButtonAssist()
    {
        FocusOnPointerPressProperty.Changed.AddClassHandler<Control>(OnFocusOnPointerPressChanged);
    }

    private ButtonAssist()
    {
    }

    public static IconKey? GetIcon(Control element) => element.GetValue(IconProperty);

    public static void SetIcon(Control element, IconKey? value) => element.SetValue(IconProperty, value);

    public static IconKey? GetEndIcon(Control element) => element.GetValue(EndIconProperty);

    public static void SetEndIcon(Control element, IconKey? value) => element.SetValue(EndIconProperty, value);

    public static double GetIconSize(Control element) => element.GetValue(IconSizeProperty);

    public static void SetIconSize(Control element, double value) => element.SetValue(IconSizeProperty, value);

    public static bool GetFocusOnPointerPress(Control element) => element.GetValue(FocusOnPointerPressProperty);

    public static void SetFocusOnPointerPress(Control element, bool value) => element.SetValue(FocusOnPointerPressProperty, value);

    private static void OnFocusOnPointerPressChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        control.RemoveHandler(InputElement.PointerPressedEvent, OnControlPointerPressed);
        if (e.GetNewValue<bool>())
        {
            control.AddHandler(InputElement.PointerPressedEvent, OnControlPointerPressed, RoutingStrategies.Tunnel);
        }
    }

    private static void OnControlPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { Focusable: true, IsEffectivelyEnabled: true } control &&
            e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
        {
            control.Focus(NavigationMethod.Pointer);
        }
    }
}
