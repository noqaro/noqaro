using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Noqaro.Controls.Markdown;

internal sealed class MarkdownImageLightbox : Grid
{
    private readonly MarkdownImageViewport _viewport;
    private readonly Action _onClose;
    private readonly TextBlock _zoomLabel;

    public MarkdownImageLightbox(
        Bitmap bitmap,
        AnimatedBitmap? animated,
        string? title,
        Action onClose)
    {
        _onClose = onClose;

        Focusable = true;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Background = new SolidColorBrush(Color.FromArgb(212, 14, 15, 18));

        _viewport = new MarkdownImageViewport(bitmap, animated);
        _viewport.ZoomChanged += (_, _) => UpdateZoomLabel();
        _viewport.BackdropClicked += (_, _) => Close();
        Children.Add(_viewport);

        _zoomLabel = new TextBlock
        {
            Text = "100%",
            Foreground = Brushes.White,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MinWidth = 44,
            TextAlignment = TextAlignment.Center,
        };

        var controlsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                MakeButton("−", _viewport.ZoomOut),
                _zoomLabel,
                MakeButton("+", _viewport.ZoomIn),
                MakeButton("Fit", _viewport.ResetToFit),
                MakeButton("1:1", _viewport.SetActualSize),
                MakeButton("×", Close),
            },
        };

        var barStack = new StackPanel
        {
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(16, 0, 16, 20),
        };

        if (!string.IsNullOrWhiteSpace(title))
        {
            barStack.Children.Add(new TextBlock
            {
                Text = title,
                Foreground = new SolidColorBrush(Color.FromArgb(220, 240, 242, 246)),
                FontSize = 12.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 640,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        barStack.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(228, 30, 32, 38)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(8, 4),
            Child = controlsRow,
        });

        Children.Add(barStack);
    }

    public static MarkdownImageLightbox? TryShow(
        Visual anchor,
        Bitmap bitmap,
        AnimatedBitmap? animated,
        string? title,
        Action? onClosed = null)
    {
        var overlay = OverlayLayer.GetOverlayLayer(anchor);
        if (overlay is null)
            return null;

        MarkdownImageLightbox? lightbox = null;
        EventHandler<AvaloniaPropertyChangedEventArgs>? overlayBoundsHandler = null;

        lightbox = new MarkdownImageLightbox(bitmap, animated, title, () =>
        {
            if (overlayBoundsHandler is not null)
                overlay.PropertyChanged -= overlayBoundsHandler;
            if (lightbox is not null)
                overlay.Children.Remove(lightbox);
            onClosed?.Invoke();
        });

        Canvas.SetLeft(lightbox, 0);
        Canvas.SetTop(lightbox, 0);
        lightbox.SyncToOverlaySize(overlay.Bounds.Size);

        overlayBoundsHandler = (_, e) =>
        {
            if (e.Property == BoundsProperty)
                lightbox.SyncToOverlaySize(overlay.Bounds.Size);
        };
        overlay.PropertyChanged += overlayBoundsHandler;

        overlay.Children.Add(lightbox);
        Dispatcher.UIThread.Post(() => lightbox.Focus(), DispatcherPriority.Input);
        return lightbox;
    }

    public void Close()
    {
        _viewport.StopAnimation();
        _onClose();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _viewport.StopAnimation();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
            case Key.OemPlus:
            case Key.Add:
                _viewport.ZoomIn();
                e.Handled = true;
                break;
            case Key.OemMinus:
            case Key.Subtract:
                _viewport.ZoomOut();
                e.Handled = true;
                break;
            case Key.D0:
            case Key.NumPad0:
                _viewport.ResetToFit();
                e.Handled = true;
                break;
        }
    }

    private void SyncToOverlaySize(Size size)
    {
        if (size.Width > 0 && size.Height > 0)
        {
            Width = size.Width;
            Height = size.Height;
            UpdateZoomLabel();
            _viewport.InvalidateVisual();
        }
    }

    private void UpdateZoomLabel() =>
        _zoomLabel.Text = $"{(int)Math.Round(_viewport.EffectiveZoom * 100)}%";

    private static Button MakeButton(string text, Action onClick)
    {
        var btn = new Button
        {
            Content = text,
            Foreground = Brushes.White,
            Background = Brushes.Transparent,
            BorderThickness = default,
            Padding = new Thickness(9, 4),
            MinWidth = 28,
            FontSize = 12.5,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
