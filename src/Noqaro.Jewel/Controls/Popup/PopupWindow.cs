using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Noqaro.Jewel.Controls;

/// <summary>
/// Chromeless, draggable, light-dismiss owned popup window with native OS rounded corners and drop shadow.
/// </summary>
public class PopupWindow : Window
{
    private static readonly Dictionary<string, PopupWindow> ActiveByGroup = [];

    private readonly TaskCompletionSource<object?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Window? _ownerWindow;
    private string? _groupKey;
    private bool _isClosing;
    private bool _userMoved;
    private object? _result;
    private JewelPopup? _hostedJewelPopup;
    private Action? _detachAnchorTracking;

    public PopupWindow()
    {
        WindowDecorations = WindowDecorations.BorderOnly;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 0;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Deactivated += OnWindowDeactivated;
        PointerPressed += OnWindowPointerPressed;
    }

    protected override Type StyleKeyOverride => typeof(PopupWindow);

    public bool CanDragMove { get; set; } = true;

    public bool CloseOnDeactivated { get; set; } = true;

    public bool CloseOnEscape { get; set; } = true;

    public bool ClosedByDeactivation { get; private set; }

    public Task<object?> CompletionTask => _completion.Task;

    public void Complete(object? result) => CloseCore(result, reactivateOwner: true);

    public void Dismiss() => CloseCore(null, reactivateOwner: true);

    private void CloseCore(object? result, bool reactivateOwner)
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        _result = result;

        if (reactivateOwner && _ownerWindow is { IsVisible: true })
        {
            Hide();
            _ownerWindow.Activate();
            Dispatcher.UIThread.Post(Close, DispatcherPriority.Background);
            return;
        }

        Close();
    }

    /// <summary>
    /// Shows this popup as a non-modal owned window that dismisses on owner focus activation without modal beeps.
    /// </summary>
    public void ShowOwned(Visual? owner = null, string? groupKey = null)
    {
        PrepareShow(groupKey);
        AttachHostedJewelPopup();

        var ownerWindow = ResolveOwnerWindow(owner);
        _ownerWindow = ownerWindow;
        if (ownerWindow is { IsVisible: true })
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Show(ownerWindow);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Show();
        }
    }

    /// <summary>
    /// Shows this popup as a non-modal owned window anchored inside the top edge of <paramref name="anchor"/>.
    /// </summary>
    public void ShowOwnedAnchored(
        Control anchor,
        Avalonia.Layout.HorizontalAlignment horizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
        double horizontalOffset = 0,
        double verticalOffset = 0,
        string? groupKey = null)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        PrepareShow(groupKey);
        AttachHostedJewelPopup();

        var ownerWindow = ResolveOwnerWindow(anchor);
        _ownerWindow = ownerWindow;

        if (ownerWindow is not { IsVisible: true })
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Show();
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        _userMoved = false;
        var initialSize = EstimateInitialSize(ownerWindow);
        Position = ComputeAnchoredPosition(anchor, ownerWindow, initialSize, horizontalAlignment, horizontalOffset, verticalOffset);

        void OnPopupPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (_userMoved || _isClosing)
                return;

            if (args.Property == ClientSizeProperty && ClientSize.Width > 0 && ClientSize.Height > 0)
            {
                Position = ComputeAnchoredPosition(anchor, ownerWindow, ClientSize, horizontalAlignment, horizontalOffset, verticalOffset);
            }
        }

        PropertyChanged += OnPopupPropertyChanged;
        _detachAnchorTracking = () => PropertyChanged -= OnPopupPropertyChanged;
        Show(ownerWindow);
    }

    private Size EstimateInitialSize(Window ownerWindow)
    {
        var maxW = ownerWindow.Bounds.Width > 0 ? ownerWindow.Bounds.Width : 800;
        var maxH = ownerWindow.Bounds.Height > 0 ? ownerWindow.Bounds.Height : 600;
        var constraint = new Size(maxW, maxH);

        if (Content is Control content)
        {
            content.Measure(constraint);
            var desired = content.DesiredSize;
            if (desired.Width > 0 && double.IsFinite(desired.Width) &&
                desired.Height > 0 && double.IsFinite(desired.Height))
            {
                return desired;
            }
        }

        if (ClientSize.Width > 0 && ClientSize.Height > 0)
            return ClientSize;

        return new Size(360, 240);
    }

    private void PrepareShow(string? groupKey)
    {
        if (!string.IsNullOrEmpty(groupKey))
        {
            if (ActiveByGroup.TryGetValue(groupKey, out var existing) && !ReferenceEquals(existing, this))
            {
                existing.CloseCore(null, reactivateOwner: false);
            }

            _groupKey = groupKey;
            ActiveByGroup[groupKey] = this;
        }
    }

    private void AttachHostedJewelPopup()
    {
        DetachHostedJewelPopup();
        if (Content is not JewelPopup jp)
            return;

        _hostedJewelPopup = jp;
        jp.BorderThickness = new Thickness(0);
        jp.CornerRadius = new CornerRadius(0);
        jp.HasShadow = false;
        jp.CloseOnOutsideClick = false;
        jp.CloseOnEscape = false;
        jp.IsOpen = true;
        CloseOnDeactivated = !jp.IsPinned;
        CloseOnEscape = !jp.IsPinned;
        jp.PropertyChanged += OnHostedJewelPopupPropertyChanged;
    }

    private void DetachHostedJewelPopup()
    {
        if (_hostedJewelPopup is null)
            return;

        _hostedJewelPopup.PropertyChanged -= OnHostedJewelPopupPropertyChanged;
        _hostedJewelPopup = null;
    }

    private void OnHostedJewelPopupPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is not JewelPopup jp)
            return;

        if (e.Property == JewelPopup.IsPinnedProperty)
        {
            CloseOnDeactivated = !jp.IsPinned;
            CloseOnEscape = !jp.IsPinned;
        }
        else if (e.Property == JewelPopup.IsOpenProperty && !jp.IsOpen && !_isClosing)
        {
            Dismiss();
        }
    }

    private static PixelPoint ComputeAnchoredPosition(
        Control anchor,
        Window ownerWindow,
        Size popupSize,
        Avalonia.Layout.HorizontalAlignment horizontalAlignment,
        double horizontalOffset,
        double verticalOffset)
    {
        var scale = ownerWindow.DesktopScaling;
        var widthPx = (int)Math.Round(popupSize.Width * scale);
        var heightPx = (int)Math.Round(popupSize.Height * scale);
        var offsetXPx = (int)Math.Round(horizontalOffset * scale);
        var offsetYPx = (int)Math.Round(verticalOffset * scale);

        var anchorTopLeft = anchor.PointToScreen(new Point(0, 0));
        var anchorTopRight = anchor.PointToScreen(new Point(anchor.Bounds.Width, 0));

        var x = horizontalAlignment switch
        {
            Avalonia.Layout.HorizontalAlignment.Left => anchorTopLeft.X + offsetXPx,
            Avalonia.Layout.HorizontalAlignment.Center => ((anchorTopLeft.X + anchorTopRight.X) / 2) - (widthPx / 2) + offsetXPx,
            _ => anchorTopRight.X - widthPx + offsetXPx
        };
        var y = anchorTopLeft.Y + offsetYPx;

        var screen = ownerWindow.Screens.ScreenFromVisual(anchor) ?? ownerWindow.Screens.ScreenFromWindow(ownerWindow);
        if (screen is not null)
        {
            var area = screen.WorkingArea;
            var maxX = Math.Max(area.X, area.Right - widthPx);
            var maxY = Math.Max(area.Y, area.Bottom - heightPx);
            x = Math.Clamp(x, area.X, maxX);
            y = Math.Clamp(y, area.Y, maxY);
        }

        return new PixelPoint(x, y);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && CloseOnEscape && e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            Dismiss();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        _detachAnchorTracking?.Invoke();
        _detachAnchorTracking = null;
        DetachHostedJewelPopup();
        Deactivated -= OnWindowDeactivated;
        PointerPressed -= OnWindowPointerPressed;

        if (_groupKey is not null &&
            ActiveByGroup.TryGetValue(_groupKey, out var current) &&
            ReferenceEquals(current, this))
        {
            ActiveByGroup.Remove(_groupKey);
        }

        _completion.TrySetResult(_result);
        base.OnClosed(e);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (CloseOnDeactivated && !_isClosing)
        {
            ClosedByDeactivation = true;
            // Defer Close() out of WM_ACTIVATE so Win32 finishes transferring foreground to the owner window first.
            Dispatcher.UIThread.Post(() => CloseCore(null, reactivateOwner: false), DispatcherPriority.Background);
        }
    }

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!CanDragMove || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.Source is Visual source && IsInteractiveControl(source))
        {
            return;
        }

        _userMoved = true;
        BeginMoveDrag(e);
    }

    private static bool IsInteractiveControl(Visual visual)
    {
        for (var current = visual; current is not null; current = current.GetVisualParent())
        {
            if (current is TextBox or Button or ListBoxItem or ScrollBar or ComboBox or CheckBox or RadioButton or Slider or NumericUpDown)
            {
                return true;
            }
        }

        return false;
    }

    internal static Window? ResolveOwnerWindow(Visual? owner)
    {
        if (owner is Window w)
        {
            return w;
        }

        if (owner is not null && GetTopLevel(owner) is Window top)
        {
            return top;
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            return desktop.Windows.FirstOrDefault(static win => win.IsActive && win.IsVisible) ?? desktop.MainWindow;
        }

        return null;
    }
}
