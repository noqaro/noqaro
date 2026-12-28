using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_BadgeBorder", typeof(JewelBorder))]
[TemplatePart("PART_Text", typeof(TextBlock))]
[TemplatePart("PART_ContentPresenter", typeof(ContentPresenter))]
[PseudoClasses(":dot", ":interactive")]
public class Badge : Button
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<Badge, string?>(nameof(Text));

    public static readonly StyledProperty<bool> IsClickableProperty =
        AvaloniaProperty.Register<Badge, bool>(nameof(IsClickable));

    static Badge()
    {
        TextProperty.Changed.AddClassHandler<Badge>((b, _) => b.UpdateStates());
        ContentProperty.Changed.AddClassHandler<Badge>((b, _) => b.UpdateStates());
        CommandProperty.Changed.AddClassHandler<Badge>((b, _) => b.UpdateStates());
        IsClickableProperty.Changed.AddClassHandler<Badge>((b, _) => b.UpdateStates());
    }

    public Badge()
    {
        UpdateStates();
    }

    protected override Type StyleKeyOverride => typeof(Badge);

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool IsClickable
    {
        get => GetValue(IsClickableProperty);
        set => SetValue(IsClickableProperty, value);
    }

    private void UpdateStates()
    {
        PseudoClasses.Set(":dot", string.IsNullOrEmpty(Text) && Content is null);
        var interactive = IsClickable || Command is not null;
        PseudoClasses.Set(":interactive", interactive);
        Focusable = interactive;
        Cursor = interactive ? new Cursor(StandardCursorType.Hand) : null;
    }
}
