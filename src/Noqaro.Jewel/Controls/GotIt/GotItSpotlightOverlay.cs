using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Noqaro.Jewel.Themes;

namespace Noqaro.Jewel.Controls;

internal readonly record struct SpotlightHole(Rect Bounds, double Radius)
{
    public bool IsValid => Bounds.Width > 0 && Bounds.Height > 0;

    public double EffectiveRadius =>
        Math.Max(0, Math.Min(Radius, Math.Min(Bounds.Width * 0.5, Bounds.Height * 0.5)));

    public bool IsCloseTo(SpotlightHole other) =>
        Math.Abs(Bounds.X - other.Bounds.X) < 0.25
        && Math.Abs(Bounds.Y - other.Bounds.Y) < 0.25
        && Math.Abs(Bounds.Width - other.Bounds.Width) < 0.25
        && Math.Abs(Bounds.Height - other.Bounds.Height) < 0.25
        && Math.Abs(Radius - other.Radius) < 0.25;

    public static SpotlightHole Lerp(SpotlightHole a, SpotlightHole b, double t) => new(
        new Rect(
            a.Bounds.X + ((b.Bounds.X - a.Bounds.X) * t),
            a.Bounds.Y + ((b.Bounds.Y - a.Bounds.Y) * t),
            a.Bounds.Width + ((b.Bounds.Width - a.Bounds.Width) * t),
            a.Bounds.Height + ((b.Bounds.Height - a.Bounds.Height) * t)),
        a.Radius + ((b.Radius - a.Radius) * t));
}

internal sealed class GotItSpotlightOverlay : Control, ICustomHitTest
{
    private const double MorphDurationMs = 185.0;
    private const double PulseDurationMs = 1550.0;

    private AdornerLayer? _adornerLayer;
    private Control? _scopeRoot;
    private Control? _target;
    private GotItHighlightMode _mode = GotItHighlightMode.None;
    private GotItVariant _variant = GotItVariant.Default;
    private double _backdropRadius;

    private SpotlightHole _startHole;
    private SpotlightHole _goalHole;
    private SpotlightHole _currentHole;
    private bool _inViewport = true;

    private IImmutableSolidColorBrush? _scrimBrush;
    private Color _ringColor;
    private IPen? _ringPen;
    private IPen? _haloPen;

    private DispatcherTimer? _timer;
    private long _morphStart;
    private long _pulseStart;
    private bool _isMorphing;
    private double _pulseProgress = -1;

    public Action? BackdropPressed { get; set; }

    public Rect CurrentHoleRect => _currentHole.Bounds;

    public double CurrentHoleRadius => _currentHole.Radius;

    public static GotItHighlightMode ResolveEffectiveMode(GotItHighlightMode mode, GotItVariant variant) =>
        mode == GotItHighlightMode.Auto
            ? (variant == GotItVariant.Tour ? GotItHighlightMode.Spotlight : GotItHighlightMode.Pulse)
            : mode;

    public bool AttachOrTransition(
        Control target,
        GotItHighlightMode mode,
        GotItVariant variant,
        double scrimOpacity,
        bool animateMorph)
    {
        var resolved = ResolveEffectiveMode(mode, variant);
        if (resolved == GotItHighlightMode.None || AdornerLayer.GetAdornerLayer(target) is not { } layer)
        {
            Detach();
            return false;
        }

        var scopeRoot = ResolveScopeRoot(target, layer);
        var layerChanged = !ReferenceEquals(_adornerLayer, layer) || !ReferenceEquals(_scopeRoot, scopeRoot);
        if (layerChanged)
        {
            Detach();
            _adornerLayer = layer;
            _scopeRoot = scopeRoot;
            _backdropRadius = TopLevel.GetTopLevel(target) is PopupRoot && !ReferenceEquals(scopeRoot, layer)
                ? GotItAssist.ResolveBaseCornerRadius(scopeRoot)
                : 0.0;

            AdornerLayer.SetAdornedElement(this, scopeRoot);
            AdornerLayer.SetIsClipEnabled(this, false);
            layer.Children.Add(this);
            layer.LayoutUpdated += OnLayerLayoutUpdated;
            _currentHole = default;
        }

        _target = target;
        _mode = resolved;
        _variant = variant;
        IsHitTestVisible = resolved == GotItHighlightMode.Spotlight;
        RebuildCachedBrushes(scrimOpacity);

        if (TryMeasureHole(out var next, out _inViewport))
        {
            if (_currentHole.IsValid && animateMorph && !layerChanged)
            {
                _startHole = _currentHole;
                _goalHole = next;
                _morphStart = Stopwatch.GetTimestamp();
                _isMorphing = true;
            }
            else
            {
                _currentHole = _goalHole = _startHole = next;
                _isMorphing = false;
            }
        }

        _pulseProgress = resolved == GotItHighlightMode.Pulse ? 0 : -1;
        if (_pulseProgress >= 0)
        {
            _pulseStart = Stopwatch.GetTimestamp();
        }

        SyncTimer();
        InvalidateVisual();
        return true;
    }

    public void Detach()
    {
        StopTimer();
        _isMorphing = false;
        _pulseProgress = -1;
        _currentHole = default;
        _target = null;

        if (_adornerLayer is not null)
        {
            _adornerLayer.LayoutUpdated -= OnLayerLayoutUpdated;
            _adornerLayer.Children.Remove(this);
            _adornerLayer = null;
        }

        _scopeRoot = null;
    }

    public bool HitTest(Point point) =>
        _mode == GotItHighlightMode.Spotlight
        && _currentHole.IsValid
        && new Rect(Bounds.Size).Contains(point)
        && !(_inViewport && _currentHole.Bounds.Contains(point));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_mode == GotItHighlightMode.Spotlight)
        {
            e.Handled = true;
            BackdropPressed?.Invoke();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (!_currentHole.IsValid || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var r = _currentHole.EffectiveRadius;

        if (_mode == GotItHighlightMode.Spotlight && _scrimBrush is not null)
        {
            var outerR = Math.Max(0, _backdropRadius);
            var outer = new RectangleGeometry(new Rect(Bounds.Size), outerR, outerR);
            Geometry scrimGeo = _inViewport
                ? new CombinedGeometry(GeometryCombineMode.Exclude, outer, new RectangleGeometry(_currentHole.Bounds, r, r))
                : outer;
            context.DrawGeometry(_scrimBrush, null, scrimGeo);
        }

        if (!_inViewport)
        {
            return;
        }

        const double haloExpand = 2.5;
        var haloRect = _currentHole.Bounds.Inflate(haloExpand);
        var haloR = Math.Min(r + haloExpand, Math.Min(haloRect.Width * 0.5, haloRect.Height * 0.5));
        context.DrawRectangle(null, _haloPen, haloRect, haloR, haloR);
        context.DrawRectangle(null, _ringPen, _currentHole.Bounds, r, r);

        if (_pulseProgress is >= 0 and < 1.0)
        {
            var ease = 1.0 - Math.Pow(1.0 - ((_pulseProgress * 2.0) % 1.0), 2.4);
            var expand = 1.0 + (7.5 * ease);
            var alpha = (byte)Math.Clamp(Math.Round((1.0 - ease) * 185.0), 0, 255);
            if (alpha > 2)
            {
                var pr = _currentHole.Bounds.Inflate(expand);
                var rad = Math.Min(r + expand, Math.Min(pr.Width * 0.5, pr.Height * 0.5));
                var pen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(alpha, _ringColor.R, _ringColor.G, _ringColor.B)), 2.0);
                context.DrawRectangle(null, pen, pr, rad, rad);
            }
        }
    }

    private void RebuildCachedBrushes(double scrimOpacity)
    {
        var alpha = (byte)Math.Clamp(Math.Round(Math.Clamp(scrimOpacity, 0, 0.9) * 255.0), 0, 255);
        _scrimBrush = alpha > 0 ? new ImmutableSolidColorBrush(Color.FromArgb(alpha, 0, 0, 0)) : null;

        var ringKey = _variant == GotItVariant.Tour ? "JewelGotItTourRingBrush" : "JewelGotItRingBrush";
        _ringColor = (this.TryFindJewelBrush(ringKey) as ISolidColorBrush)?.Color
            ?? (_variant == GotItVariant.Tour ? Color.Parse("#FF588CF3") : Color.Parse("#FF3574F0"));

        _ringPen = new ImmutablePen(new ImmutableSolidColorBrush(_ringColor), 2.0);
        _haloPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(56, _ringColor.R, _ringColor.G, _ringColor.B)), 3.0);
    }

    private static Control ResolveScopeRoot(Control target, AdornerLayer layer)
    {
        if (TopLevel.GetTopLevel(target) is PopupRoot { Presenter.Child: Control popupCard }
            && (ReferenceEquals(popupCard, target) || popupCard.IsVisualAncestorOf(target)))
        {
            return popupCard;
        }

        return layer.FindAncestorOfType<VisualLayerManager>() is { Child: Control root } ? root : layer;
    }

    private bool TryMeasureHole(out SpotlightHole hole, out bool inViewport)
    {
        hole = default;
        inViewport = false;

        if (_target is null || _scopeRoot is null || !_target.IsEffectivelyVisible)
        {
            return false;
        }

        var tl = _target.TranslatePoint(default, _scopeRoot);
        var br = _target.TranslatePoint(new Point(_target.Bounds.Width, _target.Bounds.Height), _scopeRoot);
        if (tl is null || br is null)
        {
            return false;
        }

        var raw = new Rect(tl.Value, br.Value);
        if (raw.Width <= 0 || raw.Height <= 0)
        {
            return false;
        }

        inViewport = IsWithinScrollViewers(_target);
        var pad = GotItAssist.GetHighlightPadding(_target);
        var avgPad = Math.Max(0, (pad.Left + pad.Top + pad.Right + pad.Bottom) * 0.25);
        hole = new SpotlightHole(raw.Inflate(pad), GotItAssist.ComputeConcentricRadius(GotItAssist.ResolveBaseCornerRadius(_target), avgPad));
        return true;
    }

    private static bool IsWithinScrollViewers(Control target)
    {
        for (Visual? cur = target.GetVisualParent(); cur is not null; cur = cur.GetVisualParent())
        {
            if (cur is ScrollViewer sv)
            {
                var pt = target.TranslatePoint(default, sv);
                if (pt is null || !new Rect(sv.Bounds.Size).Intersects(new Rect(pt.Value, target.Bounds.Size)))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private void OnLayerLayoutUpdated(object? sender, EventArgs e)
    {
        if (_target is null || _scopeRoot is null)
        {
            return;
        }

        if (!TryMeasureHole(out var next, out var inViewport))
        {
            if (_inViewport)
            {
                _inViewport = false;
                InvalidateVisual();
            }

            return;
        }

        _goalHole = next;
        if (!_isMorphing && (!_currentHole.IsCloseTo(next) || _inViewport != inViewport))
        {
            _currentHole = next;
            _inViewport = inViewport;
            InvalidateVisual();
        }
        else
        {
            _inViewport = inViewport;
        }
    }

    private void SyncTimer()
    {
        if (_isMorphing || _pulseProgress >= 0)
        {
            _timer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, OnTick);
            _timer.Start();
        }
        else
        {
            StopTimer();
        }
    }

    private void StopTimer()
    {
        if (_timer is not null)
        {
            _timer.Stop();
            _timer = null;
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();

        if (_isMorphing)
        {
            var t = Math.Clamp(Stopwatch.GetElapsedTime(_morphStart, now).TotalMilliseconds / MorphDurationMs, 0, 1);
            _currentHole = SpotlightHole.Lerp(_startHole, _goalHole, 1.0 - Math.Pow(1.0 - t, 3.0));
            if (t >= 1.0)
            {
                _currentHole = _goalHole;
                _isMorphing = false;
            }
        }

        if (_pulseProgress >= 0)
        {
            _pulseProgress = Stopwatch.GetElapsedTime(_pulseStart, now).TotalMilliseconds / PulseDurationMs;
            if (_pulseProgress >= 1.0)
            {
                _pulseProgress = -1;
            }
        }

        if (!_isMorphing && _pulseProgress < 0)
        {
            StopTimer();
        }

        InvalidateVisual();
    }
}
