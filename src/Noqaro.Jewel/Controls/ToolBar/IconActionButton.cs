using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_Label", typeof(TextBlock))]
[PseudoClasses(":has-label")]
public class IconActionButton : Button
{
    public static readonly StyledProperty<IconKey?> IconProperty =
        AvaloniaProperty.Register<IconActionButton, IconKey?>(nameof(Icon));

    public static readonly StyledProperty<double> IconSizeProperty =
        AvaloniaProperty.Register<IconActionButton, double>(nameof(IconSize), 16.0);

    public static readonly StyledProperty<IBrush?> BadgeBrushProperty =
        AvaloniaProperty.Register<IconActionButton, IBrush?>(nameof(BadgeBrush));

    public static readonly StyledProperty<string?> ShortcutTextProperty =
        AvaloniaProperty.Register<IconActionButton, string?>(nameof(ShortcutText));

    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<IconActionButton, string?>(nameof(Label));

    public static readonly StyledProperty<bool> IsLabelVisibleProperty =
        AvaloniaProperty.Register<IconActionButton, bool>(nameof(IsLabelVisible), true);

    private TextBlock? _labelTextBlock;

    static IconActionButton()
    {
        AffectsMeasure<IconActionButton>(LabelProperty, IsLabelVisibleProperty);
        LabelProperty.Changed.AddClassHandler<IconActionButton>((b, e) => b.OnLabelChanged(e));
        IsLabelVisibleProperty.Changed.AddClassHandler<IconActionButton>((b, _) => b.SyncLabelPresentation());
    }

    public IconActionButton()
    {
        Classes.Add("icon");
    }

    protected override Type StyleKeyOverride => typeof(IconActionButton);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _labelTextBlock = e.NameScope.Find<TextBlock>("PART_Label");
        SyncLabelPresentation();
    }

    private void OnLabelChanged(AvaloniaPropertyChangedEventArgs e)
    {
        SyncLabelMetadata(this, e.GetOldValue<string?>(), e.GetNewValue<string?>());
        SyncLabelPresentation();
    }

    private void SyncLabelPresentation() =>
        SyncLabelState(this, _labelTextBlock, Label, IsLabelVisible);

    internal static void SyncLabelMetadata(Control control, string? oldLabel, string? newLabel)
    {
        if (!control.IsSet(ToolTip.TipProperty) || Equals(ToolTip.GetTip(control), oldLabel))
        {
            ToolTip.SetTip(control, newLabel);
        }

        if (!control.IsSet(AutomationProperties.NameProperty) || Equals(AutomationProperties.GetName(control), oldLabel))
        {
            AutomationProperties.SetName(control, newLabel);
        }
    }

    internal static void SyncLabelState(Control control, TextBlock? labelTextBlock, string? label, bool isLabelVisible)
    {
        var hasLabel = !string.IsNullOrEmpty(label) && isLabelVisible;
        ((IPseudoClasses)control.Classes).Set(":has-label", hasLabel);
        if (labelTextBlock is not null)
        {
            labelTextBlock.IsVisible = hasLabel;
        }

        control.InvalidateMeasure();
    }

    public IconKey? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public double IconSize
    {
        get => GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public IBrush? BadgeBrush
    {
        get => GetValue(BadgeBrushProperty);
        set => SetValue(BadgeBrushProperty, value);
    }

    public string? ShortcutText
    {
        get => GetValue(ShortcutTextProperty);
        set => SetValue(ShortcutTextProperty, value);
    }

    public string? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public bool IsLabelVisible
    {
        get => GetValue(IsLabelVisibleProperty);
        set => SetValue(IsLabelVisibleProperty, value);
    }
}
