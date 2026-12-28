// Shared with Noqaro.Extensibility.Build via NOQARO_SHARED_INTERNAL.

namespace Noqaro.Extensibility;

#if !NOQARO_SHARED_INTERNAL
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public
#else
internal
#endif
static class SvgMarkupValidator
{
    public static bool TryValidate(string? markup, out string error)
    {
        if (string.IsNullOrWhiteSpace(markup))
        {
            error = "SVG markup must not be empty.";
            return false;
        }

        var trimmed = markup.Trim();
        if (!trimmed.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
            (trimmed.Length > 4 && !char.IsWhiteSpace(trimmed[4]) && trimmed[4] != '>') ||
            !trimmed.EndsWith("</svg>", StringComparison.OrdinalIgnoreCase))
        {
            error = "Icon markup must be a complete '<svg ...>...</svg>' document.";
            return false;
        }

        if (ContainsEmbeddedRasterImage(trimmed))
        {
            error = "SVG icons must be pure vector SVG; embedded '<image>' elements and raster 'data:image/*' payloads are forbidden.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool ContainsEmbeddedRasterImage(string svg)
    {
        if (ContainsElement(svg, "<image") || ContainsElement(svg, "<feImage"))
            return true;

        var dataIdx = 0;
        while ((dataIdx = svg.IndexOf("data:image/", dataIdx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var rest = svg.Substring(dataIdx + "data:image/".Length);
            if (!rest.StartsWith("svg+xml", StringComparison.OrdinalIgnoreCase))
                return true;
            dataIdx += "data:image/".Length;
        }

        return false;
    }

    private static bool ContainsElement(string svg, string openTagPrefix)
    {
        var idx = 0;
        while ((idx = svg.IndexOf(openTagPrefix, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var nextIdx = idx + openTagPrefix.Length;
            if (nextIdx >= svg.Length || char.IsWhiteSpace(svg[nextIdx]) || svg[nextIdx] is '>' or '/')
                return true;
            idx = nextIdx;
        }

        return false;
    }
}
