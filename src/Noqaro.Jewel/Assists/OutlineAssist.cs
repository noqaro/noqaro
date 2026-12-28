using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Noqaro.Jewel.Controls;

namespace Noqaro.Jewel.Assists;

public sealed class OutlineAssist
{
    public const string WarningPseudoClass = ":outline-warning";
    public const string ErrorPseudoClass = ":outline-error";

    private static readonly ConditionalWeakTable<Control, ValidationTooltipController> Controllers = new();

    public static readonly AttachedProperty<OutlineKind> OutlineProperty =
        AvaloniaProperty.RegisterAttached<OutlineAssist, Control, OutlineKind>("Outline", OutlineKind.None);

    public static readonly AttachedProperty<string?> ValidationMessageProperty =
        AvaloniaProperty.RegisterAttached<OutlineAssist, Control, string?>("ValidationMessage");

    static OutlineAssist()
    {
        OutlineProperty.Changed.AddClassHandler<Control>(OnOutlineChanged);
        ValidationMessageProperty.Changed.AddClassHandler<Control>(OnValidationMessageChanged);
    }

    private OutlineAssist()
    {
    }

    public static OutlineKind GetOutline(Control element) => element.GetValue(OutlineProperty);

    public static void SetOutline(Control element, OutlineKind value) => element.SetValue(OutlineProperty, value);

    public static string? GetValidationMessage(Control element) => element.GetValue(ValidationMessageProperty);

    public static void SetValidationMessage(Control element, string? value) => element.SetValue(ValidationMessageProperty, value);

    private static void OnOutlineChanged(Control control, AvaloniaPropertyChangedEventArgs e)
    {
        var kind = e.GetNewValue<OutlineKind>();
        var pseudo = (IPseudoClasses)control.Classes;
        pseudo.Set(WarningPseudoClass, kind == OutlineKind.Warning);
        pseudo.Set(ErrorPseudoClass, kind == OutlineKind.Error);
        SyncTooltip(control);
    }

    private static void OnValidationMessageChanged(Control control, AvaloniaPropertyChangedEventArgs e) =>
        SyncTooltip(control);

    private static void SyncTooltip(Control control)
    {
        var kind = GetOutline(control);
        var message = GetValidationMessage(control);
        if (kind != OutlineKind.None && !string.IsNullOrWhiteSpace(message))
        {
            var controller = Controllers.GetValue(control, static c => new ValidationTooltipController(c));
            controller.Update(kind, message);
        }
        else if (Controllers.TryGetValue(control, out var existing))
        {
            existing.Clear();
        }
    }
}
