using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Noqaro.Jewel.Themes;

namespace Noqaro.Jewel.Controls;

public class CircularProgressSpinner : Control
{
    private static readonly double[] SpokeAlphas = [1.0, 0.93, 0.78, 0.69, 0.62, 0.48, 0.38, 0.0];

    public static readonly StyledProperty<SpinnerSize> SizeVariantProperty =
        AvaloniaProperty.Register<CircularProgressSpinner, SpinnerSize>(nameof(SizeVariant), SpinnerSize.Small);

    public static readonly StyledProperty<Color?> SpinnerColorProperty =
        AvaloniaProperty.Register<CircularProgressSpinner, Color?>(nameof(SpinnerColor));

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<CircularProgressSpinner, bool>(nameof(IsActive), defaultValue: true);

    private DispatcherTimer? _timer;
    private int _stepIndex;
    private bool _isAttached;
    private Color _cachedBaseColor;
    private ImmutableSolidColorBrush?[]? _cachedBrushes;

    static CircularProgressSpinner()
    {
        AffectsMeasure<CircularProgressSpinner>(SizeVariantProperty);
        AffectsRender<CircularProgressSpinner>(SizeVariantProperty, SpinnerColorProperty, IsActiveProperty);
        IsActiveProperty.Changed.AddClassHandler<CircularProgressSpinner>((s, _) => s.UpdateTimerState());
    }

    public SpinnerSize SizeVariant
    {
        get => GetValue(SizeVariantProperty);
        set => SetValue(SizeVariantProperty, value);
    }

    public Color? SpinnerColor
    {
        get => GetValue(SpinnerColorProperty);
        set => SetValue(SpinnerColorProperty, value);
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        ActualThemeVariantChanged += OnThemeChanged;
        UpdateTimerState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        ActualThemeVariantChanged -= OnThemeChanged;
        StopTimer();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override Size MeasureOverride(Size availableSize)
    {
        var d = (double)(int)SizeVariant;
        var w = double.IsNaN(Width) ? d : Width;
        var h = double.IsNaN(Height) ? d : Height;
        return new Size(w, h);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var d = Math.Min(Bounds.Width, Bounds.Height);
        if (d <= 0)
        {
            return;
        }

        var baseColor = SpinnerColor
            ?? this.TryFindJewelColor("JewelSpinnerColor")
            ?? Color.FromRgb(0x6F, 0x73, 0x7A);

        var brushes = GetOrCreateBrushes(baseColor);

        var cx = Bounds.Width * 0.5;
        var cy = Bounds.Height * 0.5;
        var spokeWidth = d * (2.0 / 16.0);
        var spokeHeight = d * (4.0 / 16.0);
        var spokeRadius = d * (1.0 / 16.0);
        var spokeTop = (Bounds.Height - d) * 0.5 + (d * (1.0 / 16.0));
        var spokeRect = new Rect(cx - (spokeWidth * 0.5), spokeTop, spokeWidth, spokeHeight);

        for (var i = 0; i < 8; i++)
        {
            var alphaIdx = (8 + _stepIndex - i) % 8;
            var brush = brushes[alphaIdx];
            if (brush is null)
            {
                continue;
            }

            var angleRad = i * (Math.PI / 4.0);
            var matrix = Matrix.CreateTranslation(-cx, -cy)
                * Matrix.CreateRotation(angleRad)
                * Matrix.CreateTranslation(cx, cy);

            using (context.PushTransform(matrix))
            {
                context.DrawRectangle(brush, null, spokeRect, spokeRadius, spokeRadius);
            }
        }
    }

    private ImmutableSolidColorBrush?[] GetOrCreateBrushes(Color baseColor)
    {
        if (_cachedBrushes is not null && _cachedBaseColor == baseColor)
        {
            return _cachedBrushes;
        }

        var brushes = new ImmutableSolidColorBrush?[8];
        for (var i = 0; i < 8; i++)
        {
            var alpha = (byte)Math.Round(baseColor.A * SpokeAlphas[i]);
            brushes[i] = alpha > 0
                ? new ImmutableSolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B))
                : null;
        }

        _cachedBaseColor = baseColor;
        _cachedBrushes = brushes;
        return brushes;
    }

    private void UpdateTimerState()
    {
        if (_isAttached && IsActive)
        {
            if (_timer is null)
            {
                _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(125), DispatcherPriority.Render, OnTick);
            }

            _timer.Start();
        }
        else
        {
            StopTimer();
        }
    }

    private void StopTimer() => _timer?.Stop();

    private void OnTick(object? sender, EventArgs e)
    {
        _stepIndex = (_stepIndex + 1) % 8;
        InvalidateVisual();
    }
}
