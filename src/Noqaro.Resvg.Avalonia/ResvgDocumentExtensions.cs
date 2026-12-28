using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Noqaro.Resvg.Avalonia;

public static class ResvgDocumentExtensions
{
    public static unsafe WriteableBitmap? RenderBitmap(
        this ResvgDocument document,
        int pixelWidth,
        int pixelHeight,
        double dpi = 96.0)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (pixelWidth <= 0 || pixelHeight <= 0)
            return null;

        long tightByteCountLong = (long)pixelWidth * pixelHeight * 4;
        if (tightByteCountLong <= 0 || tightByteCountLong > int.MaxValue)
            return null;

        int tightStride = pixelWidth * 4;
        int tightByteCount = (int)tightByteCountLong;

        var bitmap = new WriteableBitmap(
            new PixelSize(pixelWidth, pixelHeight),
            new Vector(dpi, dpi),
            PixelFormat.Rgba8888,
            AlphaFormat.Premul);

        bool rendered;
        using (var fb = bitmap.Lock())
        {
            if (fb.RowBytes == tightStride)
            {
                rendered = document.TryRender(new Span<byte>((void*)fb.Address, tightByteCount), pixelWidth, pixelHeight);
            }
            else
            {
                byte[] scratch = new byte[tightByteCount];
                rendered = document.TryRender(scratch, pixelWidth, pixelHeight);
                if (rendered)
                {
                    int copyBytes = Math.Min(tightStride, fb.RowBytes);
                    byte* dst = (byte*)fb.Address;
                    for (int y = 0; y < pixelHeight; y++)
                    {
                        scratch.AsSpan(y * tightStride, copyBytes)
                            .CopyTo(new Span<byte>(dst + ((long)y * fb.RowBytes), copyBytes));
                    }
                }
            }
        }

        if (!rendered)
        {
            bitmap.Dispose();
            return null;
        }

        return bitmap;
    }
}
