using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Noqaro.Workbench.Features.Notifications;

public partial class ToastHost : UserControl
{
    private bool _pointerInside;
    private bool _focusInside;

    public ToastHost()
    {
        InitializeComponent();
    }

    private void OnRegionPointerEntered(object? sender, PointerEventArgs e)
    {
        if (!_pointerInside)
        {
            _pointerInside = true;
            (DataContext as NotificationCenterViewModel)?.AcquirePauseHold();
        }
    }

    private void OnRegionPointerExited(object? sender, PointerEventArgs e)
    {
        if (_pointerInside)
        {
            _pointerInside = false;
            (DataContext as NotificationCenterViewModel)?.ReleasePauseHold();
        }
    }

    private void OnRegionGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (!_focusInside)
        {
            _focusInside = true;
            (DataContext as NotificationCenterViewModel)?.AcquirePauseHold();
        }
    }

    private void OnRegionLostFocus(object? sender, RoutedEventArgs e)
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager.GetFocusedElement() as Control;
        if (focused is not null && this.IsVisualAncestorOf(focused))
            return;

        if (_focusInside)
        {
            _focusInside = false;
            (DataContext as NotificationCenterViewModel)?.ReleasePauseHold();
        }
    }
}
