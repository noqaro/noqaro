using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Noqaro.Jewel.Icons;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_Border", typeof(JewelBorder))]
[TemplatePart("PART_LeadingIcon", typeof(Icon))]
[TemplatePart("PART_ContentPresenter", typeof(ContentPresenter))]
public class RadioChip : RadioButton
{
    public static readonly StyledProperty<IconKey?> LeadingIconProperty =
        Chip.LeadingIconProperty.AddOwner<RadioChip>();

    protected override Type StyleKeyOverride => typeof(RadioChip);

    public IconKey? LeadingIcon
    {
        get => GetValue(LeadingIconProperty);
        set => SetValue(LeadingIconProperty, value);
    }
}
