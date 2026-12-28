using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;

namespace Noqaro.Jewel.Icons;

internal static partial class SvgPalettePatcher
{
    private static readonly HashSet<string> BackgroundPalette = new(StringComparer.OrdinalIgnoreCase)
    {
        "#EBECF0",
        "#E7EFFD",
        "#DFF2E0",
        "#F2FCF3",
        "#FFE8E8",
        "#FFF5F5",
        "#FFF8E3",
        "#FFF4EB",
        "#EEE0FF",
    };

    private static readonly HashSet<string> StrokePalette = new(StringComparer.OrdinalIgnoreCase)
    {
        "#000000",
        "#FFFFFF",
        "#818594",
        "#6C707E",
        "#CED0D6",
        "#DFE1E5",
        "#3574F0",
        "#5FB865",
        "#E35252",
        "#EB7171",
        "#E3AE4D",
        "#FCC75B",
        "#F28C35",
        "#955AE0",
    };

    public static string ApplyTint(string svg, Color tint) =>
        PatchSvgColors(svg, tint, static val => !string.Equals(val, "none", StringComparison.OrdinalIgnoreCase) ? PatchAction.ReplaceColor : PatchAction.Keep);

    public static string ApplyStrokePalette(string svg, Color stroke) =>
        PatchSvgColors(svg, stroke, static val =>
        {
            var normalized = NormalizeColorToken(val);
            if (BackgroundPalette.Contains(normalized))
            {
                return PatchAction.ReplaceWithNone;
            }

            if (StrokePalette.Contains(normalized))
            {
                return PatchAction.ReplaceColor;
            }

            return PatchAction.Keep;
        });

    private static string PatchSvgColors(string svg, Color color, Func<string, PatchAction> classify)
    {
        var hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        var hasSubAlpha = color.A < 255;
        var alphaFactor = color.A / 255.0;

        if (!hasSubAlpha)
        {
            return ColorAttrRegex().Replace(svg, m =>
            {
                var attr = m.Groups[1].Value;
                var val = m.Groups[2].Value;
                return classify(val) switch
                {
                    PatchAction.ReplaceWithNone => $"{attr}=\"none\"",
                    PatchAction.ReplaceColor => $"{attr}=\"{hex}\"",
                    _ => m.Value,
                };
            });
        }

        return SvgStartTagRegex().Replace(svg, tagMatch =>
        {
            var tag = tagMatch.Value;
            var patchedFill = false;
            var patchedStroke = false;

            var updated = ColorAttrRegex().Replace(tag, m =>
            {
                var attr = m.Groups[1].Value;
                var val = m.Groups[2].Value;
                switch (classify(val))
                {
                    case PatchAction.ReplaceWithNone:
                        return $"{attr}=\"none\"";
                    case PatchAction.ReplaceColor:
                        if (string.Equals(attr, "fill", StringComparison.OrdinalIgnoreCase))
                        {
                            patchedFill = true;
                        }
                        else
                        {
                            patchedStroke = true;
                        }

                        return $"{attr}=\"{hex}\"";
                    default:
                        return m.Value;
                }
            });

            if (patchedFill)
            {
                updated = ApplyOpacityAttr(updated, "fill", "fill-opacity", FillOpacityAttrRegex(), alphaFactor);
            }

            if (patchedStroke)
            {
                updated = ApplyOpacityAttr(updated, "stroke", "stroke-opacity", StrokeOpacityAttrRegex(), alphaFactor);
            }

            return updated;
        });
    }

    private static string ApplyOpacityAttr(string tag, string baseAttr, string opacityAttr, Regex opacityRegex, double alphaFactor)
    {
        if (opacityRegex.IsMatch(tag))
        {
            return opacityRegex.Replace(tag, m =>
            {
                var raw = m.Groups[1].Value;
                var existing = double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : 1.0;
                var combined = Math.Clamp(existing * alphaFactor, 0.0, 1.0);
                return $"{opacityAttr}=\"{combined.ToString("0.###", CultureInfo.InvariantCulture)}\"";
            });
        }

        var formatted = alphaFactor.ToString("0.###", CultureInfo.InvariantCulture);
        var marker = $"{baseAttr}=\"";
        var idx = tag.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var endQuote = tag.IndexOf('"', idx + marker.Length);
            if (endQuote > idx)
            {
                return string.Concat(
                    tag.AsSpan(0, endQuote + 1),
                    $" {opacityAttr}=\"{formatted}\"",
                    tag.AsSpan(endQuote + 1));
            }
        }

        return tag;
    }

    private static string NormalizeColorToken(string value)
    {
        if (string.Equals(value, "white", StringComparison.OrdinalIgnoreCase))
        {
            return "#FFFFFF";
        }

        if (string.Equals(value, "black", StringComparison.OrdinalIgnoreCase))
        {
            return "#000000";
        }

        if (value.Length == 4 && value[0] == '#')
        {
            return $"#{value[1]}{value[1]}{value[2]}{value[2]}{value[3]}{value[3]}";
        }

        return value;
    }

    private enum PatchAction
    {
        Keep,
        ReplaceColor,
        ReplaceWithNone,
    }

    [GeneratedRegex(@"<[A-Za-z][^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex SvgStartTagRegex();

    [GeneratedRegex(@"(?<![\w-])(fill|stroke)\s*=\s*""(#[0-9A-Fa-f]{6}|#[0-9A-Fa-f]{3}|white|black|none)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ColorAttrRegex();

    [GeneratedRegex(@"(?<![\w-])fill-opacity\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FillOpacityAttrRegex();

    [GeneratedRegex(@"(?<![\w-])stroke-opacity\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StrokeOpacityAttrRegex();
}
