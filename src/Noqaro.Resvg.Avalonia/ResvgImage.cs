using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Noqaro.Resvg.Avalonia;

public sealed class ResvgImage : IImage, IDisposable
{
    private readonly Lock _gate = new();
    private ResvgDocument? _document;
    private WriteableBitmap? _cachedBitmap;
    private PixelSize _cachedSize;

    public ResvgImage(ResvgDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _document = document;
        Size = new Size(document.Size.Width, document.Size.Height);
    }

    public Size Size { get; }

    public static ResvgImage? TryLoad(string svgText) =>
        ResvgDocument.TryParse(svgText) is { } doc ? new ResvgImage(doc) : null;

    public static ResvgImage? TryLoad(Stream stream) =>
        ResvgDocument.TryParse(stream) is { } doc ? new ResvgImage(doc) : null;

    public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
    {
        if (destRect.Width <= 0 || destRect.Height <= 0 || Size.Width <= 0 || Size.Height <= 0)
            return;

        // Render at 2x target logical dimensions so icons remain crisp on HiDPI displays.
        int targetW = Math.Clamp((int)Math.Ceiling(destRect.Width * 2.0), 1, 2048);
        int targetH = Math.Clamp((int)Math.Ceiling(destRect.Height * 2.0), 1, 2048);

        WriteableBitmap? bmp;
        lock (_gate)
        {
            if (_document is null)
                return;

            if (_cachedBitmap is null || _cachedSize.Width != targetW || _cachedSize.Height != targetH)
            {
                _cachedBitmap?.Dispose();
                _cachedBitmap = _document.RenderBitmap(targetW, targetH);
                _cachedSize = new PixelSize(targetW, targetH);
            }

            bmp = _cachedBitmap;
        }

        if (bmp is null)
            return;

        double scaleX = targetW / Size.Width;
        double scaleY = targetH / Size.Height;
        var scaledSource = new Rect(
            sourceRect.X * scaleX,
            sourceRect.Y * scaleY,
            sourceRect.Width * scaleX,
            sourceRect.Height * scaleY);

        context.DrawImage(bmp, scaledSource, destRect);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _cachedBitmap?.Dispose();
            _cachedBitmap = null;
            _document?.Dispose();
            _document = null;
        }
    }
}

public static class ResvgBitmap
{
    public static Bitmap? Render(Stream stream, float scale = 2f, int maxWidth = 1600, int maxHeight = 1200)
    {
        using var doc = ResvgDocument.TryParse(stream);
        if (doc is null)
            return null;

        double rawW = doc.Size.Width * scale;
        double rawH = doc.Size.Height * scale;
        double fit = Math.Min(1.0, Math.Min(maxWidth / Math.Max(1.0, rawW), maxHeight / Math.Max(1.0, rawH)));

        int w = Math.Clamp((int)Math.Ceiling(rawW * fit), 16, maxWidth);
        int h = Math.Clamp((int)Math.Ceiling(rawH * fit), 16, maxHeight);
        return doc.RenderBitmap(w, h);
    }
}
