using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_Border", typeof(JewelBorder))]
[TemplatePart("PART_ItemsPresenter", typeof(ItemsPresenter))]
[PseudoClasses(":equal-width")]
public class SegmentedControl : TabStrip
{
    public static readonly StyledProperty<bool> EqualWidthProperty =
        AvaloniaProperty.Register<SegmentedControl, bool>(nameof(EqualWidth));

    static SegmentedControl()
    {
        EqualWidthProperty.Changed.AddClassHandler<SegmentedControl>((x, _) => x.UpdateEqualWidthPseudoClass());
    }

    public bool EqualWidth
    {
        get => GetValue(EqualWidthProperty);
        set => SetValue(EqualWidthProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(SegmentedControl);

    private void UpdateEqualWidthPseudoClass() =>
        PseudoClasses.Set(":equal-width", EqualWidth);

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        new SegmentedControlItem();

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey) =>
        NeedsContainer<SegmentedControlItem>(item, out recycleKey);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (ItemCount > 0 && e.Key is Key.Left or Key.Right)
        {
            var delta = e.Key == Key.Right ? 1 : -1;
            var current = Math.Max(0, SelectedIndex);
            for (var step = 1; step <= ItemCount; step++)
            {
                var next = (current + (delta * step) + ItemCount) % ItemCount;
                if (ContainerFromIndex(next) is not Control c || c.IsEnabled)
                {
                    SelectedIndex = next;
                    e.Handled = true;
                    return;
                }
            }
        }

        base.OnKeyDown(e);
    }
}
