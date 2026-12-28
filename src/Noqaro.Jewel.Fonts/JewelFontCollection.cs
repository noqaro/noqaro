using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace Noqaro.Jewel.Fonts;

public sealed class JewelFontCollection : IFontCollection
{
    public const string CollectionKey = "fonts:Jewel";

    private const string AssetBase = "avares://Noqaro.Jewel.Fonts/Assets/Fonts/";
    private const string InterName = "Inter";
    private const string JetBrainsMonoName = "JetBrains Mono";
    private const string NotoSansScName = "Noto Sans SC";

    private static readonly Uri CollectionUri = new(CollectionKey, UriKind.Absolute);

    private static readonly FontFamily[] Families =
    [
        new($"{CollectionKey}#{InterName}"),
        new($"{CollectionKey}#{JetBrainsMonoName}"),
        new($"{CollectionKey}#{NotoSansScName}"),
    ];

    private static readonly string[] InterAssets =
    [
        "Inter-Regular.ttf",
        "Inter-Medium.ttf",
        "Inter-SemiBold.ttf",
        "Inter-Bold.ttf",
        "Inter-Italic.ttf",
        "Inter-MediumItalic.ttf",
        "Inter-SemiBoldItalic.ttf",
        "Inter-BoldItalic.ttf",
    ];

    private static readonly string[] JetBrainsMonoAssets =
    [
        "JetBrainsMono-Regular.ttf",
        "JetBrainsMono-Medium.ttf",
        "JetBrainsMono-SemiBold.ttf",
        "JetBrainsMono-Bold.ttf",
        "JetBrainsMono-Italic.ttf",
        "JetBrainsMono-MediumItalic.ttf",
        "JetBrainsMono-SemiBoldItalic.ttf",
        "JetBrainsMono-BoldItalic.ttf",
    ];

    private static readonly string[] NotoSansScAssets =
    [
        "NotoSansSC-Regular.otf",
        "NotoSansSC-Medium.otf",
        "NotoSansSC-SemiBold.otf",
        "NotoSansSC-Bold.otf",
    ];

    private enum FamilySlot
    {
        Inter = 0,
        JetBrainsMono = 1,
        NotoSansSc = 2,
    }

    private readonly Lock _gate = new();
    private readonly InnerFontCollection _inner = new();
    private uint _loadedAssetMask;

    public Uri Key => CollectionUri;

    public int Count => Families.Length;

    public FontFamily this[int index] => Families[index];

    public IEnumerator<FontFamily> GetEnumerator() => ((IEnumerable<FontFamily>)Families).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => Families.GetEnumerator();

    public bool TryGetGlyphTypeface(
        string familyName,
        FontStyle style,
        FontWeight weight,
        FontStretch stretch,
        [NotNullWhen(true)] out GlyphTypeface? glyphTypeface)
    {
        if (!TryResolveFamily(familyName, out FamilySlot slot, out string canonicalName))
        {
            glyphTypeface = null;
            return false;
        }

        EnsureFaceLoaded(slot, style, weight, stretch);
        return _inner.TryGetGlyphTypeface(canonicalName, style, weight, stretch, out glyphTypeface);
    }

    public bool TryGetNearestMatch(
        string familyName,
        FontStyle style,
        FontWeight weight,
        FontStretch stretch,
        [NotNullWhen(true)] out GlyphTypeface? glyphTypeface)
    {
        if (!TryResolveFamily(familyName, out FamilySlot slot, out string canonicalName))
        {
            glyphTypeface = null;
            return false;
        }

        EnsureFaceLoaded(slot, style, weight, stretch);
        return _inner.TryGetNearestMatch(canonicalName, style, weight, stretch, out glyphTypeface);
    }

    public bool TryMatchCharacter(
        int codepoint,
        FontStyle fontStyle,
        FontWeight fontWeight,
        FontStretch fontStretch,
        string? familyName,
        CultureInfo? culture,
        out Typeface typeface)
    {
        if (familyName is not null && TryResolveFamily(familyName, out FamilySlot requestedSlot, out string canonicalName))
        {
            EnsureFaceLoaded(requestedSlot, fontStyle, fontWeight, fontStretch);
            if (_inner.TryGetGlyphTypeface(canonicalName, fontStyle, fontWeight, fontStretch, out GlyphTypeface? primaryFace) &&
                primaryFace.CharacterToGlyphMap.TryGetGlyph(codepoint, out _))
            {
                return _inner.TryMatchCharacter(codepoint, fontStyle, fontWeight, fontStretch, canonicalName, culture, out typeface);
            }
        }

        EnsureFaceLoaded(FamilySlot.Inter, fontStyle, fontWeight, fontStretch);
        EnsureFaceLoaded(FamilySlot.JetBrainsMono, fontStyle, fontWeight, fontStretch);
        EnsureFaceLoaded(FamilySlot.NotoSansSc, fontStyle, fontWeight, fontStretch);
        return _inner.TryMatchCharacter(codepoint, fontStyle, fontWeight, fontStretch, familyName, culture, out typeface);
    }

    public bool TryGetFamilyTypefaces(
        string familyName,
        [NotNullWhen(true)] out IReadOnlyList<Typeface>? familyTypefaces)
    {
        if (!TryResolveFamily(familyName, out FamilySlot slot, out string canonicalName))
        {
            familyTypefaces = null;
            return false;
        }

        EnsureAllFamilyAssetsLoaded(slot);
        return _inner.TryGetFamilyTypefaces(canonicalName, out familyTypefaces);
    }

    public bool TryCreateSyntheticGlyphTypeface(
        GlyphTypeface glyphTypeface,
        FontStyle style,
        FontWeight weight,
        FontStretch stretch,
        [NotNullWhen(true)] out GlyphTypeface? syntheticGlyphTypeface) =>
        _inner.TryCreateSyntheticGlyphTypeface(glyphTypeface, style, weight, stretch, out syntheticGlyphTypeface);

    public void Dispose() => ((IDisposable)_inner).Dispose();

    private void EnsureFaceLoaded(FamilySlot slot, FontStyle style, FontWeight weight, FontStretch stretch)
    {
        (int weightIndex, FontWeight nearestWeight) = ResolveNearestWeight(weight);
        bool slanted = style is FontStyle.Italic or FontStyle.Oblique;

        switch (slot)
        {
            case FamilySlot.Inter:
                LoadAssetOnce(slanted ? weightIndex + 4 : weightIndex, InterAssets[slanted ? weightIndex + 4 : weightIndex]);
                break;

            case FamilySlot.JetBrainsMono:
                LoadAssetOnce(8 + (slanted ? weightIndex + 4 : weightIndex), JetBrainsMonoAssets[slanted ? weightIndex + 4 : weightIndex]);
                break;

            case FamilySlot.NotoSansSc:
                LoadAssetOnce(16 + weightIndex, NotoSansScAssets[weightIndex]);
                if (slanted)
                {
                    // FontCollectionBase.TryMatchCharacter skips oblique synthesis and caches the upright face under
                    // the requested slanted key; resolving via TryGetGlyphTypeface first populates the synthetic oblique entry.
                    _inner.TryGetGlyphTypeface(NotoSansScName, style, nearestWeight, FontStretch.Normal, out _);
                    if (weight != nearestWeight || stretch != FontStretch.Normal)
                        _inner.TryGetGlyphTypeface(NotoSansScName, style, weight, stretch, out _);
                }
                break;
        }
    }

    private void EnsureAllFamilyAssetsLoaded(FamilySlot slot)
    {
        switch (slot)
        {
            case FamilySlot.Inter:
                for (int i = 0; i < InterAssets.Length; i++)
                    LoadAssetOnce(i, InterAssets[i]);
                break;

            case FamilySlot.JetBrainsMono:
                for (int i = 0; i < JetBrainsMonoAssets.Length; i++)
                    LoadAssetOnce(8 + i, JetBrainsMonoAssets[i]);
                break;

            case FamilySlot.NotoSansSc:
                for (int i = 0; i < NotoSansScAssets.Length; i++)
                    LoadAssetOnce(16 + i, NotoSansScAssets[i]);
                break;
        }
    }

    private void LoadAssetOnce(int bitIndex, string fileName)
    {
        uint bit = 1u << bitIndex;
        if ((Volatile.Read(ref _loadedAssetMask) & bit) != 0)
            return;

        lock (_gate)
        {
            if ((_loadedAssetMask & bit) != 0)
                return;

            _inner.AddFontAsset(new Uri(AssetBase + fileName, UriKind.Absolute));
            Volatile.Write(ref _loadedAssetMask, _loadedAssetMask | bit);
        }
    }

    private static (int Index, FontWeight Weight) ResolveNearestWeight(FontWeight requested) => (int)requested switch
    {
        <= 400 => (0, FontWeight.Normal),
        <= 500 => (1, FontWeight.Medium),
        <= 600 => (2, FontWeight.SemiBold),
        _ => (3, FontWeight.Bold),
    };

    private static bool TryResolveFamily(
        string familyName,
        out FamilySlot slot,
        out string canonicalName)
    {
        if (string.Equals(familyName, InterName, StringComparison.OrdinalIgnoreCase))
        {
            slot = FamilySlot.Inter;
            canonicalName = InterName;
            return true;
        }

        if (string.Equals(familyName, JetBrainsMonoName, StringComparison.OrdinalIgnoreCase))
        {
            slot = FamilySlot.JetBrainsMono;
            canonicalName = JetBrainsMonoName;
            return true;
        }

        if (string.Equals(familyName, NotoSansScName, StringComparison.OrdinalIgnoreCase))
        {
            slot = FamilySlot.NotoSansSc;
            canonicalName = NotoSansScName;
            return true;
        }

        slot = default;
        canonicalName = string.Empty;
        return false;
    }

    private sealed class InnerFontCollection : FontCollectionBase
    {
        public override Uri Key => CollectionUri;

        public void AddFontAsset(Uri source) => TryAddFontSource(source);
    }
}
