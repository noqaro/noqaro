using System.Windows.Input;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Noqaro.Jewel.Controls;

public class TableToolbarDecorator : ContentControl
{
    public static readonly StyledProperty<Orientation> ToolbarPlacementProperty =
        AvaloniaProperty.Register<TableToolbarDecorator, Orientation>(nameof(ToolbarPlacement), Orientation.Horizontal);

    public static readonly StyledProperty<ICommand?> AddCommandProperty =
        AvaloniaProperty.Register<TableToolbarDecorator, ICommand?>(nameof(AddCommand));

    public static readonly StyledProperty<ICommand?> RemoveCommandProperty =
        AvaloniaProperty.Register<TableToolbarDecorator, ICommand?>(nameof(RemoveCommand));

    public static readonly StyledProperty<ICommand?> EditCommandProperty =
        AvaloniaProperty.Register<TableToolbarDecorator, ICommand?>(nameof(EditCommand));

    public static readonly StyledProperty<ICommand?> MoveUpCommandProperty =
        AvaloniaProperty.Register<TableToolbarDecorator, ICommand?>(nameof(MoveUpCommand));

    public static readonly StyledProperty<ICommand?> MoveDownCommandProperty =
        AvaloniaProperty.Register<TableToolbarDecorator, ICommand?>(nameof(MoveDownCommand));

    public static readonly StyledProperty<object?> RightHeaderContentProperty =
        AvaloniaProperty.Register<TableToolbarDecorator, object?>(nameof(RightHeaderContent));

    public static readonly DirectProperty<TableToolbarDecorator, AvaloniaList<object>> ToolbarItemsProperty =
        AvaloniaProperty.RegisterDirect<TableToolbarDecorator, AvaloniaList<object>>(
            nameof(ToolbarItems),
            o => o.ToolbarItems);

    public TableToolbarDecorator()
    {
        ToolbarItems = [];
    }

    protected override Type StyleKeyOverride => typeof(TableToolbarDecorator);

    public Orientation ToolbarPlacement
    {
        get => GetValue(ToolbarPlacementProperty);
        set => SetValue(ToolbarPlacementProperty, value);
    }

    public ICommand? AddCommand
    {
        get => GetValue(AddCommandProperty);
        set => SetValue(AddCommandProperty, value);
    }

    public ICommand? RemoveCommand
    {
        get => GetValue(RemoveCommandProperty);
        set => SetValue(RemoveCommandProperty, value);
    }

    public ICommand? EditCommand
    {
        get => GetValue(EditCommandProperty);
        set => SetValue(EditCommandProperty, value);
    }

    public ICommand? MoveUpCommand
    {
        get => GetValue(MoveUpCommandProperty);
        set => SetValue(MoveUpCommandProperty, value);
    }

    public ICommand? MoveDownCommand
    {
        get => GetValue(MoveDownCommandProperty);
        set => SetValue(MoveDownCommandProperty, value);
    }

    public object? RightHeaderContent
    {
        get => GetValue(RightHeaderContentProperty);
        set => SetValue(RightHeaderContentProperty, value);
    }

    public AvaloniaList<object> ToolbarItems { get; }
}
