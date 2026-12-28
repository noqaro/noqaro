using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Noqaro.Jewel.Controls;

/// <summary>
/// Owns all transient subscriptions and timers for a single open GotIt presentation,
/// guaranteeing atomic cleanup on <see cref="Dispose"/>.
/// </summary>
internal sealed class GotItSession : IDisposable
{
    private readonly Control _target;
    private readonly GotItTooltipPresenter _presenter;
    private readonly Popup _popup;
    private readonly bool _closeOnTargetClick;
    private readonly bool _closeOnOutsideClick;
    private readonly Func<KeyEventArgs, bool>? _previewKeyHandler;
    private readonly Action<GotItCloseReason> _requestClose;
    private readonly Action _onPositionChanged;

    private TopLevel? _hostTopLevel;
    private PopupRoot? _popupRoot;
    private DispatcherTimer? _timeoutTimer;
    private bool _pendingTargetPress;
    private bool _disposed;

    public GotItSession(
        Control target,
        GotItTooltipPresenter presenter,
        Popup popup,
        bool closeOnTargetClick,
        bool closeOnOutsideClick,
        TimeSpan? timeout,
        Func<KeyEventArgs, bool>? previewKeyHandler,
        Action<GotItCloseReason> requestClose,
        Action onPositionChanged)
    {
        _target = target;
        _presenter = presenter;
        _popup = popup;
        _closeOnTargetClick = closeOnTargetClick;
        _closeOnOutsideClick = closeOnOutsideClick;
        _previewKeyHandler = previewKeyHandler;
        _requestClose = requestClose;
        _onPositionChanged = onPositionChanged;

        _popup.KeyDown += OnKeyDown;
        _presenter.KeyDown += OnKeyDown;
        _presenter.LayoutUpdated += OnPresenterLayoutUpdated;

        _target.KeyDown += OnKeyDown;
        _target.AddHandler(InputElement.PointerPressedEvent, OnTargetPointerPressed, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        _target.AddHandler(InputElement.PointerReleasedEvent, OnTargetPointerReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);

        if (TopLevel.GetTopLevel(_target) is { } hostTopLevel)
        {
            _hostTopLevel = hostTopLevel;
            hostTopLevel.AddHandler(InputElement.PointerPressedEvent, OnHostPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            hostTopLevel.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel | RoutingStrategies.Bubble);
        }

        if (TopLevel.GetTopLevel(_presenter) is PopupRoot popupRoot)
        {
            _popupRoot = popupRoot;
            popupRoot.PositionChanged += OnPopupRootPositionChanged;
        }

        if (timeout is { TotalMilliseconds: > 0 } duration && duration < TimeSpan.MaxValue)
        {
            _timeoutTimer = new DispatcherTimer { Interval = duration };
            _timeoutTimer.Tick += OnTimeoutTick;
            _timeoutTimer.Start();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_timeoutTimer is not null)
        {
            _timeoutTimer.Tick -= OnTimeoutTick;
            _timeoutTimer.Stop();
            _timeoutTimer = null;
        }

        _popup.KeyDown -= OnKeyDown;
        _presenter.KeyDown -= OnKeyDown;
        _presenter.LayoutUpdated -= OnPresenterLayoutUpdated;

        _target.KeyDown -= OnKeyDown;
        _target.RemoveHandler(InputElement.PointerPressedEvent, OnTargetPointerPressed);
        _target.RemoveHandler(InputElement.PointerReleasedEvent, OnTargetPointerReleased);

        if (_hostTopLevel is not null)
        {
            _hostTopLevel.RemoveHandler(InputElement.PointerPressedEvent, OnHostPointerPressed);
            _hostTopLevel.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
            _hostTopLevel = null;
        }

        if (_popupRoot is not null)
        {
            _popupRoot.PositionChanged -= OnPopupRootPositionChanged;
            _popupRoot = null;
        }
    }

    private void OnPresenterLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            _onPositionChanged();
        }
    }

    private void OnPopupRootPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (!_disposed)
        {
            _onPositionChanged();
        }
    }

    private void OnTimeoutTick(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            _requestClose(GotItCloseReason.Timeout);
        }
    }

    private void OnTargetPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_disposed && _closeOnTargetClick)
        {
            _pendingTargetPress = true;
        }
    }

    private void OnTargetPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_disposed || !_pendingTargetPress || !_closeOnTargetClick)
        {
            return;
        }

        _pendingTargetPress = false;
        // Post at Background priority so Target's native Click / Command executes before closing.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed)
            {
                _requestClose(GotItCloseReason.TargetClicked);
            }
        }, DispatcherPriority.Background);
    }

    private void OnHostPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_disposed || !_closeOnOutsideClick)
        {
            return;
        }

        if (e.Source is Visual v)
        {
            if (ReferenceEquals(v, _presenter)
                || _presenter.IsVisualAncestorOf(v)
                || (v is ILogical l && _presenter.IsLogicalAncestorOf(l)))
            {
                return;
            }

            if (ReferenceEquals(v, _target) || _target.IsVisualAncestorOf(v))
            {
                return;
            }
        }

        _requestClose(GotItCloseReason.Dismissed);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_disposed || e.Handled)
        {
            return;
        }

        if (_previewKeyHandler is not null && _previewKeyHandler(e))
        {
            return;
        }

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            _requestClose(GotItCloseReason.Dismissed);
            e.Handled = true;
        }
    }
}
