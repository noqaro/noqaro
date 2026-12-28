using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace Noqaro.Jewel.Controls;

public sealed class ToolBarPanel : Panel
{
    public static readonly StyledProperty<Orientation> OrientationProperty =
        StackPanel.OrientationProperty.AddOwner<ToolBarPanel>();

    public static readonly StyledProperty<double> SpacingProperty =
        StackPanel.SpacingProperty.AddOwner<ToolBarPanel>();

    static ToolBarPanel()
    {
        OrientationProperty.OverrideDefaultValue<ToolBarPanel>(Orientation.Horizontal);
        SpacingProperty.OverrideDefaultValue<ToolBarPanel>(2.0);
        AffectsMeasure<ToolBarPanel>(OrientationProperty, SpacingProperty);
        AffectsArrange<ToolBarPanel>(OrientationProperty, SpacingProperty);
    }

    public Orientation Orientation
    {
        get => GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var horizontal = Orientation == Orientation.Horizontal;
        var spacing = Spacing;
        var childConstraint = horizontal
            ? new Size(double.PositiveInfinity, availableSize.Height)
            : new Size(availableSize.Width, double.PositiveInfinity);

        var mainAxis = 0.0;
        var crossAxis = 0.0;
        var activeCount = 0;

        for (var i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (!child.IsVisible || ToolBar.GetIsOverflowHidden(child))
            {
                continue;
            }

            child.Measure(childConstraint);
            var desired = child.DesiredSize;
            if (horizontal)
            {
                mainAxis += desired.Width + (activeCount > 0 ? spacing : 0.0);
                crossAxis = Math.Max(crossAxis, desired.Height);
            }
            else
            {
                mainAxis += desired.Height + (activeCount > 0 ? spacing : 0.0);
                crossAxis = Math.Max(crossAxis, desired.Width);
            }

            activeCount++;
        }

        return horizontal ? new Size(mainAxis, crossAxis) : new Size(crossAxis, mainAxis);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var horizontal = Orientation == Orientation.Horizontal;
        var spacing = Spacing;
        var offset = 0.0;
        var activeCount = 0;

        for (var i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (!child.IsVisible)
            {
                continue;
            }

            if (ToolBar.GetIsOverflowHidden(child))
            {
                child.Arrange(new Rect(-10000, -10000, 0, 0));
                continue;
            }

            var desired = child.DesiredSize;
            if (horizontal)
            {
                if (activeCount > 0)
                {
                    offset += spacing;
                }

                child.Arrange(new Rect(offset, 0, desired.Width, Math.Max(finalSize.Height, desired.Height)));
                offset += desired.Width;
            }
            else
            {
                if (activeCount > 0)
                {
                    offset += spacing;
                }

                child.Arrange(new Rect(0, offset, Math.Max(finalSize.Width, desired.Width), desired.Height));
                offset += desired.Height;
            }

            activeCount++;
        }

        return finalSize;
    }
}

[TemplatePart("PART_ItemsPresenter", typeof(ItemsPresenter))]
[TemplatePart("PART_OverflowButton", typeof(IconActionButton))]
[PseudoClasses(":vertical", ":has-overflow")]
public class ToolBar : ItemsControl
{
    public static readonly StyledProperty<Orientation> OrientationProperty =
        StackPanel.OrientationProperty.AddOwner<ToolBar>();

    public static readonly StyledProperty<double> SpacingProperty =
        StackPanel.SpacingProperty.AddOwner<ToolBar>();

    public static readonly StyledProperty<bool> IsOverflowEnabledProperty =
        AvaloniaProperty.Register<ToolBar, bool>(nameof(IsOverflowEnabled), true);

    public static readonly AttachedProperty<bool> IsOverflowHiddenProperty =
        AvaloniaProperty.RegisterAttached<ToolBar, Control, bool>("IsOverflowHidden");

    private IconActionButton? _overflowButton;
    private ItemsPresenter? _itemsPresenter;
    private int _overflowStartIndex = int.MaxValue;

    static ToolBar()
    {
        OrientationProperty.OverrideDefaultValue<ToolBar>(Orientation.Horizontal);
        SpacingProperty.OverrideDefaultValue<ToolBar>(2.0);
        OrientationProperty.Changed.AddClassHandler<ToolBar>((tb, _) => tb.SyncOrientation());
        SpacingProperty.Changed.AddClassHandler<ToolBar>((tb, _) => tb.InvalidateMeasure());
        IsOverflowEnabledProperty.Changed.AddClassHandler<ToolBar>((tb, _) => tb.InvalidateMeasure());
        IsOverflowHiddenProperty.Changed.AddClassHandler<Control>((c, e) =>
        {
            var hidden = e.GetNewValue<bool>();
            c.Opacity = hidden ? 0.0 : 1.0;
            c.IsHitTestVisible = !hidden;
            Avalonia.Input.KeyboardNavigation.SetIsTabStop(c, !hidden);
        });
    }

    public ToolBar()
    {
        SyncOrientation();
    }

    protected override Type StyleKeyOverride => typeof(ToolBar);

    public static bool GetIsOverflowHidden(Control element) => element.GetValue(IsOverflowHiddenProperty);

    public static void SetIsOverflowHidden(Control element, bool value) => element.SetValue(IsOverflowHiddenProperty, value);

    public Orientation Orientation
    {
        get => GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public bool IsOverflowEnabled
    {
        get => GetValue(IsOverflowEnabledProperty);
        set => SetValue(IsOverflowEnabledProperty, value);
    }

    public bool HasOverflow => ((IPseudoClasses)Classes).Contains(":has-overflow");

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_overflowButton is not null)
        {
            _overflowButton.Click -= OnOverflowButtonClick;
        }

        base.OnApplyTemplate(e);
        _itemsPresenter = e.NameScope.Find<ItemsPresenter>("PART_ItemsPresenter");
        _overflowButton = e.NameScope.Find<IconActionButton>("PART_OverflowButton");
        if (_overflowButton is not null)
        {
            _overflowButton.Click += OnOverflowButtonClick;
        }

        SyncOrientation();
    }

    protected override void PrepareContainerForItemOverride(Control element, object? item, int index)
    {
        base.PrepareContainerForItemOverride(element, item, index);
        if (element is ToolBarSeparator sep)
        {
            sep.Orientation = Orientation;
        }
    }

    protected override void ClearContainerForItemOverride(Control element)
    {
        element.ClearValue(IsOverflowHiddenProperty);
        base.ClearContainerForItemOverride(element);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _itemsPresenter?.ApplyTemplate();
        var panel = _itemsPresenter?.Panel;

        if (Orientation != Orientation.Horizontal
            || !IsOverflowEnabled
            || !double.IsFinite(availableSize.Width)
            || panel is null
            || panel.Children.Count == 0)
        {
            SetOverflowState(panel, int.MaxValue, hasOverflow: false);
            return base.MeasureOverride(availableSize);
        }

        var innerHeight = Math.Max(
            0,
            availableSize.Height - BorderThickness.Top - BorderThickness.Bottom - Padding.Top - Padding.Bottom);
        var childConstraint = new Size(double.PositiveInfinity, innerHeight);
        var spacing = Spacing;
        var totalWidth = 0.0;
        var logicalVisibleCount = 0;

        for (var i = 0; i < panel.Children.Count; i++)
        {
            var child = panel.Children[i];
            if (!child.IsVisible)
            {
                continue;
            }

            child.Measure(childConstraint);
            totalWidth += child.DesiredSize.Width + (logicalVisibleCount > 0 ? spacing : 0.0);
            logicalVisibleCount++;
        }

        var availWidth = Math.Max(
            0,
            availableSize.Width - BorderThickness.Left - BorderThickness.Right - Padding.Left - Padding.Right);
        if (logicalVisibleCount == 0 || totalWidth <= availWidth + 0.5)
        {
            SetOverflowState(panel, panel.Children.Count, hasOverflow: false);
            return base.MeasureOverride(availableSize);
        }

        var overflowReserve = 26.0;
        if (_overflowButton is not null)
        {
            var minWidth = _overflowButton.MinWidth;
            var margin = _overflowButton.Margin;
            if (minWidth > 0)
            {
                overflowReserve = minWidth + margin.Left + margin.Right;
            }
        }

        var budget = Math.Max(0, availWidth - overflowReserve);
        var used = 0.0;
        var fittedCount = 0;
        var overflowStartIndex = panel.Children.Count;

        for (var i = 0; i < panel.Children.Count; i++)
        {
            var child = panel.Children[i];
            if (!child.IsVisible)
            {
                continue;
            }

            var next = used + child.DesiredSize.Width + (fittedCount > 0 ? spacing : 0.0);
            if (next <= budget + 0.5)
            {
                used = next;
                fittedCount++;
            }
            else
            {
                overflowStartIndex = i;
                break;
            }
        }

        SetOverflowState(panel, overflowStartIndex, hasOverflow: overflowStartIndex < panel.Children.Count);
        return base.MeasureOverride(availableSize);
    }

    private void SetOverflowState(Panel? panel, int overflowStartIndex, bool hasOverflow)
    {
        _overflowStartIndex = overflowStartIndex;
        var panelChanged = false;

        if (panel is not null)
        {
            for (var i = 0; i < panel.Children.Count; i++)
            {
                var child = panel.Children[i];
                var shouldOverflowHide = child.IsVisible && i >= overflowStartIndex;
                if (GetIsOverflowHidden(child) != shouldOverflowHide)
                {
                    SetIsOverflowHidden(child, shouldOverflowHide);
                    panelChanged = true;
                }
            }

            if (panelChanged)
            {
                panel.InvalidateMeasure();
            }
        }

        if (HasOverflow != hasOverflow)
        {
            PseudoClasses.Set(":has-overflow", hasOverflow);
        }
    }

    private void SyncOrientation()
    {
        PseudoClasses.Set(":vertical", Orientation == Orientation.Vertical);
        if (_itemsPresenter?.Panel is not null)
        {
            foreach (var child in _itemsPresenter.Panel.Children)
            {
                if (child is ToolBarSeparator sep)
                {
                    sep.Orientation = Orientation;
                }
            }
        }

        InvalidateMeasure();
    }

    private void OnOverflowButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_overflowButton is null || _itemsPresenter?.Panel is not { } panel)
        {
            return;
        }

        var flyout = new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            VerticalOffset = 2,
        };
        for (var i = _overflowStartIndex; i < panel.Children.Count; i++)
        {
            var child = panel.Children[i];
            if (!child.IsVisible || !GetIsOverflowHidden(child))
            {
                continue;
            }

            if (child is ToolBarSeparator)
            {
                if (flyout.Items.Count > 0 && flyout.Items[^1] is not Separator)
                {
                    flyout.Items.Add(new Separator());
                }

                continue;
            }

            if (child is Button btn)
            {
                var label = ToolTip.GetTip(btn)?.ToString()
                    ?? AutomationProperties.GetName(btn)
                    ?? btn.Content?.ToString()
                    ?? "Action";
                var menuItem = new MenuItem
                {
                    Header = label,
                    Command = btn.Command,
                    CommandParameter = btn.CommandParameter,
                    IsEnabled = btn.IsEnabled,
                };
                if (btn is ToggleButton tb)
                {
                    menuItem.ToggleType = MenuItemToggleType.CheckBox;
                    menuItem.IsChecked = tb.IsChecked == true;
                    menuItem.Click += (_, _) => tb.IsChecked = !(tb.IsChecked == true);
                }

                flyout.Items.Add(menuItem);
            }
        }

        if (flyout.Items.Count > 0 && flyout.Items[^1] is Separator)
        {
            flyout.Items.RemoveAt(flyout.Items.Count - 1);
        }

        if (flyout.Items.Count > 0)
        {
            flyout.ShowAt(_overflowButton);
        }
    }
}
