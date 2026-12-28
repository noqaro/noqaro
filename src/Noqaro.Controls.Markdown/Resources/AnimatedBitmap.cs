using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Noqaro.Controls.Markdown;

internal sealed class AnimatedBitmap : IDisposable
{
    private readonly Lock _gate = new();
    private readonly SKData _data;
    private readonly SKCodec _codec;
    private readonly SKCodecFrameInfo[] _frames;
    private readonly int[] _frameEndMs;
    private readonly int _totalDurationMs;
    private readonly int _repetitionCount;
    private readonly SKImageInfo _imageInfo;
    private readonly SKBitmap _canvas;
    private readonly WriteableBitmap _target;

    private int _currentFrame = -1;
    private long _startElapsedMs = -1;
    private bool _disposed;

    private AnimatedBitmap(
        SKData data,
        SKCodec codec,
        SKCodecFrameInfo[] frames,
        int[] frameEndMs,
        int totalDurationMs)
    {
        _data = data;
        _codec = codec;
        _frames = frames;
        _frameEndMs = frameEndMs;
        _totalDurationMs = totalDurationMs;
        _repetitionCount = codec.RepetitionCount;

        var info = codec.Info;
        _imageInfo = new SKImageInfo(info.Width, info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        _canvas = new SKBitmap(_imageInfo);
        _target = new WriteableBitmap(
            new PixelSize(info.Width, info.Height),
            new Vector(96, 96),
            PixelFormat.Rgba8888,
            AlphaFormat.Premul);

        PixelSize = new Size(info.Width, info.Height);
        AdvanceToFrameLocked(0);
    }

    public Size PixelSize { get; }
    public int FrameCount => _frames.Length;
    public int TotalDurationMs => _totalDurationMs;
    public Bitmap CurrentBitmap => _target;

    public static AnimatedBitmap? TryCreate(byte[] encodedBytes)
    {
        if (encodedBytes.Length == 0)
            return null;

        SKData? data = SKData.CreateCopy(encodedBytes);
        if (data is null)
            return null;

        SKCodec? codec = SKCodec.Create(data);
        if (codec is null || codec.FrameCount <= 1 || codec.Info.Width <= 0 || codec.Info.Height <= 0)
        {
            codec?.Dispose();
            data.Dispose();
            return null;
        }

        var frames = codec.FrameInfo;
        if (frames is null || frames.Length <= 1)
        {
            codec.Dispose();
            data.Dispose();
            return null;
        }

        var frameEndMs = new int[frames.Length];
        int totalMs = 0;
        for (int i = 0; i < frames.Length; i++)
        {
            // Browsers treat <= 10ms GIF delays as 100ms to prevent runaway CPU usage.
            int duration = frames[i].Duration;
            if (duration <= 10)
                duration = 100;
            totalMs += duration;
            frameEndMs[i] = totalMs;
        }

        if (totalMs <= 0)
        {
            codec.Dispose();
            data.Dispose();
            return null;
        }

        return new AnimatedBitmap(data, codec, frames, frameEndMs, totalMs);
    }

    public Bitmap GetFrameAt(long elapsedMs, out int delayToNextFrameMs)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                delayToNextFrameMs = -1;
                return _target;
            }

            if (_startElapsedMs < 0)
                _startElapsedMs = elapsedMs;

            long clampedElapsed = Math.Max(0, elapsedMs - _startElapsedMs);
            bool finished = false;
            int localMs;

            if (_repetitionCount >= 0)
            {
                long maxLoops = _repetitionCount + 1L;
                long maxMs = maxLoops * _totalDurationMs;
                if (clampedElapsed >= maxMs)
                {
                    finished = true;
                    localMs = _totalDurationMs - 1;
                }
                else
                {
                    localMs = (int)(clampedElapsed % _totalDurationMs);
                }
            }
            else
            {
                localMs = (int)(clampedElapsed % _totalDurationMs);
            }

            int targetFrame = FindFrameIndex(localMs);
            if (targetFrame != _currentFrame)
                AdvanceToFrameLocked(targetFrame);

            delayToNextFrameMs = finished
                ? -1
                : Math.Clamp(_frameEndMs[targetFrame] - localMs, 16, 5000);
            return _target;
        }
    }

    private int FindFrameIndex(int localMs)
    {
        int lo = 0;
        int hi = _frameEndMs.Length - 1;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (localMs < _frameEndMs[mid])
                hi = mid;
            else
                lo = mid + 1;
        }
        return lo;
    }

    private void AdvanceToFrameLocked(int targetFrame)
    {
        int required = _frames[targetFrame].RequiredFrame;
        if (required >= 0 && required == _currentFrame)
        {
            _codec.GetPixels(_imageInfo, _canvas.GetPixels(), new SKCodecOptions(targetFrame, _currentFrame));
        }
        else
        {
            _canvas.Erase(SKColors.Transparent);
            _codec.GetPixels(_imageInfo, _canvas.GetPixels(), new SKCodecOptions(targetFrame));
        }

        _currentFrame = targetFrame;
        CopyCanvasToWriteableBitmapLocked();
    }

    private unsafe void CopyCanvasToWriteableBitmapLocked()
    {
        using var fb = _target.Lock();
        byte* src = (byte*)_canvas.GetPixels();
        byte* dst = (byte*)fb.Address;
        int srcStride = _canvas.RowBytes;
        int dstStride = fb.RowBytes;
        int copyBytes = Math.Min(srcStride, dstStride);
        int height = _imageInfo.Height;

        if (srcStride == dstStride)
        {
            Buffer.MemoryCopy(src, dst, (long)dstStride * height, (long)srcStride * height);
        }
        else
        {
            for (int y = 0; y < height; y++)
                Buffer.MemoryCopy(src + (long)y * srcStride, dst + (long)y * dstStride, dstStride, copyBytes);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _canvas.Dispose();
            _target.Dispose();
            _codec.Dispose();
            _data.Dispose();
        }
    }
}
