using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Noqaro.Controls.Markdown;

public sealed record MarkdownLabels(
    string Note = "Note",
    string Tip = "Tip",
    string Important = "Important",
    string Warning = "Warning",
    string Caution = "Caution",
    string Copy = "Copy",
    string Copied = "Copied",
    string TocTitle = "On this page",
    string ImageFailed = "Image unavailable",
    string FootnoteBackTooltip = "Back to reference")
{
    public static MarkdownLabels Default { get; } = new();

    public static MarkdownLabels FromCulture(CultureInfo? culture = null)
    {
        var effective = culture ?? MarkdownLocalization.Culture;
        return new MarkdownLabels(
            Note: MarkdownLocalization.GetString(nameof(Note), effective),
            Tip: MarkdownLocalization.GetString(nameof(Tip), effective),
            Important: MarkdownLocalization.GetString(nameof(Important), effective),
            Warning: MarkdownLocalization.GetString(nameof(Warning), effective),
            Caution: MarkdownLocalization.GetString(nameof(Caution), effective),
            Copy: MarkdownLocalization.GetString(nameof(Copy), effective),
            Copied: MarkdownLocalization.GetString(nameof(Copied), effective),
            TocTitle: MarkdownLocalization.GetString(nameof(TocTitle), effective),
            ImageFailed: MarkdownLocalization.GetString(nameof(ImageFailed), effective),
            FootnoteBackTooltip: MarkdownLocalization.GetString(nameof(FootnoteBackTooltip), effective));
    }

    public string GetAdmonitionTitle(MdAdmonitionKind kind) => kind switch
    {
        MdAdmonitionKind.Tip => Tip,
        MdAdmonitionKind.Important => Important,
        MdAdmonitionKind.Warning => Warning,
        MdAdmonitionKind.Caution => Caution,
        _ => Note,
    };
}

public sealed record AdmonitionPalette(
    IBrush Accent,
    IBrush Background,
    IBrush TitleForeground);

public sealed record MarkdownPalette
{
    public required bool IsDark { get; init; }
    public required FontFamily BodyFont { get; init; }
    public required FontFamily MonoFont { get; init; }
    public double BaseFontSize { get; init; } = 14.5;
    public double LineHeight { get; init; } = 24.0;
    public double BlockSpacing { get; init; } = 15.0;
    public double CornerRadius { get; init; } = 8.0;

    public required IBrush Foreground { get; init; }
    public required IBrush SecondaryForeground { get; init; }
    public required IBrush MutedForeground { get; init; }
    public required IBrush HeadingForeground { get; init; }
    public required IBrush LinkForeground { get; init; }
    public required IBrush AbbreviationUnderline { get; init; }
    public required IBrush DividerBrush { get; init; }
    public required IBrush StrongBorderBrush { get; init; }
    public required IBrush SurfaceBrush { get; init; }
    public required IBrush SurfaceHoverBrush { get; init; }

    public required IBrush InlineCodeBackground { get; init; }
    public required IBrush InlineCodeBorder { get; init; }
    public required IBrush InlineCodeForeground { get; init; }

    public required IBrush HighlightBackground { get; init; }
    public required IBrush KeycapBackground { get; init; }
    public required IBrush KeycapBorder { get; init; }
    public required IBrush KeycapBottomBorder { get; init; }
    public required IBrush KeycapForeground { get; init; }

    public required IBrush QuoteBorder { get; init; }

    public required IBrush CodeBlockBackground { get; init; }
    public required IBrush CodeBlockHeaderBackground { get; init; }
    public required IBrush CodeBlockBorder { get; init; }
    public required IBrush CodeLineHighlightBackground { get; init; }
    public required IBrush CodeLineHighlightAccent { get; init; }
    public required IBrush CodeLineNumberForeground { get; init; }

    public required IBrush TableBorder { get; init; }
    public required IBrush TableHeaderBackground { get; init; }

    public required IBrush TabActiveIndicator { get; init; }

    public required IBrush SelectionBrush { get; init; }
    public required IBrush FindMatchBrush { get; init; }
    public required IBrush FindActiveMatchBrush { get; init; }
    public required IBrush AnnotationBadgeBackground { get; init; }
    public required IBrush AnnotationBadgeForeground { get; init; }
    public required IBrush PopoverBackground { get; init; }
    public required IBrush PopoverBorder { get; init; }

    public required IBrush SyntaxKeyword { get; init; }
    public required IBrush SyntaxType { get; init; }
    public required IBrush SyntaxFunction { get; init; }
    public required IBrush SyntaxProperty { get; init; }
    public required IBrush SyntaxString { get; init; }
    public required IBrush SyntaxComment { get; init; }
    public required IBrush SyntaxNumber { get; init; }
    public required IBrush SyntaxOperator { get; init; }
    public required IBrush SyntaxAnnotation { get; init; }

    public required AdmonitionPalette NotePalette { get; init; }
    public required AdmonitionPalette TipPalette { get; init; }
    public required AdmonitionPalette ImportantPalette { get; init; }
    public required AdmonitionPalette WarningPalette { get; init; }
    public required AdmonitionPalette CautionPalette { get; init; }

    public AdmonitionPalette GetAdmonitionPalette(MdAdmonitionKind kind) => kind switch
    {
        MdAdmonitionKind.Tip => TipPalette,
        MdAdmonitionKind.Important => ImportantPalette,
        MdAdmonitionKind.Warning => WarningPalette,
        MdAdmonitionKind.Caution => CautionPalette,
        _ => NotePalette,
    };

    public static MarkdownPalette Light { get; } = new()
    {
        IsDark = false,
        BodyFont = FontFamily.Default,
        MonoFont = new FontFamily("JetBrains Mono, Cascadia Code, Consolas, monospace"),
        Foreground = Brush("#19191C"),
        SecondaryForeground = Brush("#5A5D66"),
        MutedForeground = Brush("#818594"),
        HeadingForeground = Brush("#121214"),
        LinkForeground = Brush("#167DFF"),
        AbbreviationUnderline = Brush("#6E7485"),
        DividerBrush = Brush("#E5E7EE"),
        StrongBorderBrush = Brush("#D3D6E0"),
        SurfaceBrush = Brush("#F4F5F8"),
        SurfaceHoverBrush = Brush("#EBEDF2"),
        InlineCodeBackground = Brush("#F0F2F6"),
        InlineCodeBorder = Brush("#E5E7EE"),
        InlineCodeForeground = Brush("#1E2028"),
        HighlightBackground = Brush("#FFF0A6"),
        KeycapBackground = Brush("#FFFFFF"),
        KeycapBorder = Brush("#CFD3DF"),
        KeycapBottomBorder = Brush("#B8BDCC"),
        KeycapForeground = Brush("#121214"),
        QuoteBorder = Brush("#D3D6E0"),
        CodeBlockBackground = Brush("#F6F7FA"),
        CodeBlockHeaderBackground = Brush("#EFF1F5"),
        CodeBlockBorder = Brush("#E5E7EE"),
        CodeLineHighlightBackground = Brush("#17307FFF"),
        CodeLineHighlightAccent = Brush("#167DFF"),
        CodeLineNumberForeground = Brush("#9AA0AE"),
        TableBorder = Brush("#E5E7EE"),
        TableHeaderBackground = Brush("#F4F5F8"),
        TabActiveIndicator = Brush("#167DFF"),
        SelectionBrush = Brush("#38307FFF"),
        FindMatchBrush = Brush("#61F5C242"),
        FindActiveMatchBrush = Brush("#99F28B30"),
        AnnotationBadgeBackground = Brush("#167DFF"),
        AnnotationBadgeForeground = Brush("#FFFFFF"),
        PopoverBackground = Brush("#FFFFFF"),
        PopoverBorder = Brush("#D3D6E0"),
        SyntaxKeyword = Brush("#0033B3"),
        SyntaxType = Brush("#00627A"),
        SyntaxFunction = Brush("#00627A"),
        SyntaxProperty = Brush("#871094"),
        SyntaxString = Brush("#067D17"),
        SyntaxComment = Brush("#8C8C8C"),
        SyntaxNumber = Brush("#1750EB"),
        SyntaxOperator = Brush("#4A5060"),
        SyntaxAnnotation = Brush("#9E880D"),
        NotePalette = new AdmonitionPalette(Brush("#167DFF"), Brush("#0F167DFF"), Brush("#0F5FCC")),
        TipPalette = new AdmonitionPalette(Brush("#1A8754"), Brush("#111A8754"), Brush("#146C43")),
        ImportantPalette = new AdmonitionPalette(Brush("#7F52FF"), Brush("#117F52FF"), Brush("#6135D9")),
        WarningPalette = new AdmonitionPalette(Brush("#C77D0A"), Brush("#13D98A0D"), Brush("#995F00")),
        CautionPalette = new AdmonitionPalette(Brush("#D9303E"), Brush("#11D9303E"), Brush("#B31F2C")),
    };

    public static MarkdownPalette Dark { get; } = new()
    {
        IsDark = true,
        BodyFont = FontFamily.Default,
        MonoFont = new FontFamily("JetBrains Mono, Cascadia Code, Consolas, monospace"),
        Foreground = Brush("#DFE1E5"),
        SecondaryForeground = Brush("#A1A6B2"),
        MutedForeground = Brush("#767B87"),
        HeadingForeground = Brush("#F4F5F7"),
        LinkForeground = Brush("#6B9BFA"),
        AbbreviationUnderline = Brush("#9BA3B4"),
        DividerBrush = Brush("#2B2D35"),
        StrongBorderBrush = Brush("#393C47"),
        SurfaceBrush = Brush("#222328"),
        SurfaceHoverBrush = Brush("#2B2D34"),
        InlineCodeBackground = Brush("#292B32"),
        InlineCodeBorder = Brush("#32353E"),
        InlineCodeForeground = Brush("#E6E8EE"),
        HighlightBackground = Brush("#47D9A526"),
        KeycapBackground = Brush("#262830"),
        KeycapBorder = Brush("#3D414D"),
        KeycapBottomBorder = Brush("#4E5363"),
        KeycapForeground = Brush("#F4F5F7"),
        QuoteBorder = Brush("#393C47"),
        CodeBlockBackground = Brush("#1E1F24"),
        CodeBlockHeaderBackground = Brush("#25272D"),
        CodeBlockBorder = Brush("#2B2D35"),
        CodeLineHighlightBackground = Brush("#21548AF7"),
        CodeLineHighlightAccent = Brush("#548AF7"),
        CodeLineNumberForeground = Brush("#626773"),
        TableBorder = Brush("#2B2D35"),
        TableHeaderBackground = Brush("#222328"),
        TabActiveIndicator = Brush("#548AF7"),
        SelectionBrush = Brush("#4D548AF7"),
        FindMatchBrush = Brush("#4DD9A526"),
        FindActiveMatchBrush = Brush("#8CEB8C30"),
        AnnotationBadgeBackground = Brush("#548AF7"),
        AnnotationBadgeForeground = Brush("#FFFFFF"),
        PopoverBackground = Brush("#25272E"),
        PopoverBorder = Brush("#393C47"),
        SyntaxKeyword = Brush("#CF8E6D"),
        SyntaxType = Brush("#6FAFBD"),
        SyntaxFunction = Brush("#56A8F5"),
        SyntaxProperty = Brush("#C77DBB"),
        SyntaxString = Brush("#6AAB73"),
        SyntaxComment = Brush("#7A7E85"),
        SyntaxNumber = Brush("#2AACB8"),
        SyntaxOperator = Brush("#A5ADBC"),
        SyntaxAnnotation = Brush("#B3AE60"),
        NotePalette = new AdmonitionPalette(Brush("#548AF7"), Brush("#16548AF7"), Brush("#82ADFF")),
        TipPalette = new AdmonitionPalette(Brush("#4BB56E"), Brush("#164BB56E"), Brush("#6FD18E")),
        ImportantPalette = new AdmonitionPalette(Brush("#A078FF"), Brush("#17A078FF"), Brush("#BCA0FF")),
        WarningPalette = new AdmonitionPalette(Brush("#E2A336"), Brush("#17E2A336"), Brush("#F0BC5E")),
        CautionPalette = new AdmonitionPalette(Brush("#F0626E"), Brush("#17F0626E"), Brush("#FF8791")),
    };

    private static IImmutableSolidColorBrush Brush(string hex) =>
        new ImmutableSolidColorBrush(Color.Parse(hex));
}
