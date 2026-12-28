using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Noqaro.Controls.Markdown;

public sealed class MarkdownImageViewport : Control
{
    private const double MinZoom = 0.25;
    private const double MaxZoom = 4.0;
    private const double FitPadding = 56;

    private readonly Bitmap _bitmap;
    private readonly AnimatedBitmap? _animated;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private DispatcherTimer? _timer;

    private double _zoom = 1.0;
    private bool _isFitMode = true;
    private Vector _pan;
    private bool _isPanning;
    private Point _panStartPointer;
    private Vector _panStartOffset;

    internal MarkdownImageViewport(Bitmap bitmap, AnimatedBitmap? animated)
    {
        _bitmap = bitmap;
        _animated = animated;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        ClipToBounds = true;
    }

    public event EventHandler? ZoomChanged;
    public event EventHandler? BackdropClicked;

    public double EffectiveZoom => _isFitMode ? ComputeFitZoom() : _zoom;
    public bool CanZoomIn => EffectiveZoom < MaxZoom - 0.001;
    public bool CanZoomOut => EffectiveZoom > MinZoom + 0.001;

    public void ZoomIn() => StepZoom(1.25);
    public void ZoomOut() => StepZoom(1.0 / 1.25);

    public void ResetToFit()
    {
        _isFitMode = true;
        _pan = default;
        NotifyZoomChanged();
        InvalidateVisual();
    }

    public void SetActualSize()
    {
        _isFitMode = false;
        _zoom = 1.0;
        _pan = default;
        NotifyZoomChanged();
        InvalidateVisual();
    }

    public void ToggleFitOrActual()
    {
        if (_isFitMode)
            SetActualSize();
        else
            ResetToFit();
    }

    public void StopAnimation()
    {
        _timer?.Stop();
        _timer = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty && _isFitMode)
            NotifyZoomChanged();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopAnimation();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        Bitmap frame = _bitmap;
        if (_animated is { } anim)
        {
            frame = anim.GetFrameAt(_clock.ElapsedMilliseconds, out int delayMs);
            if (delayMs > 0)
                ScheduleTick(delayMs);
            else
                _timer?.Stop();
        }

        Rect dst = GetImageRect();
        var frameRect = dst.Inflate(6);
        context.DrawRectangle(
            new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            null,
            new RoundedRect(frameRect, 8));
        using var clip = context.PushClip(new RoundedRect(dst, 6));
        context.DrawImage(frame, dst);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Math.Abs(e.Delta.Y) < 0.001)
            return;

        StepZoom(e.Delta.Y > 0 ? 1.18 : 1.0 / 1.18);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        Point pos = e.GetPosition(this);
        if (!GetImageRect().Contains(pos))
        {
            BackdropClicked?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        if (e.ClickCount >= 2)
        {
            ToggleFitOrActual();
            e.Handled = true;
            return;
        }

        _isPanning = true;
        _panStartPointer = pos;
        _panStartOffset = _pan;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isPanning)
            return;

        Point pos = e.GetPosition(this);
        _pan = _panStartOffset + (pos - _panStartPointer);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isPanning)
        {
            _isPanning = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private void StepZoom(double factor)
    {
        double current = EffectiveZoom;
        _isFitMode = false;
        _zoom = Math.Clamp(current * factor, MinZoom, MaxZoom);
        NotifyZoomChanged();
        InvalidateVisual();
    }

    private double ComputeFitZoom()
    {
        double w = Bounds.Width > 0 ? Bounds.Width : 800;
        double h = Bounds.Height > 0 ? Bounds.Height : 600;
        double vw = Math.Max(120, w - FitPadding * 2);
        double vh = Math.Max(120, h - FitPadding * 2 - 44);
        double bw = Math.Max(1, _bitmap.PixelSize.Width);
        double bh = Math.Max(1, _bitmap.PixelSize.Height);
        return Math.Clamp(Math.Min(vw / bw, vh / bh), MinZoom, 1.0);
    }

    private Rect GetImageRect()
    {
        double scale = EffectiveZoom;
        double w = _bitmap.PixelSize.Width * scale;
        double h = _bitmap.PixelSize.Height * scale;
        double x = (Bounds.Width - w) / 2.0 + _pan.X;
        double y = (Bounds.Height - h) / 2.0 - 16 + _pan.Y;
        return new Rect(x, y, w, h);
    }

    private void NotifyZoomChanged() => ZoomChanged?.Invoke(this, EventArgs.Empty);

    private void ScheduleTick(int delayMs)
    {
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Render);
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                InvalidateVisual();
            };
        }
        else
        {
            _timer.Stop();
        }

        _timer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _timer.Start();
    }
}
