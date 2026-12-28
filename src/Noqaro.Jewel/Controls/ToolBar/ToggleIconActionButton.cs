using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_Label", typeof(TextBlock))]
[PseudoClasses(":has-label")]
public class ToggleIconActionButton : ToggleButton
{
    public static readonly StyledProperty<IconKey?> IconProperty =
        IconActionButton.IconProperty.AddOwner<ToggleIconActionButton>();

    public static readonly StyledProperty<double> IconSizeProperty =
        IconActionButton.IconSizeProperty.AddOwner<ToggleIconActionButton>();

    public static readonly StyledProperty<IBrush?> BadgeBrushProperty =
        IconActionButton.BadgeBrushProperty.AddOwner<ToggleIconActionButton>();

    public static readonly StyledProperty<string?> ShortcutTextProperty =
        IconActionButton.ShortcutTextProperty.AddOwner<ToggleIconActionButton>();

    public static readonly StyledProperty<string?> LabelProperty =
        IconActionButton.LabelProperty.AddOwner<ToggleIconActionButton>();

    public static readonly StyledProperty<bool> IsLabelVisibleProperty =
        IconActionButton.IsLabelVisibleProperty.AddOwner<ToggleIconActionButton>();

    private TextBlock? _labelTextBlock;

    static ToggleIconActionButton()
    {
        AffectsMeasure<ToggleIconActionButton>(LabelProperty, IsLabelVisibleProperty);
        LabelProperty.Changed.AddClassHandler<ToggleIconActionButton>((b, e) =>
        {
            IconActionButton.SyncLabelMetadata(b, e.GetOldValue<string?>(), e.GetNewValue<string?>());
            IconActionButton.SyncLabelState(b, b._labelTextBlock, b.Label, b.IsLabelVisible);
        });
        IsLabelVisibleProperty.Changed.AddClassHandler<ToggleIconActionButton>((b, _) =>
            IconActionButton.SyncLabelState(b, b._labelTextBlock, b.Label, b.IsLabelVisible));
    }

    public ToggleIconActionButton()
    {
        Classes.Add("icon");
    }

    protected override Type StyleKeyOverride => typeof(ToggleIconActionButton);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _labelTextBlock = e.NameScope.Find<TextBlock>("PART_Label");
        IconActionButton.SyncLabelState(this, _labelTextBlock, Label, IsLabelVisible);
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
