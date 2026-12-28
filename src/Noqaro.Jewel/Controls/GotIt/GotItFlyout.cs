using System.ComponentModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Noqaro.Jewel.Icons;

namespace Noqaro.Jewel.Controls;

public class GotItFlyout : PopupFlyoutBase
{
    public static readonly StyledProperty<GotItVariant> VariantProperty =
        GotItTooltipPresenter.VariantProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<string?> StepTextProperty =
        GotItTooltipPresenter.StepTextProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<IconKey?> IconKeyProperty =
        GotItTooltipPresenter.IconKeyProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<string?> HeaderProperty =
        GotItTooltipPresenter.HeaderProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<string?> TextProperty =
        GotItTooltipPresenter.TextProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<object?> BodyContentProperty =
        GotItTooltipPresenter.BodyContentProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<object?> ImageContentProperty =
        GotItTooltipPresenter.ImageContentProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<string?> LinkTextProperty =
        GotItTooltipPresenter.LinkTextProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<Uri?> LinkUriProperty =
        GotItTooltipPresenter.LinkUriProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<bool> IsExternalLinkProperty =
        GotItTooltipPresenter.IsExternalLinkProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<string> ButtonTextProperty =
        GotItTooltipPresenter.ButtonTextProperty.AddOwner<GotItFlyout>(new StyledPropertyMetadata<string>("Got It"));
    public static readonly StyledProperty<string?> SecondaryButtonTextProperty =
        GotItTooltipPresenter.SecondaryButtonTextProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<ICommand?> GotItCommandProperty =
        GotItTooltipPresenter.GotItCommandProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<ICommand?> SecondaryCommandProperty =
        GotItTooltipPresenter.SecondaryCommandProperty.AddOwner<GotItFlyout>();

    public static readonly StyledProperty<GotItPlacement> BalloonPlacementProperty =
        AvaloniaProperty.Register<GotItFlyout, GotItPlacement>(nameof(BalloonPlacement), GotItPlacement.Auto);
    public static readonly StyledProperty<bool> AutoTrackArrowProperty =
        AvaloniaProperty.Register<GotItFlyout, bool>(nameof(AutoTrackArrow), true);
    public static readonly StyledProperty<double> ArrowAlignmentRatioProperty =
        GotItTooltipPresenter.ArrowAlignmentRatioProperty.AddOwner<GotItFlyout>(new StyledPropertyMetadata<double>(0.5));
    public static readonly StyledProperty<double> ArrowOffsetProperty =
        GotItTooltipPresenter.ArrowOffsetProperty.AddOwner<GotItFlyout>();
    public static readonly StyledProperty<GotItHighlightMode> HighlightModeProperty =
        AvaloniaProperty.Register<GotItFlyout, GotItHighlightMode>(nameof(HighlightMode), GotItHighlightMode.Auto);
    public static readonly StyledProperty<double> ScrimOpacityProperty =
        AvaloniaProperty.Register<GotItFlyout, double>(nameof(ScrimOpacity), 0.32);
    public static readonly StyledProperty<bool> CloseOnTargetClickProperty =
        AvaloniaProperty.Register<GotItFlyout, bool>(nameof(CloseOnTargetClick), true);
    public static readonly StyledProperty<bool?> CloseOnOutsideClickProperty =
        AvaloniaProperty.Register<GotItFlyout, bool?>(nameof(CloseOnOutsideClick));
    public static readonly StyledProperty<TimeSpan?> TimeoutProperty =
        AvaloniaProperty.Register<GotItFlyout, TimeSpan?>(nameof(Timeout));

    private GotItTooltipPresenter? _presenter;
    private GotItSession? _session;
    private GotItSpotlightOverlay? _ownedOverlay;
    private GotItSpotlightOverlay? _sharedOverlay;
    private bool _animateOverlayOnOpen;
    private Func<KeyEventArgs, bool>? _previewKeyHandler;
    private bool _isVerticalPlacement = true;
    private GotItCloseReason? _pendingCloseReason;
    private TaskCompletionSource<GotItCloseReason>? _showTcs;

    static GotItFlyout()
    {
        BalloonPlacementProperty.Changed.AddClassHandler<GotItFlyout>((f, _) => f.SyncPlacement());
        TimeoutProperty.Changed.AddClassHandler<GotItFlyout>((f, _) => f.SyncTimeout());
        HighlightModeProperty.Changed.AddClassHandler<GotItFlyout>((f, _) => { f.SyncPlacement(); f.SyncOverlay(false); });
        VariantProperty.Changed.AddClassHandler<GotItFlyout>((f, _) => { f.SyncPlacement(); f.SyncOverlay(false); });
        ScrimOpacityProperty.Changed.AddClassHandler<GotItFlyout>((f, _) => f.SyncOverlay(false));
    }

    public GotItFlyout()
    {
        ShowMode = FlyoutShowMode.Standard;
        SyncPlacement();
    }

    public event EventHandler<RoutedEventArgs>? GotItClicked;
    public event EventHandler<RoutedEventArgs>? SecondaryClicked;
    public event EventHandler<RoutedEventArgs>? LinkClicked;
    public event EventHandler<GotItClosedEventArgs>? ClosedWithReason;

    public GotItCloseReason LastCloseReason { get; private set; } = GotItCloseReason.Dismissed;

    public GotItVariant Variant { get => GetValue(VariantProperty); set => SetValue(VariantProperty, value); }
    public string? StepText { get => GetValue(StepTextProperty); set => SetValue(StepTextProperty, value); }
    public IconKey? IconKey { get => GetValue(IconKeyProperty); set => SetValue(IconKeyProperty, value); }
    public string? Header { get => GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public object? BodyContent { get => GetValue(BodyContentProperty); set => SetValue(BodyContentProperty, value); }
    public object? ImageContent { get => GetValue(ImageContentProperty); set => SetValue(ImageContentProperty, value); }
    public string? LinkText { get => GetValue(LinkTextProperty); set => SetValue(LinkTextProperty, value); }
    public Uri? LinkUri { get => GetValue(LinkUriProperty); set => SetValue(LinkUriProperty, value); }
    public bool IsExternalLink { get => GetValue(IsExternalLinkProperty); set => SetValue(IsExternalLinkProperty, value); }
    public string ButtonText { get => GetValue(ButtonTextProperty); set => SetValue(ButtonTextProperty, value); }
    public string? SecondaryButtonText { get => GetValue(SecondaryButtonTextProperty); set => SetValue(SecondaryButtonTextProperty, value); }
    public ICommand? GotItCommand { get => GetValue(GotItCommandProperty); set => SetValue(GotItCommandProperty, value); }
    public ICommand? SecondaryCommand { get => GetValue(SecondaryCommandProperty); set => SetValue(SecondaryCommandProperty, value); }
    public GotItPlacement BalloonPlacement { get => GetValue(BalloonPlacementProperty); set => SetValue(BalloonPlacementProperty, value); }
    public bool AutoTrackArrow { get => GetValue(AutoTrackArrowProperty); set => SetValue(AutoTrackArrowProperty, value); }
    public double ArrowAlignmentRatio { get => GetValue(ArrowAlignmentRatioProperty); set => SetValue(ArrowAlignmentRatioProperty, value); }
    public double ArrowOffset { get => GetValue(ArrowOffsetProperty); set => SetValue(ArrowOffsetProperty, value); }
    public GotItHighlightMode HighlightMode { get => GetValue(HighlightModeProperty); set => SetValue(HighlightModeProperty, value); }
    public double ScrimOpacity { get => GetValue(ScrimOpacityProperty); set => SetValue(ScrimOpacityProperty, value); }
    public bool CloseOnTargetClick { get => GetValue(CloseOnTargetClickProperty); set => SetValue(CloseOnTargetClickProperty, value); }
    public bool? CloseOnOutsideClick { get => GetValue(CloseOnOutsideClickProperty); set => SetValue(CloseOnOutsideClickProperty, value); }
    public TimeSpan? Timeout { get => GetValue(TimeoutProperty); set => SetValue(TimeoutProperty, value); }

    public Task<GotItCloseReason> ShowAsync(Control placementTarget, CancellationToken cancellationToken = default) =>
        ShowSessionAsync(placementTarget, sharedOverlay: null, animateMorph: false, focusPrimary: false, previewKeyHandler: null, cancellationToken);

    internal async Task<GotItCloseReason> ShowSessionAsync(
        Control placementTarget,
        GotItSpotlightOverlay? sharedOverlay,
        bool animateMorph,
        bool focusPrimary,
        Func<KeyEventArgs, bool>? previewKeyHandler,
        CancellationToken cancellationToken)
    {
        _showTcs?.TrySetResult(GotItCloseReason.Dismissed);
        var tcs = new TaskCompletionSource<GotItCloseReason>();
        _showTcs = tcs;
        _sharedOverlay = sharedOverlay;
        _animateOverlayOnOpen = animateMorph;
        _previewKeyHandler = previewKeyHandler;

        await using var reg = cancellationToken.Register(() =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_showTcs, tcs) && IsOpen)
                {
                    CloseWithReason(GotItCloseReason.Dismissed);
                }
                else
                {
                    tcs.TrySetResult(GotItCloseReason.Dismissed);
                }
            });
        });

        ShowAt(placementTarget);
        if (!IsOpen)
        {
            _showTcs = null;
            return LastCloseReason;
        }

        if (focusPrimary)
        {
            Dispatcher.UIThread.Post(() => _presenter?.FocusPrimaryButton(), DispatcherPriority.Input);
        }

        return await tcs.Task;
    }

    public void CloseWithReason(GotItCloseReason reason)
    {
        _pendingCloseReason = reason;
        if (IsOpen)
        {
            Hide();
        }
        else
        {
            LastCloseReason = reason;
            _pendingCloseReason = null;
            _showTcs?.TrySetResult(reason);
            _showTcs = null;
        }
    }

    protected override Control CreatePresenter()
    {
        if (_presenter is not null)
        {
            _presenter.GotItClicked -= OnPresenterGotItClicked;
            _presenter.SecondaryClicked -= OnPresenterSecondaryClicked;
            _presenter.LinkClicked -= OnPresenterLinkClicked;
        }

        var presenter = new GotItTooltipPresenter
        {
            [!GotItTooltipPresenter.VariantProperty] = this[!VariantProperty],
            [!GotItTooltipPresenter.StepTextProperty] = this[!StepTextProperty],
            [!GotItTooltipPresenter.IconKeyProperty] = this[!IconKeyProperty],
            [!GotItTooltipPresenter.HeaderProperty] = this[!HeaderProperty],
            [!GotItTooltipPresenter.TextProperty] = this[!TextProperty],
            [!GotItTooltipPresenter.BodyContentProperty] = this[!BodyContentProperty],
            [!GotItTooltipPresenter.ImageContentProperty] = this[!ImageContentProperty],
            [!GotItTooltipPresenter.LinkTextProperty] = this[!LinkTextProperty],
            [!GotItTooltipPresenter.LinkUriProperty] = this[!LinkUriProperty],
            [!GotItTooltipPresenter.IsExternalLinkProperty] = this[!IsExternalLinkProperty],
            [!GotItTooltipPresenter.ButtonTextProperty] = this[!ButtonTextProperty],
            [!GotItTooltipPresenter.SecondaryButtonTextProperty] = this[!SecondaryButtonTextProperty],
            [!GotItTooltipPresenter.GotItCommandProperty] = this[!GotItCommandProperty],
            [!GotItTooltipPresenter.SecondaryCommandProperty] = this[!SecondaryCommandProperty],
            ArrowAlignmentRatio = ArrowAlignmentRatio,
            ArrowOffset = ArrowOffset,
        };

        presenter.GotItClicked += OnPresenterGotItClicked;
        presenter.SecondaryClicked += OnPresenterSecondaryClicked;
        presenter.LinkClicked += OnPresenterLinkClicked;

        _presenter = presenter;
        SyncPlacement();
        SyncTimeout();
        return presenter;
    }

    protected override void OnOpening(CancelEventArgs args)
    {
        _pendingCloseReason = null;
        Popup.IsLightDismissEnabled = false;
        Popup.WindowManagerAddShadowHint = false;

        if (Target is not null)
        {
            TopLevel.GetTopLevel(Target)?.UpdateLayout();
        }

        SyncPlacement();
        SyncTimeout();
        base.OnOpening(args);
    }

    protected override void OnOpened()
    {
        base.OnOpened();

        _session?.Dispose();
        if (Target is not null && _presenter is not null)
        {
            _session = new GotItSession(
                Target,
                _presenter,
                Popup,
                CloseOnTargetClick,
                CloseOnOutsideClick ?? (Variant != GotItVariant.Tour),
                Timeout,
                _previewKeyHandler,
                CloseWithReason,
                UpdateTrackedArrow);
        }

        SyncOverlay(_animateOverlayOnOpen);
        UpdateTrackedArrow();
    }

    protected override void OnClosed()
    {
        _session?.Dispose();
        _session = null;
        _previewKeyHandler = null;

        if (_sharedOverlay is null && _ownedOverlay is not null)
        {
            _ownedOverlay.Detach();
            _ownedOverlay = null;
        }

        _sharedOverlay = null;
        _animateOverlayOnOpen = false;

        var reason = _pendingCloseReason ?? GotItCloseReason.Dismissed;
        _pendingCloseReason = null;
        LastCloseReason = reason;

        base.OnClosed();

        ClosedWithReason?.Invoke(this, new GotItClosedEventArgs(reason));
        var tcs = _showTcs;
        _showTcs = null;
        tcs?.TrySetResult(reason);
    }

    private void SyncOverlay(bool animateMorph)
    {
        if (!IsOpen || Target is not { } target)
        {
            return;
        }

        var overlay = _sharedOverlay ?? (_ownedOverlay ??= new GotItSpotlightOverlay());
        overlay.BackdropPressed = () =>
        {
            if (CloseOnOutsideClick ?? (Variant != GotItVariant.Tour))
            {
                CloseWithReason(GotItCloseReason.Dismissed);
            }
        };
        overlay.AttachOrTransition(target, HighlightMode, Variant, ScrimOpacity, animateMorph);
    }

    private void SyncTimeout()
    {
        if (_presenter is not null)
        {
            _presenter.HasTimeout = Timeout is { TotalMilliseconds: > 0 } value && value < TimeSpan.MaxValue;
        }
    }

    private void SyncPlacement()
    {
        Rect? targetInHost = null;
        Size hostSize = default;
        if (Target is { } target && TopLevel.GetTopLevel(target) is { } host)
        {
            hostSize = host.ClientSize;
            if (target.TranslatePoint(default, host) is { } origin)
            {
                targetInHost = new Rect(origin, target.Bounds.Size);
            }
        }

        var hasHighlight = GotItSpotlightOverlay.ResolveEffectiveMode(HighlightMode, Variant) != GotItHighlightMode.None;
        var resolved = GotItPlacementMath.Resolve(BalloonPlacement, targetInHost, hostSize, AutoTrackArrow, hasHighlight);

        _isVerticalPlacement = resolved.IsVertical;
        Placement = resolved.Mode;
        HorizontalOffset = resolved.HorizontalOffset;
        VerticalOffset = resolved.VerticalOffset;

        if (_presenter is not null)
        {
            _presenter.ArrowDirection = resolved.Arrow;
            if (!AutoTrackArrow)
            {
                _presenter.ArrowAlignmentRatio = ArrowAlignmentRatio;
                _presenter.ArrowOffset = ArrowOffset;
            }
        }
    }

    private void UpdateTrackedArrow()
    {
        if (!AutoTrackArrow || _presenter is null || Target is not { } target)
        {
            return;
        }

        var size = _presenter.Bounds.Size;
        if (size.Width <= 1 || size.Height <= 1 || target.Bounds.Width <= 0 || target.Bounds.Height <= 0)
        {
            return;
        }

        var center = new Point(target.Bounds.Width * 0.5, target.Bounds.Height * 0.5);
        if (!TryProjectToPresenter(target, center, _presenter, out var localCenter))
        {
            return;
        }

        var update = GotItPlacementMath.ComputeArrow(localCenter, size, _isVerticalPlacement);
        if (_presenter.ArrowDirection != update.Arrow)
        {
            _presenter.ArrowDirection = update.Arrow;
        }

        if (Math.Abs(_presenter.ArrowAlignmentRatio - update.AlignmentRatio) > 0.005 || Math.Abs(_presenter.ArrowOffset) > 0.1)
        {
            _presenter.ArrowAlignmentRatio = update.AlignmentRatio;
            _presenter.ArrowOffset = 0;
        }
    }

    private static bool TryProjectToPresenter(Control target, Point targetPoint, Control presenter, out Point localPoint)
    {
        if (target.TranslatePoint(targetPoint, presenter) is { } translated)
        {
            localPoint = translated;
            return true;
        }

        if (TopLevel.GetTopLevel(target) is not null && TopLevel.GetTopLevel(presenter) is not null)
        {
            try
            {
                localPoint = presenter.PointToClient(target.PointToScreen(targetPoint));
                return true;
            }
            catch (InvalidOperationException)
            {
                // Platform backend does not support screen coordinate translation yet.
            }
        }

        localPoint = default;
        return false;
    }

    private void OnPresenterGotItClicked(object? sender, RoutedEventArgs e)
    {
        GotItClicked?.Invoke(this, e);
        CloseWithReason(GotItCloseReason.Acknowledged);
    }

    private void OnPresenterSecondaryClicked(object? sender, RoutedEventArgs e)
    {
        SecondaryClicked?.Invoke(this, e);
        CloseWithReason(GotItCloseReason.SecondaryAction);
    }

    private void OnPresenterLinkClicked(object? sender, RoutedEventArgs e) =>
        LinkClicked?.Invoke(this, e);
}
