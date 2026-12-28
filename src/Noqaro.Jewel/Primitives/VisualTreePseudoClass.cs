using Avalonia;
using Avalonia.Controls;

namespace Noqaro.Jewel.Primitives;

/// <summary>
/// Toggles the <c>:in-visual-tree</c> pseudo-class so <c>Style.Animations</c> re-triggers upon visual-tree reattachment.
/// </summary>
public static class VisualTreePseudoClass
{
    public const string PseudoClassName = ":in-visual-tree";

    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<StyledElement, bool>("IsEnabled", typeof(VisualTreePseudoClass));

    static VisualTreePseudoClass()
    {
        IsEnabledProperty.Changed.AddClassHandler<Visual>((target, e) =>
        {
            target.AttachedToVisualTree -= OnAttachedToVisualTree;
            target.DetachedFromVisualTree -= OnDetachedFromVisualTree;

            var enabled = e.NewValue is true;
            if (enabled)
            {
                target.AttachedToVisualTree += OnAttachedToVisualTree;
                target.DetachedFromVisualTree += OnDetachedFromVisualTree;
            }

            SetPseudoClass(target, enabled && TopLevel.GetTopLevel(target) is not null);
        });
    }

    public static bool GetIsEnabled(StyledElement element) => element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(StyledElement element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e) =>
        SetPseudoClass((Visual)sender!, true);

    private static void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e) =>
        SetPseudoClass((Visual)sender!, false);

    private static void SetPseudoClass(StyledElement target, bool value) =>
        ((IPseudoClasses)target.Classes).Set(PseudoClassName, value);
}
