using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace Noqaro.Jewel.Controls;

public class ToolBarSeparator : TemplatedControl
{
    public static readonly StyledProperty<Orientation> OrientationProperty =
        StackPanel.OrientationProperty.AddOwner<ToolBarSeparator>();

    static ToolBarSeparator()
    {
        OrientationProperty.OverrideDefaultValue<ToolBarSeparator>(Orientation.Horizontal);
        AffectsMeasure<ToolBarSeparator>(OrientationProperty);
    }

    protected override Type StyleKeyOverride => typeof(ToolBarSeparator);

    public Orientation Orientation
    {
        get => GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        Orientation == Orientation.Horizontal ? new Size(9, 16) : new Size(16, 9);
}
