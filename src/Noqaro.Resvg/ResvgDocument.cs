using System.Text;

namespace Noqaro.Resvg;

public sealed unsafe class ResvgDocument : IDisposable
{
    private nint _tree;

    private ResvgDocument(nint tree, ResvgSize size)
    {
        _tree = tree;
        Size = size;
    }

    public ResvgSize Size { get; }

    public static ResvgDocument? TryParse(string svgText)
    {
        if (string.IsNullOrWhiteSpace(svgText))
            return null;

        return TryParse(Encoding.UTF8.GetBytes(svgText));
    }

    public static ResvgDocument? TryParse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.TryGetBuffer(out var seg)
            ? TryParse(seg.AsSpan())
            : TryParse(ms.ToArray());
    }

    public static ResvgDocument? TryParse(ReadOnlySpan<byte> utf8Bytes)
    {
        if (utf8Bytes.IsEmpty)
            return null;

        var options = ResvgFontDatabase.GetOrCreateOptions();
        int status;
        nint tree;
        fixed (byte* ptr = utf8Bytes)
            status = NativeMethods.ParseTreeFromData(ptr, (nuint)utf8Bytes.Length, options, out tree);

        if (status != 0 || tree == 0)
            return null;

        var rawSize = NativeMethods.GetImageSize(tree);
        if (!rawSize.IsValid)
        {
            NativeMethods.TreeDestroy(tree);
            return null;
        }

        return new ResvgDocument(tree, rawSize);
    }

    public bool TryRender(Span<byte> rgbaPremulBuffer, int pixelWidth, int pixelHeight)
    {
        var tree = Volatile.Read(ref _tree);
        if (tree == 0 || pixelWidth <= 0 || pixelHeight <= 0)
            return false;

        long requiredBytes = (long)pixelWidth * pixelHeight * 4;
        if (requiredBytes <= 0 || requiredBytes > rgbaPremulBuffer.Length)
            return false;

        var target = rgbaPremulBuffer[..(int)requiredBytes];
        target.Clear();

        float sx = pixelWidth / Size.Width;
        float sy = pixelHeight / Size.Height;
        fixed (byte* dst = target)
            NativeMethods.Render(tree, ResvgTransform.Scale(sx, sy), (uint)pixelWidth, (uint)pixelHeight, dst);

        return true;
    }

    public void Dispose()
    {
        var tree = Interlocked.Exchange(ref _tree, 0);
        if (tree != 0)
            NativeMethods.TreeDestroy(tree);
        GC.SuppressFinalize(this);
    }

    ~ResvgDocument() => Dispose();
}
