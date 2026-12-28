using Avalonia;
using Avalonia.Media;
using Noqaro.Jewel.Controls.Models;

namespace Noqaro.Jewel.Controls;

public class TreeDataGridTextColumn : TreeDataGridBoundColumn
{
    public static readonly StyledProperty<TextAlignment> TextAlignmentProperty =
        AvaloniaProperty.Register<TreeDataGridTextColumn, TextAlignment>(nameof(TextAlignment), TextAlignment.Left);

    public static readonly StyledProperty<TextTrimming> TextTrimmingProperty =
        AvaloniaProperty.Register<TreeDataGridTextColumn, TextTrimming>(nameof(TextTrimming), TextTrimming.CharacterEllipsis);

    public static readonly StyledProperty<TextWrapping> TextWrappingProperty =
        AvaloniaProperty.Register<TreeDataGridTextColumn, TextWrapping>(nameof(TextWrapping), TextWrapping.NoWrap);

    public TextAlignment TextAlignment
    {
        get => GetValue(TextAlignmentProperty);
        set => SetValue(TextAlignmentProperty, value);
    }

    public TextTrimming TextTrimming
    {
        get => GetValue(TextTrimmingProperty);
        set => SetValue(TextTrimmingProperty, value);
    }

    public TextWrapping TextWrapping
    {
        get => GetValue(TextWrappingProperty);
        set => SetValue(TextWrappingProperty, value);
    }

    internal override ITreeDataGridCellModel CreateCell(ITreeDataGridRowModel row) => new TextCellModel(this, row.Model);

    internal override bool CanEditCells => !IsReadOnly && Binding is { } binding && !Utils.BindingEvaluator.IsReadOnlyMode(binding);

    internal override bool AffectsCells(AvaloniaProperty property)
    {
        return property == TextAlignmentProperty ||
            property == TextTrimmingProperty ||
            property == TextWrappingProperty ||
            base.AffectsCells(property);
    }
}
