using Avalonia;
using Noqaro.Jewel.Controls.Models;

namespace Noqaro.Jewel.Controls;

public class TreeDataGridCheckBoxColumn : TreeDataGridBoundColumn
{
    public static readonly StyledProperty<bool> IsThreeStateProperty =
        AvaloniaProperty.Register<TreeDataGridCheckBoxColumn, bool>(nameof(IsThreeState));

    public bool IsThreeState
    {
        get => GetValue(IsThreeStateProperty);
        set => SetValue(IsThreeStateProperty, value);
    }

    internal override ITreeDataGridCellModel CreateCell(ITreeDataGridRowModel row) => new CheckBoxCellModel(this, row.Model);

    internal override bool AffectsCells(AvaloniaProperty property)
    {
        return property == IsThreeStateProperty || base.AffectsCells(property);
    }
}
