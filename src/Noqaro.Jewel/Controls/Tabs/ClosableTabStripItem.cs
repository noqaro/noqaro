using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

/// <summary>
/// Tab strip item supporting icon, dirty indicator, pin state, hover/selected close button, and middle-click close.
/// </summary>
[TemplatePart("PART_LayoutRoot", typeof(Border))]
[TemplatePart("PART_TabIconKey", typeof(Icon))]
[TemplatePart("PART_IconVisual", typeof(ContentPresenter))]
[TemplatePart("PART_ContentPresenter", typeof(ContentPresenter))]
[TemplatePart("PART_StateArea", typeof(Panel))]
[TemplatePart("PART_DirtyDot", typeof(Ellipse))]
[TemplatePart("PART_PinIcon", typeof(Icon))]
[TemplatePart("PART_CloseButton", typeof(Button))]
[TemplatePart("PART_SelectedPipe", typeof(Border))]
[PseudoClasses(":closable", ":pinned", ":dirty", ":editor", ":active")]
public class ClosableTabStripItem : TabStripItem
{
    public static readonly StyledProperty<IconKey?> IconKeyProperty =
        AvaloniaProperty.Register<ClosableTabStripItem, IconKey?>(nameof(IconKey));

    public static readonly StyledProperty<bool> IsClosableProperty =
        AvaloniaProperty.Register<ClosableTabStripItem, bool>(nameof(IsClosable), defaultValue: true);

    public static readonly StyledProperty<bool> IsPinnedProperty =
        AvaloniaProperty.Register<ClosableTabStripItem, bool>(nameof(IsPinned));

    public static readonly StyledProperty<bool> IsDirtyProperty =
        AvaloniaProperty.Register<ClosableTabStripItem, bool>(nameof(IsDirty));

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<ClosableTabStripItem, bool>(nameof(IsActive), defaultValue: true);

    public static readonly StyledProperty<TabVariant> VariantProperty =
        AvaloniaProperty.Register<ClosableTabStripItem, TabVariant>(nameof(Variant), TabVariant.Default);

    public static readonly StyledProperty<ICommand?> CloseCommandProperty =
        AvaloniaProperty.Register<ClosableTabStripItem, ICommand?>(nameof(CloseCommand));

    public static readonly StyledProperty<object?> CloseCommandParameterProperty =
        AvaloniaProperty.Register<ClosableTabStripItem, object?>(nameof(CloseCommandParameter));

    public static readonly RoutedEvent<TabClosingEventArgs> ClosingEvent =
        RoutedEvent.Register<ClosableTabStripItem, TabClosingEventArgs>(nameof(Closing), RoutingStrategies.Bubble);

    public static readonly RoutedEvent<RoutedEventArgs> ClosedEvent =
        RoutedEvent.Register<ClosableTabStripItem, RoutedEventArgs>(nameof(Closed), RoutingStrategies.Bubble);

    private Button? _closeButton;

    static ClosableTabStripItem()
    {
        IsClosableProperty.Changed.AddClassHandler<ClosableTabStripItem>((x, _) => x.UpdatePseudoClasses());
        IsPinnedProperty.Changed.AddClassHandler<ClosableTabStripItem>((x, _) => x.UpdatePseudoClasses());
        IsDirtyProperty.Changed.AddClassHandler<ClosableTabStripItem>((x, _) => x.UpdatePseudoClasses());
        IsActiveProperty.Changed.AddClassHandler<ClosableTabStripItem>((x, _) => x.UpdatePseudoClasses());
        VariantProperty.Changed.AddClassHandler<ClosableTabStripItem>((x, _) => x.UpdatePseudoClasses());
    }

    public ClosableTabStripItem() => UpdatePseudoClasses();

    protected override Type StyleKeyOverride => typeof(ClosableTabStripItem);

    public event EventHandler<TabClosingEventArgs>? Closing
    {
        add => AddHandler(ClosingEvent, value);
        remove => RemoveHandler(ClosingEvent, value);
    }

    public event EventHandler<RoutedEventArgs>? Closed
    {
        add => AddHandler(ClosedEvent, value);
        remove => RemoveHandler(ClosedEvent, value);
    }

    public IconKey? IconKey { get => GetValue(IconKeyProperty); set => SetValue(IconKeyProperty, value); }
    public bool IsClosable { get => GetValue(IsClosableProperty); set => SetValue(IsClosableProperty, value); }
    public bool IsPinned { get => GetValue(IsPinnedProperty); set => SetValue(IsPinnedProperty, value); }
    public bool IsDirty { get => GetValue(IsDirtyProperty); set => SetValue(IsDirtyProperty, value); }
    public bool IsActive { get => GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    public TabVariant Variant { get => GetValue(VariantProperty); set => SetValue(VariantProperty, value); }
    public ICommand? CloseCommand { get => GetValue(CloseCommandProperty); set => SetValue(CloseCommandProperty, value); }
    public object? CloseCommandParameter { get => GetValue(CloseCommandParameterProperty); set => SetValue(CloseCommandParameterProperty, value); }

    public bool RequestClose() =>
        ClosableTabBehavior.RequestClose(this, IsClosable, IsPinned, ClosingEvent, ClosedEvent, CloseCommand, CloseCommandParameter);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _closeButton = ClosableTabBehavior.RebindCloseButton(_closeButton, e, OnCloseButtonClick);
        UpdatePseudoClasses();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        ClosableTabBehavior.HandleMiddleClick(e, IsClosable, IsPinned, RequestClose);
    }

    private void OnCloseButtonClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        RequestClose();
    }

    private void UpdatePseudoClasses() =>
        ClosableTabBehavior.SyncPseudoClasses(PseudoClasses, IsClosable, IsPinned, IsDirty, IsActive, Variant);
}
