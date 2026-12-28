using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_LayoutRoot", typeof(JewelBorder))]
[TemplatePart("PART_ContentPresenter", typeof(ContentPresenter))]
public class SegmentedControlItem : TabStripItem
{
    public SegmentedControlItem()
    {
        Focusable = false;
    }

    protected override Type StyleKeyOverride => typeof(SegmentedControlItem);
}
