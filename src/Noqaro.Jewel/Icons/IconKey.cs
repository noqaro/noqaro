using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia.Platform;

namespace Noqaro.Jewel.Icons;

public sealed record IconKey(string Path, string? DarkPath = null)
{
    private static readonly ConcurrentDictionary<string, bool> AssetExistsCache = new(StringComparer.Ordinal);

    public string? InlineSvg { get; private init; }
    public string? InlineDarkSvg { get; private init; }
    public bool IsInlineSvg => InlineSvg is not null;
    public bool HasDarkVariant => DarkPath is not null || InlineDarkSvg is not null;

    public static IconKey FromSvg(string svg, string? darkSvg = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(svg);
        var lightHash = ComputeFastHash(svg);
        var darkHash = string.IsNullOrWhiteSpace(darkSvg) ? null : ComputeFastHash(darkSvg);
        return new IconKey($"inline-svg:{lightHash}", darkHash is null ? null : $"inline-svg:{darkHash}")
        {
            InlineSvg = svg,
            InlineDarkSvg = string.IsNullOrWhiteSpace(darkSvg) ? null : darkSvg
        };
    }

    public Uri ResolveUri(bool isDark, int sizeHint = 16, bool isSelected = false, bool hasStroke = false)
    {
        var baseUriString = NormalizeUriString(Path);

        if (isSelected)
        {
            var selectedCandidate = InsertBeforeExtensionOrSize(baseUriString, "Selected");
            if (Exists(selectedCandidate))
            {
                baseUriString = selectedCandidate;
            }
        }

        if (sizeHint == 14 && !baseUriString.Contains("@14x14", StringComparison.Ordinal))
        {
            var sized14Candidate = InsertBeforeExtension(baseUriString, "@14x14");
            if (Exists(sized14Candidate))
            {
                baseUriString = sized14Candidate;
            }
        }
        else if (sizeHint >= 20 && !baseUriString.Contains("@20x20", StringComparison.Ordinal))
        {
            var sizedCandidate = InsertBeforeExtension(baseUriString, "@20x20");
            if (Exists(sizedCandidate))
            {
                baseUriString = sizedCandidate;
            }
        }

        if (hasStroke)
        {
            var strokeCandidate = InsertBeforeExtension(baseUriString, "_stroke");
            if (Exists(strokeCandidate))
            {
                return new Uri(strokeCandidate, UriKind.Absolute);
            }

            return new Uri(baseUriString, UriKind.Absolute);
        }

        if (isDark)
        {
            var darkCandidate = InsertBeforeExtension(baseUriString, "_dark");
            if (Exists(darkCandidate))
            {
                return new Uri(darkCandidate, UriKind.Absolute);
            }

            if (DarkPath is not null && !isSelected)
            {
                var explicitDark = NormalizeUriString(DarkPath);
                if (sizeHint == 14 && !explicitDark.Contains("@14x14", StringComparison.Ordinal))
                {
                    var sized14Dark = InsertBeforeExtension(explicitDark, "@14x14");
                    if (Exists(sized14Dark))
                    {
                        return new Uri(sized14Dark, UriKind.Absolute);
                    }
                }
                else if (sizeHint >= 20 && !explicitDark.Contains("@20x20", StringComparison.Ordinal))
                {
                    var sized20Dark = InsertBeforeExtension(explicitDark, "@20x20");
                    if (Exists(sized20Dark))
                    {
                        return new Uri(sized20Dark, UriKind.Absolute);
                    }
                }

                if (Exists(explicitDark))
                {
                    return new Uri(explicitDark, UriKind.Absolute);
                }
            }
        }

        return new Uri(baseUriString, UriKind.Absolute);
    }

    private static string ComputeFastHash(string text)
    {
        var bytes = MemoryMarshal.AsBytes(text.AsSpan());
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(bytes, hash);
        return Convert.ToHexStringLower(hash[..16]);
    }

    private static string NormalizeUriString(string path) =>
        path.StartsWith("avares://", StringComparison.OrdinalIgnoreCase)
            ? path
            : $"avares://Noqaro.Jewel/Assets/Icons/{path}";

    private static string InsertBeforeExtensionOrSize(string uri, string suffix)
    {
        var atIdx = uri.LastIndexOf('@');
        var dotIdx = uri.LastIndexOf('.');
        var insertAt = atIdx > uri.LastIndexOf('/') ? atIdx : dotIdx;
        return insertAt >= 0 ? uri.Insert(insertAt, suffix) : uri + suffix;
    }

    private static string InsertBeforeExtension(string uri, string suffix)
    {
        var dotIdx = uri.LastIndexOf('.');
        return dotIdx >= 0 ? uri.Insert(dotIdx, suffix) : uri + suffix;
    }

    private static bool Exists(string uriString) =>
        AssetExistsCache.GetOrAdd(uriString, static s => AssetLoader.Exists(new Uri(s, UriKind.Absolute)));
}
