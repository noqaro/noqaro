using System.Windows.Input;
using Avalonia;
using Avalonia.Controls.Primitives;

namespace Noqaro.Jewel.Controls;

public class EmptyState : TemplatedControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(Text));

    public static readonly StyledProperty<string?> DescriptionProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(Description));

    public static readonly StyledProperty<string?> ActionTextProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(ActionText));

    public static readonly StyledProperty<ICommand?> ActionCommandProperty =
        AvaloniaProperty.Register<EmptyState, ICommand?>(nameof(ActionCommand));

    public static readonly StyledProperty<object?> ActionCommandParameterProperty =
        AvaloniaProperty.Register<EmptyState, object?>(nameof(ActionCommandParameter));

    public static readonly StyledProperty<string?> ShortcutHintProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(ShortcutHint));

    public static readonly StyledProperty<string?> HelpTextProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(HelpText));

    public static readonly StyledProperty<ICommand?> HelpCommandProperty =
        AvaloniaProperty.Register<EmptyState, ICommand?>(nameof(HelpCommand));

    public static readonly StyledProperty<object?> ActionsContentProperty =
        AvaloniaProperty.Register<EmptyState, object?>(nameof(ActionsContent));

    protected override Type StyleKeyOverride => typeof(EmptyState);

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public string? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public string? ActionText
    {
        get => GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    public ICommand? ActionCommand
    {
        get => GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    public object? ActionCommandParameter
    {
        get => GetValue(ActionCommandParameterProperty);
        set => SetValue(ActionCommandParameterProperty, value);
    }

    public string? ShortcutHint
    {
        get => GetValue(ShortcutHintProperty);
        set => SetValue(ShortcutHintProperty, value);
    }

    public string? HelpText
    {
        get => GetValue(HelpTextProperty);
        set => SetValue(HelpTextProperty, value);
    }

    public ICommand? HelpCommand
    {
        get => GetValue(HelpCommandProperty);
        set => SetValue(HelpCommandProperty, value);
    }

    public object? ActionsContent
    {
        get => GetValue(ActionsContentProperty);
        set => SetValue(ActionsContentProperty, value);
    }
}
