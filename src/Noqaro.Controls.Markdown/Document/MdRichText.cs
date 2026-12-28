using System.Collections.Immutable;
using System.Text;
using Generator.Equals;

namespace Noqaro.Controls.Markdown;

[Flags]
public enum MdInlineStyle : ushort
{
    None = 0,
    Bold = 1 << 0,
    Italic = 1 << 1,
    Strikethrough = 1 << 2,
    Highlight = 1 << 3,
    Superscript = 1 << 4,
    Subscript = 1 << 5,
    Code = 1 << 6,
    Link = 1 << 7,
    Abbreviation = 1 << 8,
    FootnoteRef = 1 << 9,
}

public enum MdLinkKind : byte
{
    External,
    Anchor,
    Relative,
    AppScheme,
}

public enum MdImageThemeFilter : byte
{
    Both,
    LightOnly,
    DarkOnly,
}

public readonly record struct MdStyleSpan(int Start, int Length, MdInlineStyle Style);

public closed record MdInlineAtom(int Start, int Length, MdInlineStyle Style);

public sealed record MdCodeAtom(int Start, int Length, string Code, MdInlineStyle Style)
    : MdInlineAtom(Start, Length, Style);

public sealed record MdKeycapAtom(int Start, int Length, string KeyLabel, MdInlineStyle Style)
    : MdInlineAtom(Start, Length, Style);

public sealed record MdKeySeparatorAtom(int Start, int Length, MdInlineStyle Style)
    : MdInlineAtom(Start, Length, Style);

public sealed record MdIconAtom(int Start, int Length, string IconName, MdInlineStyle Style)
    : MdInlineAtom(Start, Length, Style);

public sealed record MdMathAtom(int Start, int Length, string LaTeX, MdInlineStyle Style)
    : MdInlineAtom(Start, Length, Style);

public sealed record MdImageAtom(
    int Start,
    int Length,
    string Url,
    string Alt,
    MdImageThemeFilter ThemeFilter,
    MdInlineStyle Style)
    : MdInlineAtom(Start, Length, Style);

public sealed record MdExternalLinkGlyphAtom(int Start, int Length, MdInlineStyle Style)
    : MdInlineAtom(Start, Length, Style);

public readonly record struct MdLinkSpan(int Start, int Length, string Url, string? Title, MdLinkKind Kind);

public readonly record struct MdAbbreviationSpan(int Start, int Length, string Expansion);

public readonly record struct MdFootnoteRefSpan(int Start, int Length, string Label, int Index);

[Equatable]
public sealed partial record MdRichText(
    string PlainText,
    [property: OrderedEquality] ImmutableArray<MdStyleSpan> StyleSpans,
    [property: OrderedEquality] ImmutableArray<MdInlineAtom> Atoms,
    [property: OrderedEquality] ImmutableArray<MdLinkSpan> Links,
    [property: OrderedEquality] ImmutableArray<MdAbbreviationSpan> Abbreviations,
    [property: OrderedEquality] ImmutableArray<MdFootnoteRefSpan> FootnoteRefs)
{
    public static MdRichText Empty { get; } = new(string.Empty, [], [], [], [], []);

    public bool IsEmpty => PlainText.Length == 0;

    public static MdRichText Plain(string text) =>
        string.IsNullOrEmpty(text) ? Empty : new MdRichText(text, [], [], [], [], []);

    public static MdRichTextBuilder CreateBuilder() => new();
}

public sealed class MdRichTextBuilder
{
    private readonly StringBuilder _sb = new();
    private readonly ImmutableArray<MdStyleSpan>.Builder _styles = ImmutableArray.CreateBuilder<MdStyleSpan>();
    private readonly ImmutableArray<MdInlineAtom>.Builder _atoms = ImmutableArray.CreateBuilder<MdInlineAtom>();
    private readonly ImmutableArray<MdLinkSpan>.Builder _links = ImmutableArray.CreateBuilder<MdLinkSpan>();
    private readonly ImmutableArray<MdAbbreviationSpan>.Builder _abbrs = ImmutableArray.CreateBuilder<MdAbbreviationSpan>();
    private readonly ImmutableArray<MdFootnoteRefSpan>.Builder _fnRefs = ImmutableArray.CreateBuilder<MdFootnoteRefSpan>();

    public MdRichTextBuilder Text(string text, MdInlineStyle style = MdInlineStyle.None)
    {
        if (string.IsNullOrEmpty(text))
            return this;
        int start = _sb.Length;
        _sb.Append(text);
        if (style != MdInlineStyle.None)
            _styles.Add(new MdStyleSpan(start, text.Length, style));
        return this;
    }

    public MdRichTextBuilder Bold(string text) => Text(text, MdInlineStyle.Bold);
    public MdRichTextBuilder Italic(string text) => Text(text, MdInlineStyle.Italic);
    public MdRichTextBuilder Strikethrough(string text) => Text(text, MdInlineStyle.Strikethrough);
    public MdRichTextBuilder Highlight(string text) => Text(text, MdInlineStyle.Highlight);
    public MdRichTextBuilder Superscript(string text) => Text(text, MdInlineStyle.Superscript);
    public MdRichTextBuilder Subscript(string text) => Text(text, MdInlineStyle.Subscript);

    public MdRichTextBuilder Code(string code)
    {
        if (string.IsNullOrEmpty(code))
            return this;
        int start = _sb.Length;
        _sb.Append(code);
        _styles.Add(new MdStyleSpan(start, code.Length, MdInlineStyle.Code));
        _atoms.Add(new MdCodeAtom(start, code.Length, code, MdInlineStyle.Code));
        return this;
    }

    public MdRichTextBuilder Math(string latex)
    {
        if (string.IsNullOrWhiteSpace(latex))
            return this;
        string trimmed = latex.Trim();
        int start = _sb.Length;
        _sb.Append(trimmed);
        _atoms.Add(new MdMathAtom(start, trimmed.Length, trimmed, MdInlineStyle.None));
        return this;
    }

    public MdRichTextBuilder Keys(params ReadOnlySpan<string> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            if (i > 0)
            {
                int sepStart = _sb.Length;
                _sb.Append('+');
                _atoms.Add(new MdKeySeparatorAtom(sepStart, 1, MdInlineStyle.None));
            }
            string key = keys[i];
            int kStart = _sb.Length;
            _sb.Append(key);
            _atoms.Add(new MdKeycapAtom(kStart, key.Length, key, MdInlineStyle.None));
        }
        return this;
    }

    public MdRichTextBuilder Link(string text, string url, string? title = null, MdLinkKind? kind = null)
    {
        if (string.IsNullOrEmpty(url))
            return Text(text);

        var resolvedKind = kind ?? ClassifyLink(url);
        int start = _sb.Length;
        Text(string.IsNullOrEmpty(text) ? url : text, MdInlineStyle.Link);
        if (resolvedKind == MdLinkKind.External)
        {
            int glyphStart = _sb.Length;
            _sb.Append('\uFFFC');
            _atoms.Add(new MdExternalLinkGlyphAtom(glyphStart, 1, MdInlineStyle.Link));
        }
        _links.Add(new MdLinkSpan(start, _sb.Length - start, url, title, resolvedKind));
        return this;
    }

    public MdRichTextBuilder Abbreviation(string label, string expansion)
    {
        if (string.IsNullOrEmpty(label))
            return this;
        int start = _sb.Length;
        Text(label, MdInlineStyle.Abbreviation);
        _abbrs.Add(new MdAbbreviationSpan(start, label.Length, expansion));
        return this;
    }

    public MdRichTextBuilder Icon(string name)
    {
        if (string.IsNullOrEmpty(name))
            return this;
        int start = _sb.Length;
        _sb.Append('\uFFFC');
        _atoms.Add(new MdIconAtom(start, 1, name, MdInlineStyle.None));
        return this;
    }

    public MdRichTextBuilder Image(string url, string alt = "", MdImageThemeFilter themeFilter = MdImageThemeFilter.Both)
    {
        if (string.IsNullOrWhiteSpace(url))
            return this;
        int start = _sb.Length;
        _sb.Append('\uFFFC');
        _atoms.Add(new MdImageAtom(start, 1, url, alt ?? string.Empty, themeFilter, MdInlineStyle.None));
        return this;
    }

    public MdRichText Build() => new(
        _sb.ToString(),
        _styles.ToImmutable(),
        _atoms.ToImmutable(),
        _links.ToImmutable(),
        _abbrs.ToImmutable(),
        _fnRefs.ToImmutable());

    private static MdLinkKind ClassifyLink(string url)
    {
        if (url.StartsWith('#'))
            return MdLinkKind.Anchor;
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            return MdLinkKind.External;
        if (url.Contains("://", StringComparison.Ordinal))
            return MdLinkKind.AppScheme;
        return MdLinkKind.Relative;
    }
}
