using System.Collections.Frozen;
using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;

namespace Noqaro.Controls.Editor.Themes;

public sealed record EditorPalette(
    IBrush Background,
    IBrush Foreground,
    IBrush GutterBackground,
    IBrush GutterBorder,
    IBrush GutterForeground,
    IBrush GutterActiveForeground,
    IBrush ActiveLineBackground,
    IBrush SelectionBackground,
    IBrush SelectionUnfocusedBackground,
    IBrush CaretBrush,
    IBrush IndentGuideBrush,
    IBrush ActiveIndentGuideBrush,
    IBrush RulerBrush,
    IBrush WhitespaceBrush,
    IBrush InlayBackground,
    IBrush InlayForeground,
    IBrush CodeLensForeground,
    IBrush CodeLensHoverForeground,
    IBrush FoldBadgeBackground,
    IBrush FoldBadgeForeground,
    IBrush GhostTextForeground,
    IBrush CompositionUnderline,
    IBrush ErrorSquiggle,
    IBrush WarningSquiggle,
    IBrush InfoSquiggle,
    IBrush HintSquiggle,
    IBrush BracketMatchBackground,
    IBrush BracketMatchBorder,
    IBrush SearchMatchBackground,
    IBrush ActiveSearchMatchBackground,
    IBrush ActiveSearchMatchBorder,
    IBrush TabstopBackground,
    IBrush TabstopBorder,
    IBrush DocumentHighlightReadBackground,
    IBrush DocumentHighlightWriteBackground,
    IBrush StickyHeaderBackground,
    IBrush StickyHeaderBorder,
    IBrush OverviewViewportBrush,
    IBrush DiffAddedLineBackground,
    IBrush DiffDeletedLineBackground,
    IBrush DiffAddedWordBackground,
    IBrush DiffDeletedWordBackground,
    IBrush DiffDiagonalHatchBrush,
    IBrush LinkHoverForeground,
    ImmutableArray<IBrush> RainbowBracketBrushes,
    FrozenDictionary<StyleClassId, IBrush> SyntaxBrushes)
{
    public static EditorPalette Dark { get; } = CreateDark();
    public static EditorPalette Light { get; } = CreateLight();

    public IBrush ResolveStyleBrush(StyleClassId styleClass) =>
        SyntaxBrushes.TryGetValue(styleClass, out IBrush? brush) ? brush : Foreground;

    public IBrush ResolveDiagnosticBrush(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => ErrorSquiggle,
        DiagnosticSeverity.Warning => WarningSquiggle,
        DiagnosticSeverity.Information => InfoSquiggle,
        _ => HintSquiggle
    };

    public IBrush ResolveRainbowBracketBrush(int depth)
    {
        if (RainbowBracketBrushes.IsDefaultOrEmpty)
            return Foreground;

        int idx = ((depth % RainbowBracketBrushes.Length) + RainbowBracketBrushes.Length) % RainbowBracketBrushes.Length;
        return RainbowBracketBrushes[idx];
    }

    public static EditorPalette Resolve(IResourceHost host, ThemeVariant variant)
    {
        EditorPalette fallback = variant == ThemeVariant.Light ? Light : Dark;

        IBrush Lookup(string key, IBrush defaultBrush) =>
            host.TryFindResource(key, variant, out object? val) && val is IBrush b ? b : defaultBrush;

        var syntax = new Dictionary<StyleClassId, IBrush>(fallback.SyntaxBrushes)
        {
            [StyleClassId.Keyword] = Lookup("EditorSyntaxKeywordBrush", fallback.ResolveStyleBrush(StyleClassId.Keyword)),
            [StyleClassId.ControlKeyword] = Lookup("EditorSyntaxControlKeywordBrush", fallback.ResolveStyleBrush(StyleClassId.ControlKeyword)),
            [StyleClassId.Type] = Lookup("EditorSyntaxTypeBrush", fallback.ResolveStyleBrush(StyleClassId.Type)),
            [StyleClassId.Function] = Lookup("EditorSyntaxFunctionBrush", fallback.ResolveStyleBrush(StyleClassId.Function)),
            [StyleClassId.Variable] = Lookup("EditorSyntaxVariableBrush", fallback.ResolveStyleBrush(StyleClassId.Variable)),
            [StyleClassId.Parameter] = Lookup("EditorSyntaxParameterBrush", fallback.ResolveStyleBrush(StyleClassId.Parameter)),
            [StyleClassId.Property] = Lookup("EditorSyntaxPropertyBrush", fallback.ResolveStyleBrush(StyleClassId.Property)),
            [StyleClassId.String] = Lookup("EditorSyntaxStringBrush", fallback.ResolveStyleBrush(StyleClassId.String)),
            [StyleClassId.Number] = Lookup("EditorSyntaxNumberBrush", fallback.ResolveStyleBrush(StyleClassId.Number)),
            [StyleClassId.Comment] = Lookup("EditorSyntaxCommentBrush", fallback.ResolveStyleBrush(StyleClassId.Comment)),
            [StyleClassId.Operator] = Lookup("EditorSyntaxOperatorBrush", fallback.ResolveStyleBrush(StyleClassId.Operator)),
            [StyleClassId.Punctuation] = Lookup("EditorSyntaxPunctuationBrush", fallback.ResolveStyleBrush(StyleClassId.Punctuation)),
            [StyleClassId.Attribute] = Lookup("EditorSyntaxAttributeBrush", fallback.ResolveStyleBrush(StyleClassId.Attribute)),
            [StyleClassId.SearchMatch] = Lookup("EditorSearchMatchBrush", fallback.ResolveStyleBrush(StyleClassId.SearchMatch)),
        };

        ImmutableArray<IBrush> rainbow =
        [
            Lookup("EditorRainbowBracket1Brush", fallback.RainbowBracketBrushes[0]),
            Lookup("EditorRainbowBracket2Brush", fallback.RainbowBracketBrushes[1]),
            Lookup("EditorRainbowBracket3Brush", fallback.RainbowBracketBrushes[2]),
            Lookup("EditorRainbowBracket4Brush", fallback.RainbowBracketBrushes[3])
        ];

        return new EditorPalette(
            Background: Lookup("EditorBackgroundBrush", fallback.Background),
            Foreground: Lookup("EditorForegroundBrush", fallback.Foreground),
            GutterBackground: Lookup("EditorGutterBackgroundBrush", fallback.GutterBackground),
            GutterBorder: Lookup("EditorGutterBorderBrush", fallback.GutterBorder),
            GutterForeground: Lookup("EditorGutterForegroundBrush", fallback.GutterForeground),
            GutterActiveForeground: Lookup("EditorGutterActiveForegroundBrush", fallback.GutterActiveForeground),
            ActiveLineBackground: Lookup("EditorActiveLineBackgroundBrush", fallback.ActiveLineBackground),
            SelectionBackground: Lookup("EditorSelectionBackgroundBrush", fallback.SelectionBackground),
            SelectionUnfocusedBackground: Lookup("EditorSelectionUnfocusedBackgroundBrush", fallback.SelectionUnfocusedBackground),
            CaretBrush: Lookup("EditorCaretBrush", fallback.CaretBrush),
            IndentGuideBrush: Lookup("EditorIndentGuideBrush", fallback.IndentGuideBrush),
            ActiveIndentGuideBrush: Lookup("EditorActiveIndentGuideBrush", fallback.ActiveIndentGuideBrush),
            RulerBrush: Lookup("EditorRulerBrush", fallback.RulerBrush),
            WhitespaceBrush: Lookup("EditorWhitespaceBrush", fallback.WhitespaceBrush),
            InlayBackground: Lookup("EditorInlayBackgroundBrush", fallback.InlayBackground),
            InlayForeground: Lookup("EditorInlayForegroundBrush", fallback.InlayForeground),
            CodeLensForeground: Lookup("EditorCodeLensForegroundBrush", fallback.CodeLensForeground),
            CodeLensHoverForeground: Lookup("EditorCodeLensHoverForegroundBrush", fallback.CodeLensHoverForeground),
            FoldBadgeBackground: Lookup("EditorFoldBadgeBackgroundBrush", fallback.FoldBadgeBackground),
            FoldBadgeForeground: Lookup("EditorFoldBadgeForegroundBrush", fallback.FoldBadgeForeground),
            GhostTextForeground: Lookup("EditorGhostTextForegroundBrush", fallback.GhostTextForeground),
            CompositionUnderline: Lookup("EditorCompositionUnderlineBrush", fallback.CompositionUnderline),
            ErrorSquiggle: Lookup("EditorErrorSquiggleBrush", fallback.ErrorSquiggle),
            WarningSquiggle: Lookup("EditorWarningSquiggleBrush", fallback.WarningSquiggle),
            InfoSquiggle: Lookup("EditorInfoSquiggleBrush", fallback.InfoSquiggle),
            HintSquiggle: Lookup("EditorHintSquiggleBrush", fallback.HintSquiggle),
            BracketMatchBackground: Lookup("EditorBracketMatchBackgroundBrush", fallback.BracketMatchBackground),
            BracketMatchBorder: Lookup("EditorBracketMatchBorderBrush", fallback.BracketMatchBorder),
            SearchMatchBackground: Lookup("EditorSearchMatchBackgroundBrush", fallback.SearchMatchBackground),
            ActiveSearchMatchBackground: Lookup("EditorActiveSearchMatchBackgroundBrush", fallback.ActiveSearchMatchBackground),
            ActiveSearchMatchBorder: Lookup("EditorActiveSearchMatchBorderBrush", fallback.ActiveSearchMatchBorder),
            TabstopBackground: Lookup("EditorTabstopBackgroundBrush", fallback.TabstopBackground),
            TabstopBorder: Lookup("EditorTabstopBorderBrush", fallback.TabstopBorder),
            DocumentHighlightReadBackground: Lookup("EditorDocumentHighlightReadBrush", fallback.DocumentHighlightReadBackground),
            DocumentHighlightWriteBackground: Lookup("EditorDocumentHighlightWriteBrush", fallback.DocumentHighlightWriteBackground),
            StickyHeaderBackground: Lookup("EditorStickyHeaderBackgroundBrush", fallback.StickyHeaderBackground),
            StickyHeaderBorder: Lookup("EditorStickyHeaderBorderBrush", fallback.StickyHeaderBorder),
            OverviewViewportBrush: Lookup("EditorOverviewViewportBrush", fallback.OverviewViewportBrush),
            DiffAddedLineBackground: Lookup("EditorDiffAddedLineBackgroundBrush", fallback.DiffAddedLineBackground),
            DiffDeletedLineBackground: Lookup("EditorDiffDeletedLineBackgroundBrush", fallback.DiffDeletedLineBackground),
            DiffAddedWordBackground: Lookup("EditorDiffAddedWordBackgroundBrush", fallback.DiffAddedWordBackground),
            DiffDeletedWordBackground: Lookup("EditorDiffDeletedWordBackgroundBrush", fallback.DiffDeletedWordBackground),
            DiffDiagonalHatchBrush: Lookup("EditorDiffDiagonalHatchBrush", fallback.DiffDiagonalHatchBrush),
            LinkHoverForeground: Lookup("JewelLinkForegroundBrush", fallback.LinkHoverForeground),
            RainbowBracketBrushes: rainbow,
            SyntaxBrushes: syntax.ToFrozenDictionary());
    }

    private static ImmutableSolidColorBrush Brush(uint argb) => new(Color.FromUInt32(argb));

    private static EditorPalette CreateDark()
    {
        var syntax = new Dictionary<StyleClassId, IBrush>
        {
            [StyleClassId.Keyword] = Brush(0xFFCF8E6D),
            [StyleClassId.ControlKeyword] = Brush(0xFFD886E8),
            [StyleClassId.Type] = Brush(0xFF56B6C2),
            [StyleClassId.Function] = Brush(0xFF56A8F5),
            [StyleClassId.Variable] = Brush(0xFFBCBEC4),
            [StyleClassId.Parameter] = Brush(0xFFE5C07B),
            [StyleClassId.Property] = Brush(0xFFC77DBB),
            [StyleClassId.String] = Brush(0xFF6AAB73),
            [StyleClassId.Number] = Brush(0xFF2AACB8),
            [StyleClassId.Comment] = Brush(0xFF7A7E85),
            [StyleClassId.Operator] = Brush(0xFFBCBEC4),
            [StyleClassId.Punctuation] = Brush(0xFF9DA0A8),
            [StyleClassId.Attribute] = Brush(0xFFB3AE60),
            [StyleClassId.SearchMatch] = Brush(0xFF619955),
        };

        return new EditorPalette(
            Background: Brush(0xFF1E1F22),
            Foreground: Brush(0xFFBCBEC4),
            GutterBackground: Brush(0xFF1E1F22),
            GutterBorder: Brush(0xFF2B2D30),
            GutterForeground: Brush(0xFF5A5D63),
            GutterActiveForeground: Brush(0xFFCED0D6),
            ActiveLineBackground: Brush(0xFF26282E),
            SelectionBackground: Brush(0x662E55A3),
            SelectionUnfocusedBackground: Brush(0x40393B40),
            CaretBrush: Brush(0xFFCED0D6),
            IndentGuideBrush: Brush(0xFF2E3035),
            ActiveIndentGuideBrush: Brush(0xFF626775),
            RulerBrush: Brush(0xFF2B2E36),
            WhitespaceBrush: Brush(0xFF4C5058),
            InlayBackground: Brush(0xFF2B2D30),
            InlayForeground: Brush(0xFF868A91),
            CodeLensForeground: Brush(0xFF7A7E85),
            CodeLensHoverForeground: Brush(0xFF56A8F5),
            FoldBadgeBackground: Brush(0xFF31343B),
            FoldBadgeForeground: Brush(0xFF9DA0A8),
            GhostTextForeground: Brush(0xFF6F737A),
            CompositionUnderline: Brush(0xFF56A8F5),
            ErrorSquiggle: Brush(0xFFF75464),
            WarningSquiggle: Brush(0xFFE0B245),
            InfoSquiggle: Brush(0xFF56A8F5),
            HintSquiggle: Brush(0xFF6F737A),
            BracketMatchBackground: Brush(0x334B6EAF),
            BracketMatchBorder: Brush(0xFF548AF7),
            SearchMatchBackground: Brush(0x48E0B245),
            ActiveSearchMatchBackground: Brush(0x80E0B245),
            ActiveSearchMatchBorder: Brush(0xDCE0B245),
            TabstopBackground: Brush(0x2C56A8F5),
            TabstopBorder: Brush(0xB456A8F5),
            DocumentHighlightReadBackground: Brush(0x333574F0),
            DocumentHighlightWriteBackground: Brush(0x3D499C54),
            StickyHeaderBackground: Brush(0xFF232529),
            StickyHeaderBorder: Brush(0xFF32353C),
            OverviewViewportBrush: Brush(0x26CED0D6),
            DiffAddedLineBackground: Brush(0x38296B3D),
            DiffDeletedLineBackground: Brush(0x38802C36),
            DiffAddedWordBackground: Brush(0x66388E52),
            DiffDeletedWordBackground: Brush(0x66B5404D),
            DiffDiagonalHatchBrush: Brush(0xFF31343B),
            LinkHoverForeground: Brush(0xFF548AF7),
            RainbowBracketBrushes:
            [
                Brush(0xFFE5C07B),
                Brush(0xFFC678DD),
                Brush(0xFF56A8F5),
                Brush(0xFF56B6C2)
            ],
            SyntaxBrushes: syntax.ToFrozenDictionary());
    }

    private static EditorPalette CreateLight()
    {
        var syntax = new Dictionary<StyleClassId, IBrush>
        {
            [StyleClassId.Keyword] = Brush(0xFF0033B3),
            [StyleClassId.ControlKeyword] = Brush(0xFF871094),
            [StyleClassId.Type] = Brush(0xFF00627A),
            [StyleClassId.Function] = Brush(0xFF00627A),
            [StyleClassId.Variable] = Brush(0xFF080808),
            [StyleClassId.Parameter] = Brush(0xFF4A5058),
            [StyleClassId.Property] = Brush(0xFF871094),
            [StyleClassId.String] = Brush(0xFF067D17),
            [StyleClassId.Number] = Brush(0xFF1750EB),
            [StyleClassId.Comment] = Brush(0xFF8C8C8C),
            [StyleClassId.Operator] = Brush(0xFF080808),
            [StyleClassId.Punctuation] = Brush(0xFF383A42),
            [StyleClassId.Attribute] = Brush(0xFF9E880D),
            [StyleClassId.SearchMatch] = Brush(0xFF32593D),
        };

        return new EditorPalette(
            Background: Brush(0xFFFFFFFF),
            Foreground: Brush(0xFF080808),
            GutterBackground: Brush(0xFFFFFFFF),
            GutterBorder: Brush(0xFFEBECF0),
            GutterForeground: Brush(0xFFAEB3C2),
            GutterActiveForeground: Brush(0xFF080808),
            ActiveLineBackground: Brush(0xFFF5F7FA),
            SelectionBackground: Brush(0x55A6D2FF),
            SelectionUnfocusedBackground: Brush(0x44D4D8E0),
            CaretBrush: Brush(0xFF080808),
            IndentGuideBrush: Brush(0xFFEBECF0),
            ActiveIndentGuideBrush: Brush(0xFF969DB0),
            RulerBrush: Brush(0xFFECEEF3),
            WhitespaceBrush: Brush(0xFFBFC4D0),
            InlayBackground: Brush(0xFFEBECF0),
            InlayForeground: Brush(0xFF6C707E),
            CodeLensForeground: Brush(0xFF6C707E),
            CodeLensHoverForeground: Brush(0xFF3574F0),
            FoldBadgeBackground: Brush(0xFFE6E8EE),
            FoldBadgeForeground: Brush(0xFF5A5D6B),
            GhostTextForeground: Brush(0xFF9DA0A8),
            CompositionUnderline: Brush(0xFF3574F0),
            ErrorSquiggle: Brush(0xFFE53935),
            WarningSquiggle: Brush(0xFFD9822B),
            InfoSquiggle: Brush(0xFF3574F0),
            HintSquiggle: Brush(0xFF8C8C8C),
            BracketMatchBackground: Brush(0x3393D9D9),
            BracketMatchBorder: Brush(0xFF3574F0),
            SearchMatchBackground: Brush(0x40FFCC33),
            ActiveSearchMatchBackground: Brush(0x78FFB800),
            ActiveSearchMatchBorder: Brush(0xD8D9822B),
            TabstopBackground: Brush(0x243574F0),
            TabstopBorder: Brush(0xA83574F0),
            DocumentHighlightReadBackground: Brush(0x2A3574F0),
            DocumentHighlightWriteBackground: Brush(0x2E369650),
            StickyHeaderBackground: Brush(0xFFF8F9FC),
            StickyHeaderBorder: Brush(0xFFDCE0E8),
            OverviewViewportBrush: Brush(0x22383A42),
            DiffAddedLineBackground: Brush(0x44A8E6B8),
            DiffDeletedLineBackground: Brush(0x44F7B7BE),
            DiffAddedWordBackground: Brush(0x6670D28B),
            DiffDeletedWordBackground: Brush(0x66F0828E),
            DiffDiagonalHatchBrush: Brush(0xFFDCE0E8),
            LinkHoverForeground: Brush(0xFF3574F0),
            RainbowBracketBrushes:
            [
                Brush(0xFF986801),
                Brush(0xFFA626A4),
                Brush(0xFF2065D1),
                Brush(0xFF0184BC)
            ],
            SyntaxBrushes: syntax.ToFrozenDictionary());
    }
}
