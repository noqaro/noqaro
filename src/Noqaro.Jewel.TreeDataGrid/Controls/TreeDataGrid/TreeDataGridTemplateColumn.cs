using Avalonia;
using Avalonia.Controls.Templates;
using Avalonia.Metadata;
using Noqaro.Jewel.Controls.Models;

namespace Noqaro.Jewel.Controls;

public class TreeDataGridTemplateColumn : TreeDataGridColumn
{
    public static readonly StyledProperty<IDataTemplate?> CellTemplateProperty =
        AvaloniaProperty.Register<TreeDataGridTemplateColumn, IDataTemplate?>(nameof(CellTemplate));

    public static readonly StyledProperty<IDataTemplate?> CellEditingTemplateProperty =
        AvaloniaProperty.Register<TreeDataGridTemplateColumn, IDataTemplate?>(nameof(CellEditingTemplate));

    [InheritDataTypeFromItems(nameof(TreeDataGrid.ItemsSource), AncestorType = typeof(TreeDataGrid))]
    public IDataTemplate? CellTemplate
    {
        get => GetValue(CellTemplateProperty);
        set => SetValue(CellTemplateProperty, value);
    }

    [InheritDataTypeFromItems(nameof(TreeDataGrid.ItemsSource), AncestorType = typeof(TreeDataGrid))]
    public IDataTemplate? CellEditingTemplate
    {
        get => GetValue(CellEditingTemplateProperty);
        set => SetValue(CellEditingTemplateProperty, value);
    }

    internal override ITreeDataGridCellModel CreateCell(ITreeDataGridRowModel row) => new TemplateCellModel(this, row.Model);

    internal override bool CanEditCells => CellEditingTemplate is not null;

    internal override bool AffectsCells(AvaloniaProperty property)
    {
        return property == CellTemplateProperty || property == CellEditingTemplateProperty || base.AffectsCells(property);
    }
}
