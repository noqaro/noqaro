using Avalonia;
using Avalonia.Media;
using CSharpMath.Avalonia;
using CSharpMath.Atom;
using CSharpMath.Display;
using CSharpMath.Rendering.BackEnd;

namespace Noqaro.Controls.Markdown.Layout;

internal sealed record CachedMathDisplay(
    IDisplay<Fonts, Glyph>? Display,
    double Width,
    double Ascent,
    double Descent,
    float FontSize,
    string? ErrorMessage)
{
    public double Height => Ascent + Descent;
    public bool IsSuccess => Display is not null && string.IsNullOrEmpty(ErrorMessage);
}

internal static class MarkdownMathCache
{
    private const int MaxEntries = 256;
    private static readonly Lock Gate = new();
    private static readonly Dictionary<(string LaTeX, int FontSizeDeci, bool IsDisplay), CachedMathDisplay> Cache = [];

    public static CachedMathDisplay GetOrCreate(string latex, double fontSize, bool isDisplay)
    {
        float fSize = (float)Math.Clamp(fontSize, 8.0, 48.0);
        int sizeKey = (int)Math.Round(fSize * 10);
        var key = (latex, sizeKey, isDisplay);

        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var cached))
                return cached;
        }

        CachedMathDisplay created = Build(latex, fSize, isDisplay);

        lock (Gate)
        {
            if (Cache.Count >= MaxEntries)
                Cache.Clear();
            Cache[key] = created;
        }

        return created;
    }

    private static CachedMathDisplay Build(string latex, float fontSize, bool isDisplay)
    {
        try
        {
            var painter = new MathPainter
            {
                LaTeX = latex,
                FontSize = fontSize,
                LineStyle = isDisplay ? LineStyle.Display : LineStyle.Text,
            };

            _ = painter.Measure();
            if (!string.IsNullOrEmpty(painter.ErrorMessage) || painter.Display is null)
            {
                return new CachedMathDisplay(
                    null,
                    0,
                    0,
                    0,
                    fontSize,
                    painter.ErrorMessage ?? "Invalid LaTeX expression.");
            }

            return new CachedMathDisplay(
                painter.Display,
                Math.Max(0, painter.Display.Width),
                Math.Max(0, painter.Display.Ascent),
                Math.Max(0, painter.Display.Descent),
                fontSize,
                null);
        }
        catch (Exception ex)
        {
            return new CachedMathDisplay(null, 0, 0, 0, fontSize, ex.Message);
        }
    }

    public static void Draw(
        DrawingContext context,
        CachedMathDisplay entry,
        double x,
        double baselineY,
        double canvasWidth,
        double canvasHeight,
        IBrush foreground)
    {
        if (entry.Display is null)
            return;

        Color color = foreground is ISolidColorBrush solid ? solid.Color : Colors.Gray;
        var painter = new MathPainter
        {
            FontSize = entry.FontSize,
            TextColor = color,
        };

        var canvas = new AvaloniaCanvas(context, new Size(Math.Max(1, canvasWidth), Math.Max(1, canvasHeight)));
        painter.DrawDisplay(entry.Display, canvas, (float)x, (float)baselineY);
    }
}
