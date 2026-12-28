using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_PinButton", typeof(ToggleIconActionButton))]
public class JewelPopup : ContentControl
{
    private TopLevel? _attachedTopLevel;

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<JewelPopup, string?>(nameof(Title));

    public static readonly StyledProperty<object?> HeaderContentProperty =
        AvaloniaProperty.Register<JewelPopup, object?>(nameof(HeaderContent));

    public static readonly StyledProperty<string?> AdTextProperty =
        PopupContainer.AdTextProperty.AddOwner<JewelPopup>();

    public static readonly StyledProperty<object?> AdContentProperty =
        PopupContainer.AdContentProperty.AddOwner<JewelPopup>();

    public static readonly StyledProperty<bool> HasShadowProperty =
        PopupContainer.HasShadowProperty.AddOwner<JewelPopup>();

    public static readonly StyledProperty<bool> CanPinProperty =
        AvaloniaProperty.Register<JewelPopup, bool>(nameof(CanPin), false);

    public static readonly StyledProperty<bool> IsPinnedProperty =
        AvaloniaProperty.Register<JewelPopup, bool>(nameof(IsPinned), false);

    public static readonly StyledProperty<bool> IsOpenProperty =
        AvaloniaProperty.Register<JewelPopup, bool>(nameof(IsOpen), false);

    public static readonly StyledProperty<bool> CloseOnEscapeProperty =
        AvaloniaProperty.Register<JewelPopup, bool>(nameof(CloseOnEscape), true);

    public static readonly StyledProperty<bool> CloseOnOutsideClickProperty =
        AvaloniaProperty.Register<JewelPopup, bool>(nameof(CloseOnOutsideClick), true);

    static JewelPopup()
    {
        IsVisibleProperty.OverrideDefaultValue<JewelPopup>(false);
        IsOpenProperty.Changed.AddClassHandler<JewelPopup>((p, e) =>
        {
            var isOpen = e.GetNewValue<bool>();
            p.IsVisible = isOpen;
            p.UpdateTopLevelSubscription();
            if (isOpen)
            {
                p.Opened?.Invoke(p, EventArgs.Empty);
            }
            else
            {
                p.Closed?.Invoke(p, EventArgs.Empty);
            }
        });
    }

    protected override Type StyleKeyOverride => typeof(JewelPopup);

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public object? HeaderContent
    {
        get => GetValue(HeaderContentProperty);
        set => SetValue(HeaderContentProperty, value);
    }

    public string? AdText
    {
        get => GetValue(AdTextProperty);
        set => SetValue(AdTextProperty, value);
    }

    public object? AdContent
    {
        get => GetValue(AdContentProperty);
        set => SetValue(AdContentProperty, value);
    }

    public bool HasShadow
    {
        get => GetValue(HasShadowProperty);
        set => SetValue(HasShadowProperty, value);
    }

    public bool CanPin
    {
        get => GetValue(CanPinProperty);
        set => SetValue(CanPinProperty, value);
    }

    public bool IsPinned
    {
        get => GetValue(IsPinnedProperty);
        set => SetValue(IsPinnedProperty, value);
    }

    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public bool CloseOnEscape
    {
        get => GetValue(CloseOnEscapeProperty);
        set => SetValue(CloseOnEscapeProperty, value);
    }

    public bool CloseOnOutsideClick
    {
        get => GetValue(CloseOnOutsideClickProperty);
        set => SetValue(CloseOnOutsideClickProperty, value);
    }

    public event EventHandler? Opened;
    public event EventHandler? Closed;

    public void RequestLightDismiss()
    {
        if (CloseOnOutsideClick && !IsPinned && IsOpen)
        {
            IsOpen = false;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateTopLevelSubscription();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachTopLevelSubscription();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && CloseOnEscape && e.Key == Key.Escape && IsOpen)
        {
            IsOpen = false;
            e.Handled = true;
        }
    }

    private void UpdateTopLevelSubscription()
    {
        if (!IsOpen)
        {
            DetachTopLevelSubscription();
            return;
        }

        var topLevel = TopLevel.GetTopLevel(this);
        if (ReferenceEquals(_attachedTopLevel, topLevel))
        {
            return;
        }

        DetachTopLevelSubscription();
        if (topLevel is not null)
        {
            _attachedTopLevel = topLevel;
            topLevel.AddHandler(PointerPressedEvent, OnTopLevelPointerPressed, RoutingStrategies.Tunnel);
            topLevel.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
        }
    }

    private void DetachTopLevelSubscription()
    {
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.RemoveHandler(PointerPressedEvent, OnTopLevelPointerPressed);
            _attachedTopLevel.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
            _attachedTopLevel = null;
        }
    }

    private void OnTopLevelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsOpen || !CloseOnOutsideClick || IsPinned)
        {
            return;
        }

        var isVisible = _attachedTopLevel is { IsVisible: true } ? IsEffectivelyVisible : IsVisible;
        if (!isVisible)
        {
            return;
        }

        if (e.Source is Visual v &&
            (ReferenceEquals(v, this) ||
             this.IsVisualAncestorOf(v) ||
             (v is ILogical l && this.IsLogicalAncestorOf(l))))
        {
            return;
        }

        RequestLightDismiss();
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !CloseOnEscape || e.Key != Key.Escape || !IsOpen)
        {
            return;
        }

        var isVisible = _attachedTopLevel is { IsVisible: true } ? IsEffectivelyVisible : IsVisible;
        if (!isVisible)
        {
            return;
        }

        IsOpen = false;
        e.Handled = true;
    }
}
