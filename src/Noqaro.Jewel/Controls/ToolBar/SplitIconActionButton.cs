using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;

using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_PrimaryButton", typeof(Button))]
[TemplatePart("PART_DropdownButton", typeof(Button))]
[TemplatePart("PART_Label", typeof(TextBlock))]
[PseudoClasses(":has-label")]
public class SplitIconActionButton : TemplatedControl
{
    public static readonly StyledProperty<IconKey?> IconProperty =
        IconActionButton.IconProperty.AddOwner<SplitIconActionButton>();

    public static readonly StyledProperty<double> IconSizeProperty =
        IconActionButton.IconSizeProperty.AddOwner<SplitIconActionButton>();

    public static readonly StyledProperty<string?> LabelProperty =
        IconActionButton.LabelProperty.AddOwner<SplitIconActionButton>();

    public static readonly StyledProperty<bool> IsLabelVisibleProperty =
        IconActionButton.IsLabelVisibleProperty.AddOwner<SplitIconActionButton>();

    public static readonly StyledProperty<ICommand?> CommandProperty =
        Button.CommandProperty.AddOwner<SplitIconActionButton>();

    public static readonly StyledProperty<object?> CommandParameterProperty =
        Button.CommandParameterProperty.AddOwner<SplitIconActionButton>();

    public static readonly StyledProperty<FlyoutBase?> FlyoutProperty =
        Button.FlyoutProperty.AddOwner<SplitIconActionButton>();

    private Button? _dropdownButton;
    private TextBlock? _labelTextBlock;

    static SplitIconActionButton()
    {
        AffectsMeasure<SplitIconActionButton>(LabelProperty, IsLabelVisibleProperty);
        LabelProperty.Changed.AddClassHandler<SplitIconActionButton>((b, e) =>
        {
            IconActionButton.SyncLabelMetadata(b, e.GetOldValue<string?>(), e.GetNewValue<string?>());
            IconActionButton.SyncLabelState(b, b._labelTextBlock, b.Label, b.IsLabelVisible);
        });
        IsLabelVisibleProperty.Changed.AddClassHandler<SplitIconActionButton>((b, _) =>
            IconActionButton.SyncLabelState(b, b._labelTextBlock, b.Label, b.IsLabelVisible));
    }

    protected override Type StyleKeyOverride => typeof(SplitIconActionButton);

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

    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    public FlyoutBase? Flyout
    {
        get => GetValue(FlyoutProperty);
        set => SetValue(FlyoutProperty, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_dropdownButton is not null)
        {
            _dropdownButton.Click -= OnDropdownClick;
        }

        base.OnApplyTemplate(e);
        _dropdownButton = e.NameScope.Find<Button>("PART_DropdownButton");
        _labelTextBlock = e.NameScope.Find<TextBlock>("PART_Label");
        IconActionButton.SyncLabelState(this, _labelTextBlock, Label, IsLabelVisible);
        if (_dropdownButton is not null)
        {
            _dropdownButton.Click += OnDropdownClick;
        }
    }

    private void OnDropdownClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        Flyout?.ShowAt(this);
    }
}
