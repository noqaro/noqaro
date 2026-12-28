using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Noqaro.Jewel.Icons;
using Noqaro.Jewel.Primitives;

namespace Noqaro.Jewel.Controls;

[TemplatePart("PART_TitleBarScope", typeof(ThemeVariantScope))]
[TemplatePart("PART_TitleBarDragArea", typeof(Border))]
[TemplatePart("PART_MinimizeButton", typeof(Button))]
[TemplatePart("PART_MaximizeButton", typeof(Button))]
[TemplatePart("PART_CloseButton", typeof(Button))]
[PseudoClasses(":maximized", ":window-inactive", ":win10-border")]
public class DecoratedWindow : Window
{
    public static IconKey MinimizeCaptionIcon => AllIconsKeys.Windows.Minimize;
    public static IconKey MinimizeInactiveCaptionIcon => AllIconsKeys.Windows.MinimizeInactive;
    public static IconKey MaximizeCaptionIcon => AllIconsKeys.Windows.Maximize;
    public static IconKey MaximizeInactiveCaptionIcon => AllIconsKeys.Windows.MaximizeInactive;
    public static IconKey RestoreCaptionIcon => AllIconsKeys.Windows.Restore;
    public static IconKey RestoreInactiveCaptionIcon => AllIconsKeys.Windows.RestoreInactive;
    public static IconKey CloseCaptionIcon => AllIconsKeys.Windows.Close;
    public static IconKey CloseInactiveCaptionIcon => AllIconsKeys.Windows.CloseInactive;

    public static readonly StyledProperty<object?> TitleBarLeftContentProperty =
        AvaloniaProperty.Register<DecoratedWindow, object?>(nameof(TitleBarLeftContent));

    public static readonly StyledProperty<object?> TitleBarCenterContentProperty =
        AvaloniaProperty.Register<DecoratedWindow, object?>(nameof(TitleBarCenterContent));

    public static readonly StyledProperty<HorizontalAlignment> TitleBarCenterHorizontalAlignmentProperty =
        AvaloniaProperty.Register<DecoratedWindow, HorizontalAlignment>(nameof(TitleBarCenterHorizontalAlignment), HorizontalAlignment.Center);

    public static readonly StyledProperty<object?> TitleBarRightContentProperty =
        AvaloniaProperty.Register<DecoratedWindow, object?>(nameof(TitleBarRightContent));

    public static readonly StyledProperty<double> TitleBarHeightProperty =
        AvaloniaProperty.Register<DecoratedWindow, double>(nameof(TitleBarHeight), 40.0);

    public static readonly StyledProperty<TitleBarMode> TitleBarModeProperty =
        AvaloniaProperty.Register<DecoratedWindow, TitleBarMode>(nameof(TitleBarMode), TitleBarMode.DarkHeader);

    public static readonly StyledProperty<Color?> TitleBarGradientStartColorProperty =
        AvaloniaProperty.Register<DecoratedWindow, Color?>(nameof(TitleBarGradientStartColor));

    public static readonly DirectProperty<DecoratedWindow, IBrush?> TitleBarGradientBrushProperty =
        AvaloniaProperty.RegisterDirect<DecoratedWindow, IBrush?>(
            nameof(TitleBarGradientBrush),
            o => o.TitleBarGradientBrush);

    public static readonly StyledProperty<bool> IsMinimizeButtonVisibleProperty =
        AvaloniaProperty.Register<DecoratedWindow, bool>(nameof(IsMinimizeButtonVisible), true);

    public static readonly StyledProperty<bool> IsMaximizeButtonVisibleProperty =
        AvaloniaProperty.Register<DecoratedWindow, bool>(nameof(IsMaximizeButtonVisible), true);

    public static readonly StyledProperty<bool> IsCloseButtonVisibleProperty =
        AvaloniaProperty.Register<DecoratedWindow, bool>(nameof(IsCloseButtonVisible), true);

    public static readonly StyledProperty<bool> CanDragMoveProperty =
        AvaloniaProperty.Register<DecoratedWindow, bool>(nameof(CanDragMove), true);

    public static readonly StyledProperty<Control?> FooterContentProperty =
        AvaloniaProperty.Register<DecoratedWindow, Control?>(nameof(FooterContent));

    public static readonly StyledProperty<object?> WatermarkContentProperty =
        AvaloniaProperty.Register<DecoratedWindow, object?>(nameof(WatermarkContent));

    public static readonly StyledProperty<object?> OverlayContentProperty =
        AvaloniaProperty.Register<DecoratedWindow, object?>(nameof(OverlayContent));

    public static readonly StyledProperty<bool> IsTitleVisibleProperty =
        AvaloniaProperty.Register<DecoratedWindow, bool>(nameof(IsTitleVisible), true);

    private ThemeVariantScope? _titleBarScope;
    private Border? _dragArea;
    private Button? _minimizeButton;
    private Button? _maximizeButton;
    private Button? _closeButton;
    private IBrush? _titleBarGradientBrush;
    private bool _hasFittedToScreen;
    private bool _closeConfirmed;
    private bool _isConfirmingClose;

    static DecoratedWindow()
    {
        TitleBarHeightProperty.Changed.AddClassHandler<DecoratedWindow>((w, e) =>
            w.ExtendClientAreaTitleBarHeightHint = e.GetNewValue<double>());
        TitleBarModeProperty.Changed.AddClassHandler<DecoratedWindow>((w, _) => w.SyncTitleBarTheme());
        TitleBarGradientStartColorProperty.Changed.AddClassHandler<DecoratedWindow>((w, _) => w.RebuildGradientBrush());
        CanDragMoveProperty.Changed.AddClassHandler<DecoratedWindow>((w, _) => w.SyncDragAreaElementRole());
        WindowStateProperty.Changed.AddClassHandler<DecoratedWindow>((w, _) => w.UpdateWindowPseudoClasses());
    }

    public DecoratedWindow()
    {
        WindowDecorations = WindowDecorations.BorderOnly;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = TitleBarHeight;
        WindowActivationScope.AttachWindow(this);
        Activated += (_, _) => UpdateWindowPseudoClasses();
        Deactivated += (_, _) => UpdateWindowPseudoClasses();
        ActualThemeVariantChanged += (_, _) => SyncTitleBarTheme();
        Opened += OnFirstOpened;
        RebuildGradientBrush();
    }

    protected override Type StyleKeyOverride => typeof(DecoratedWindow);

    public object? TitleBarLeftContent
    {
        get => GetValue(TitleBarLeftContentProperty);
        set => SetValue(TitleBarLeftContentProperty, value);
    }

    public object? TitleBarCenterContent
    {
        get => GetValue(TitleBarCenterContentProperty);
        set => SetValue(TitleBarCenterContentProperty, value);
    }

    public HorizontalAlignment TitleBarCenterHorizontalAlignment
    {
        get => GetValue(TitleBarCenterHorizontalAlignmentProperty);
        set => SetValue(TitleBarCenterHorizontalAlignmentProperty, value);
    }

    public object? TitleBarRightContent
    {
        get => GetValue(TitleBarRightContentProperty);
        set => SetValue(TitleBarRightContentProperty, value);
    }

    public double TitleBarHeight
    {
        get => GetValue(TitleBarHeightProperty);
        set => SetValue(TitleBarHeightProperty, value);
    }

    public TitleBarMode TitleBarMode
    {
        get => GetValue(TitleBarModeProperty);
        set => SetValue(TitleBarModeProperty, value);
    }

    public bool IsTitleVisible
    {
        get => GetValue(IsTitleVisibleProperty);
        set => SetValue(IsTitleVisibleProperty, value);
    }

    public Color? TitleBarGradientStartColor
    {
        get => GetValue(TitleBarGradientStartColorProperty);
        set => SetValue(TitleBarGradientStartColorProperty, value);
    }

    public IBrush? TitleBarGradientBrush => _titleBarGradientBrush;

    public bool IsMinimizeButtonVisible
    {
        get => GetValue(IsMinimizeButtonVisibleProperty);
        set => SetValue(IsMinimizeButtonVisibleProperty, value);
    }

    public bool IsMaximizeButtonVisible
    {
        get => GetValue(IsMaximizeButtonVisibleProperty);
        set => SetValue(IsMaximizeButtonVisibleProperty, value);
    }

    public bool IsCloseButtonVisible
    {
        get => GetValue(IsCloseButtonVisibleProperty);
        set => SetValue(IsCloseButtonVisibleProperty, value);
    }

    public bool CanDragMove
    {
        get => GetValue(CanDragMoveProperty);
        set => SetValue(CanDragMoveProperty, value);
    }

    public Control? FooterContent
    {
        get => GetValue(FooterContentProperty);
        set => SetValue(FooterContentProperty, value);
    }

    public object? WatermarkContent
    {
        get => GetValue(WatermarkContentProperty);
        set => SetValue(WatermarkContentProperty, value);
    }

    public object? OverlayContent
    {
        get => GetValue(OverlayContentProperty);
        set => SetValue(OverlayContentProperty, value);
    }

    public Func<Task<bool>>? ClosingGuard { get; set; }

    protected virtual Task<bool> CanCloseAsync() => ClosingGuard?.Invoke() ?? Task.FromResult(true);

    protected virtual void OnCloseButtonClick() => Close();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_closeConfirmed)
        {
            _closeConfirmed = false;
            base.OnClosing(e);
            return;
        }

        if (_isConfirmingClose)
        {
            e.Cancel = true;
            base.OnClosing(e);
            return;
        }

        Task<bool> canClose = CanCloseAsync();

        if (canClose.IsCompletedSuccessfully)
        {
            if (!canClose.Result)
            {
                e.Cancel = true;
            }

            base.OnClosing(e);
            return;
        }

        if (canClose.IsCanceled)
        {
            e.Cancel = true;
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        base.OnClosing(e);

        _ = ConfirmCloseAsync(canClose);
    }

    private async Task ConfirmCloseAsync(Task<bool> canClose)
    {
        _isConfirmingClose = true;
        var confirmed = false;
        try
        {
            confirmed = await canClose;
        }
        catch (OperationCanceledException)
        {
            confirmed = false;
        }
        finally
        {
            _isConfirmingClose = false;
        }

        if (confirmed)
        {
            _closeConfirmed = true;
            Close();
        }
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_dragArea is not null)
        {
            _dragArea.PointerPressed -= OnTitleBarPointerPressed;
            _dragArea.DoubleTapped -= OnTitleBarDoubleTapped;
        }

        if (_minimizeButton is not null)
        {
            _minimizeButton.Click -= OnMinimizeClick;
        }

        if (_maximizeButton is not null)
        {
            _maximizeButton.Click -= OnMaximizeClick;
        }

        if (_closeButton is not null)
        {
            _closeButton.Click -= OnCloseClick;
        }

        base.OnApplyTemplate(e);

        _titleBarScope = e.NameScope.Find<ThemeVariantScope>("PART_TitleBarScope");
        _dragArea = e.NameScope.Find<Border>("PART_TitleBarDragArea");
        _minimizeButton = e.NameScope.Find<Button>("PART_MinimizeButton");
        _maximizeButton = e.NameScope.Find<Button>("PART_MaximizeButton");
        _closeButton = e.NameScope.Find<Button>("PART_CloseButton");

        if (_dragArea is not null)
        {
            _dragArea.PointerPressed += OnTitleBarPointerPressed;
            _dragArea.DoubleTapped += OnTitleBarDoubleTapped;
        }

        if (_minimizeButton is not null)
        {
            _minimizeButton.Click += OnMinimizeClick;
        }

        if (_maximizeButton is not null)
        {
            _maximizeButton.Click += OnMaximizeClick;
        }

        if (_closeButton is not null)
        {
            _closeButton.Click += OnCloseClick;
        }

        SyncDragAreaElementRole();
        SyncTitleBarTheme();
        UpdateWindowPseudoClasses();
    }

    private void OnFirstOpened(object? sender, EventArgs e)
    {
        if (_hasFittedToScreen || WindowState != WindowState.Normal)
        {
            return;
        }

        _hasFittedToScreen = true;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null)
        {
            return;
        }

        var scaling = RenderScaling > 0 ? RenderScaling : 1.0;
        var workW = screen.WorkingArea.Width / scaling;
        var workH = screen.WorkingArea.Height / scaling;
        if (workW > 200 && Width > workW)
        {
            Width = Math.Floor(workW * 0.96);
        }

        if (workH > 200 && Height > workH)
        {
            Height = Math.Floor(workH * 0.96);
        }
    }

    private bool UsesNativeWin32CaptionHitTest =>
        OperatingSystem.IsWindows()
        && ExtendClientAreaToDecorationsHint
        && WindowDecorations != WindowDecorations.None
        && string.Equals(TryGetPlatformHandle()?.HandleDescriptor, "HWND", StringComparison.Ordinal);

    private void SyncDragAreaElementRole()
    {
        if (_dragArea is null)
        {
            return;
        }

        WindowDecorationProperties.SetElementRole(
            _dragArea,
            CanDragMove ? WindowDecorationsElementRole.TitleBar : WindowDecorationsElementRole.None);
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || !CanDragMove || UsesNativeWin32CaptionHitTest)
        {
            return;
        }

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Handled || UsesNativeWin32CaptionHitTest)
        {
            return;
        }

        if (CanDragMove && CanResize)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object? sender, RoutedEventArgs e)
    {
        if (CanResize)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => OnCloseButtonClick();

    private void SyncTitleBarTheme()
    {
        if (_titleBarScope is null)
        {
            return;
        }

        _titleBarScope.RequestedThemeVariant = TitleBarMode switch
        {
            TitleBarMode.DarkHeader => ThemeVariant.Dark,
            TitleBarMode.LightHeader => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
    }

    private void RebuildGradientBrush()
    {
        IBrush? next = null;
        if (TitleBarGradientStartColor is { } c && c.A > 0)
        {
            next = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb((byte)Math.Round(c.A * 0.40), c.R, c.G, c.B), 0.0),
                    new GradientStop(c, 0.32),
                    new GradientStop(Color.FromArgb((byte)Math.Round(c.A * 0.45), c.R, c.G, c.B), 0.65),
                    new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1.0),
                },
            };
        }

        SetAndRaise(TitleBarGradientBrushProperty, ref _titleBarGradientBrush, next);
    }

    private void UpdateWindowPseudoClasses()
    {
        PseudoClasses.Set(":maximized", WindowState == WindowState.Maximized);
        PseudoClasses.Set(":window-inactive", !IsActive);
        var isWin10Legacy = OperatingSystem.IsWindows() && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        PseudoClasses.Set(":win10-border", isWin10Legacy && WindowState != WindowState.Maximized);
    }
}
