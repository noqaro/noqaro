using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Noqaro.Workbench.Chrome;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Runtime;

namespace Noqaro.Workbench.Shell.Chrome;

public sealed class WorkbenchBackgroundLayer : Control
{
    public static readonly StyledProperty<WorkbenchBackgroundSettings> SettingsProperty =
        AvaloniaProperty.Register<WorkbenchBackgroundLayer, WorkbenchBackgroundSettings>(
            nameof(Settings),
            WorkbenchBackgroundSettings.Empty);

    public static readonly StyledProperty<FileSystemRegistry?> FileSystemsProperty =
        AvaloniaProperty.Register<WorkbenchBackgroundLayer, FileSystemRegistry?>(
            nameof(FileSystems));

    private static readonly Lock CacheLock = new();
    private static readonly List<CachedBitmapEntry> BitmapCache = [];
    private const int MaxCacheEntries = 4;

    private Bitmap? _activeBitmap;
    private ResourceUri? _requestedUri;
    private int _loadGeneration;

    static WorkbenchBackgroundLayer()
    {
        AffectsRender<WorkbenchBackgroundLayer>(SettingsProperty);
        SettingsProperty.Changed.AddClassHandler<WorkbenchBackgroundLayer>(static (layer, _) => layer.SyncBitmap());
        FileSystemsProperty.Changed.AddClassHandler<WorkbenchBackgroundLayer>(static (layer, _) => layer.SyncBitmap());
    }

    public WorkbenchBackgroundLayer()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
    }

    public WorkbenchBackgroundSettings Settings
    {
        get => GetValue(SettingsProperty);
        set => SetValue(SettingsProperty, value);
    }

    public FileSystemRegistry? FileSystems
    {
        get => GetValue(FileSystemsProperty);
        set => SetValue(FileSystemsProperty, value);
    }

    public static (double FactorX, double FactorY) GetAnchorFactors(BackgroundAnchor anchor) => anchor switch
    {
        BackgroundAnchor.TopLeft => (0.0, 0.0),
        BackgroundAnchor.TopCenter => (0.5, 0.0),
        BackgroundAnchor.TopRight => (1.0, 0.0),
        BackgroundAnchor.MiddleLeft => (0.0, 0.5),
        BackgroundAnchor.Center => (0.5, 0.5),
        BackgroundAnchor.MiddleRight => (1.0, 0.5),
        BackgroundAnchor.BottomLeft => (0.0, 1.0),
        BackgroundAnchor.BottomCenter => (0.5, 1.0),
        BackgroundAnchor.BottomRight => (1.0, 1.0),
        _ => (0.5, 0.5),
    };

    public static Rect ComputeDestinationRect(
        Size viewport,
        Size imageSize,
        BackgroundPlacement placement,
        BackgroundAnchor anchor)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0 || imageSize.Width <= 0 || imageSize.Height <= 0)
            return default;

        var (fx, fy) = GetAnchorFactors(anchor);
        var (dw, dh) = placement switch
        {
            BackgroundPlacement.Center or BackgroundPlacement.Tile => (imageSize.Width, imageSize.Height),
            BackgroundPlacement.Fit => ScaleUniform(viewport, imageSize, fill: false),
            _ => ScaleUniform(viewport, imageSize, fill: true),
        };

        var dx = (viewport.Width - dw) * fx;
        var dy = (viewport.Height - dh) * fy;
        return new Rect(dx, dy, dw, dh);
    }

    private static (double Width, double Height) ScaleUniform(Size viewport, Size imageSize, bool fill)
    {
        var scaleX = viewport.Width / imageSize.Width;
        var scaleY = viewport.Height / imageSize.Height;
        var scale = fill ? Math.Max(scaleX, scaleY) : Math.Min(scaleX, scaleY);
        return (imageSize.Width * scale, imageSize.Height * scale);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var settings = Settings;
        if (!settings.IsEffective || _activeBitmap is not { } bitmap)
            return;

        var bounds = Bounds.Size;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        var imageSize = bitmap.Size;
        if (imageSize.Width <= 0 || imageSize.Height <= 0)
            return;

        var opacity = Math.Clamp(settings.Opacity / 100.0, 0.0, 1.0);
        if (opacity <= 0)
            return;

        using (context.PushClip(new Rect(bounds)))
        using (context.PushOpacity(opacity))
        {
            if (settings.Placement == BackgroundPlacement.Tile)
            {
                RenderTiled(context, bitmap, bounds, imageSize, settings.Anchor, settings.Flip);
            }
            else
            {
                var destRect = ComputeDestinationRect(bounds, imageSize, settings.Placement, settings.Anchor);
                if (destRect.Width <= 0 || destRect.Height <= 0)
                    return;

                var srcRect = new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
                if (settings.Flip != BackgroundFlip.None)
                {
                    using (context.PushTransform(BuildFlipMatrix(destRect.Center, settings.Flip)))
                    {
                        context.DrawImage(bitmap, srcRect, destRect);
                    }
                }
                else
                {
                    context.DrawImage(bitmap, srcRect, destRect);
                }
            }
        }
    }

    private static void RenderTiled(
        DrawingContext context,
        Bitmap bitmap,
        Size bounds,
        Size tileSize,
        BackgroundAnchor anchor,
        BackgroundFlip flip)
    {
        var anchorRect = ComputeDestinationRect(bounds, tileSize, BackgroundPlacement.Tile, anchor);
        var startX = NormalizeTileOffset(anchorRect.X, tileSize.Width);
        var startY = NormalizeTileOffset(anchorRect.Y, tileSize.Height);
        var srcRect = new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height);

        for (var y = startY; y < bounds.Height; y += tileSize.Height)
        {
            for (var x = startX; x < bounds.Width; x += tileSize.Width)
            {
                var cell = new Rect(x, y, tileSize.Width, tileSize.Height);
                if (flip != BackgroundFlip.None)
                {
                    using (context.PushTransform(BuildFlipMatrix(cell.Center, flip)))
                    {
                        context.DrawImage(bitmap, srcRect, cell);
                    }
                }
                else
                {
                    context.DrawImage(bitmap, srcRect, cell);
                }
            }
        }
    }

    private static double NormalizeTileOffset(double offset, double step)
    {
        if (step <= 0)
            return 0;

        var mod = offset % step;
        return mod > 0 ? mod - step : mod;
    }

    private static Matrix BuildFlipMatrix(Point center, BackgroundFlip flip)
    {
        var sx = flip.HasFlag(BackgroundFlip.Horizontal) ? -1.0 : 1.0;
        var sy = flip.HasFlag(BackgroundFlip.Vertical) ? -1.0 : 1.0;
        return Matrix.CreateTranslation(-center.X, -center.Y)
            * Matrix.CreateScale(sx, sy)
            * Matrix.CreateTranslation(center.X, center.Y);
    }

    private void SyncBitmap()
    {
        var uri = Settings.ImageUri;
        var fileSystems = FileSystems;
        if (uri is not { IsInitialized: true } validUri || fileSystems is null)
        {
            _requestedUri = null;
            Interlocked.Increment(ref _loadGeneration);
            if (_activeBitmap is not null)
            {
                _activeBitmap = null;
                InvalidateVisual();
            }
            return;
        }

        if (TryGetCachedBitmapByUri(validUri, out var cached))
        {
            if (!ReferenceEquals(_activeBitmap, cached))
            {
                _activeBitmap = cached;
                InvalidateVisual();
            }
        }

        if (_requestedUri == validUri)
            return;

        _requestedUri = validUri;
        var generation = Interlocked.Increment(ref _loadGeneration);
        LoadBitmapAsync(fileSystems, validUri, generation).ObserveBackground();
    }

    private async Task LoadBitmapAsync(FileSystemRegistry fileSystems, ResourceUri uri, int generation)
    {
        var loaded = await Task.Run(() => LoadOrValidateFromVfsAsync(fileSystems, uri)).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (generation != Volatile.Read(ref _loadGeneration))
                return;

            if (!ReferenceEquals(_activeBitmap, loaded))
            {
                _activeBitmap = loaded;
                InvalidateVisual();
            }
        });
    }

    private static bool TryGetCachedBitmapByUri(ResourceUri uri, out Bitmap? bitmap)
    {
        lock (CacheLock)
        {
            for (var i = 0; i < BitmapCache.Count; i++)
            {
                var entry = BitmapCache[i];
                if (entry.Uri == uri)
                {
                    if (i > 0)
                    {
                        BitmapCache.RemoveAt(i);
                        BitmapCache.Insert(0, entry);
                    }
                    bitmap = entry.Bitmap;
                    return true;
                }
            }
        }

        bitmap = null;
        return false;
    }

    private static async Task<Bitmap?> LoadOrValidateFromVfsAsync(FileSystemRegistry fileSystems, ResourceUri uri)
    {
        try
        {
            if (fileSystems.TryGet(uri.Scheme) is not { } fs || !await fs.FileExistsAsync(uri.Path).ConfigureAwait(false))
                return null;

            var length = await fs.GetFileLengthAsync(uri.Path).ConfigureAwait(false);
            if (length <= 0)
                return null;

            var ticks = (await fs.GetLastWriteTimeAsync(uri.Path).ConfigureAwait(false)).ToUniversalTime().Ticks;

            lock (CacheLock)
            {
                for (var i = 0; i < BitmapCache.Count; i++)
                {
                    var entry = BitmapCache[i];
                    if (entry.Uri == uri && entry.LastWriteTicks == ticks && entry.FileLength == length)
                    {
                        if (i > 0)
                        {
                            BitmapCache.RemoveAt(i);
                            BitmapCache.Insert(0, entry);
                        }
                        return entry.Bitmap;
                    }
                }
            }

            await using var stream = await fs.OpenFileAsync(uri.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite).ConfigureAwait(false);
            using var memory = new MemoryStream((int)Math.Min(length, 32 * 1024 * 1024));
            await stream.CopyToAsync(memory).ConfigureAwait(false);
            memory.Position = 0;

            var decoded = new Bitmap(memory);
            Bitmap? evicted = null;
            lock (CacheLock)
            {
                BitmapCache.RemoveAll(e => e.Uri == uri);
                BitmapCache.Insert(0, new CachedBitmapEntry(uri, ticks, length, decoded));
                if (BitmapCache.Count > MaxCacheEntries)
                {
                    evicted = BitmapCache[^1].Bitmap;
                    BitmapCache.RemoveAt(BitmapCache.Count - 1);
                }
            }

            if (evicted is not null)
            {
                Dispatcher.UIThread.Post(evicted.Dispose, DispatcherPriority.Background);
            }

            return decoded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private sealed record CachedBitmapEntry(ResourceUri Uri, long LastWriteTicks, long FileLength, Bitmap Bitmap);
}
