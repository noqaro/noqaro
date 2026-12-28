using System.Collections.Immutable;
using Avalonia.Media;
using Generator.Equals;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

public readonly record struct StyleClassId(string Name)
{
    public static StyleClassId Keyword => new("keyword");
    public static StyleClassId ControlKeyword => new("keyword.control");
    public static StyleClassId Type => new("type");
    public static StyleClassId Function => new("function");
    public static StyleClassId Variable => new("variable");
    public static StyleClassId Parameter => new("parameter");
    public static StyleClassId Property => new("property");
    public static StyleClassId String => new("string");
    public static StyleClassId Number => new("number");
    public static StyleClassId Comment => new("comment");
    public static StyleClassId Operator => new("operator");
    public static StyleClassId Punctuation => new("punctuation");
    public static StyleClassId Attribute => new("attribute");
    public static StyleClassId SearchMatch => new("search.match");
    public static StyleClassId BracketMatch => new("bracket.match");
    public static StyleClassId DocumentHighlightRead => new("highlight.read");
    public static StyleClassId DocumentHighlightWrite => new("highlight.write");
    public static StyleClassId DiffAddedWord => new("diff.added.word");
    public static StyleClassId DiffDeletedWord => new("diff.deleted.word");

    public override string ToString() => Name;
}

[Flags]
public enum StyleModifiers : byte
{
    None = 0,
    Bold = 1 << 0,
    Italic = 1 << 1,
    Underline = 1 << 2,
    Strikethrough = 1 << 3,
    Dimmed = 1 << 4
}

public readonly record struct StylePayload(
    StyleClassId StyleClass,
    StyleModifiers Modifiers = StyleModifiers.None);

public sealed record LayerKey<T>(string Name, int Priority)
{
    public static LayerKey<StyleSpan> Syntax => new("syntax", 100);
    public static LayerKey<StyleSpan> Semantic => new("semantic", 200);
    public static LayerKey<StyleSpan> DocumentHighlights => new("document-highlights", 250);
    public static LayerKey<StyleSpan> DiffWordHighlights => new("diff-words", 280);
    public static LayerKey<StyleSpan> SearchHighlights => new("search", 300);
    public static LayerKey<DiagnosticSpan> PrimaryDiagnostics => new("diagnostics", 100);
}

public readonly record struct StyleSpan(
    Interval<ByteOffset> Span,
    StyleClassId StyleClass,
    StyleModifiers Modifiers = StyleModifiers.None);

public enum DiagnosticSeverity : byte
{
    Hint = 0,
    Information = 1,
    Warning = 2,
    Error = 3
}

[Flags]
public enum DiagnosticTag : byte
{
    None = 0,
    Unnecessary = 1 << 0,
    Deprecated = 1 << 1
}

public sealed record NoDiagnosticFix
{
    public static NoDiagnosticFix Instance { get; } = new();
}

public sealed record DiagnosticReplacementFix(string Title, Rope Replacement);

public union DiagnosticFixChoice(
    NoDiagnosticFix,
    DiagnosticReplacementFix) : IEquatable<DiagnosticFixChoice>
{
    public static DiagnosticFixChoice None => NoDiagnosticFix.Instance;
    public bool Equals(DiagnosticFixChoice other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is DiagnosticFixChoice other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(DiagnosticFixChoice left, DiagnosticFixChoice right) => left.Equals(right);
    public static bool operator !=(DiagnosticFixChoice left, DiagnosticFixChoice right) => !left.Equals(right);
}

public readonly record struct DiagnosticPayload(
    DiagnosticSeverity Severity,
    string Message,
    string Code,
    DiagnosticFixChoice SuggestedFix,
    DiagnosticTag Tags = DiagnosticTag.None);

public readonly record struct DiagnosticSpan(
    Interval<ByteOffset> Span,
    DiagnosticSeverity Severity,
    string Message,
    string Code = "",
    DiagnosticFixChoice? SuggestedFix = null,
    DiagnosticTag Tags = DiagnosticTag.None)
{
    public DiagnosticFixChoice EffectiveFix => SuggestedFix ?? DiagnosticFixChoice.None;
}

public readonly record struct FoldPayload(string Placeholder = "⋯");

public readonly record struct FoldRegion(
    Interval<ByteOffset> Span,
    string Placeholder = "⋯");

public readonly record struct InlayHintPayload(
    Affinity Affinity,
    string Text,
    string Tag = "");

public readonly record struct InlayHint(
    ByteOffset Offset,
    string Text,
    Affinity Affinity = Affinity.Backward,
    string Tag = "");

public readonly record struct CodeLensPayload(
    string Title,
    string CommandId = "",
    string Tag = "");

public readonly record struct CodeLens(
    ByteOffset Offset,
    string Title,
    string CommandId = "",
    string Tag = "")
{
    public static CodeLens AtLine(
        Rope text,
        int documentLine,
        string title,
        string commandId = "",
        string tag = "")
    {
        ArgumentNullException.ThrowIfNull(text);
        int clampedLine = Math.Clamp(documentLine, 0, Math.Max(0, text.LineCount - 1));
        return new CodeLens(text.GetLineSpan(clampedLine).Start, title, commandId, tag);
    }
}

public readonly record struct GhostText(ByteOffset Offset, string Text);

public sealed record NoGhostText
{
    public static NoGhostText Instance { get; } = new();
}

public sealed record AnchoredGhostText(Anchor Anchor, string Text)
{
    public GhostText Resolve(CollaborativeBuffer buffer) =>
        new(buffer.ResolveAnchor(Anchor), Text);
}

public union GhostTextState(NoGhostText, AnchoredGhostText) : IEquatable<GhostTextState>
{
    public static GhostTextState None => NoGhostText.Instance;
    public bool IsActive => Value is AnchoredGhostText;
    public bool Equals(GhostTextState other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is GhostTextState other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(GhostTextState left, GhostTextState right) => left.Equals(right);
    public static bool operator !=(GhostTextState left, GhostTextState right) => !left.Equals(right);
}

public readonly record struct DiffAlignmentGap(int AfterDocumentLine, int LineCount);

[Equatable]
public sealed partial record InlineDeletedBlock(
    int BeforeDocumentLine,
    [property: OrderedEquality] ImmutableArray<string> Lines,
    int OriginalStartLine = 0);

public enum BlockPlacement : byte
{
    AboveLine = 0,
    BelowLine = 1
}

public readonly record struct FixedBlockHeight(double Pixels);
public readonly record struct AutoBlockHeight(double InitialEstimate = 48.0);

public union BlockHeightMode(FixedBlockHeight, AutoBlockHeight) : IEquatable<BlockHeightMode>
{
    public static BlockHeightMode Auto => new AutoBlockHeight(48.0);
    public static BlockHeightMode Fixed(double pixels) => new FixedBlockHeight(Math.Max(0.0, pixels));

    public bool Equals(BlockHeightMode other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is BlockHeightMode other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(BlockHeightMode left, BlockHeightMode right) => left.Equals(right);
    public static bool operator !=(BlockHeightMode left, BlockHeightMode right) => !left.Equals(right);
}

public sealed record BlockZone(
    string Id,
    int AnchorLine,
    BlockPlacement Placement,
    object Payload,
    BlockHeightMode HeightMode)
{
    public BlockZone(string id, int anchorLine, BlockPlacement placement, object payload)
        : this(id, anchorLine, placement, payload, BlockHeightMode.Auto)
    {
    }
}

public sealed record AnchoredBlockZone(
    string Id,
    Anchor LineAnchor,
    BlockPlacement Placement,
    object Payload,
    BlockHeightMode HeightMode)
{
    public BlockZone Resolve(CollaborativeBuffer buffer)
    {
        int line = buffer.Text.ToPosition(buffer.ResolveAnchor(LineAnchor)).Line;
        return new BlockZone(Id, line, Placement, Payload, HeightMode);
    }
}

public readonly record struct LineHighlight(int DocumentLine, Color Background);

public readonly record struct AnchoredLineHighlight(Anchor LineAnchor, Color Background)
{
    public LineHighlight Resolve(CollaborativeBuffer buffer) =>
        new(buffer.Text.ToPosition(buffer.ResolveAnchor(LineAnchor)).Line, Background);
}

[Equatable]
public sealed partial record PeerPresence(
    ReplicaId PeerId,
    string DisplayName,
    Color AccentColor,
    [property: OrderedEquality] ImmutableArray<AnchoredSelection> Selections);

public enum EditorWrapMode : byte
{
    Off = 0,
    Viewport = 1,
    Bounded = 2
}

[Equatable]
public sealed partial record EditorViewOptions(
    FontFamily FontFamily,
    double FontSize = 13.5,
    double LineHeightMultiplier = 1.45,
    bool ShowLineNumbers = true,
    bool RelativeLineNumbers = false,
    bool ShowIndentGuides = true,
    bool HighlightActiveIndentGuide = true,
    bool ShowWhitespace = false,
    bool HighlightActiveLine = true,
    bool ColorizeBracketPairs = true,
    bool ShowCodeLens = true,
    bool EnableStickyScroll = true,
    int MaxStickyScrollLines = 4,
    bool ShowOverviewRuler = true,
    bool ScrollBeyondLastLine = true,
    EditorWrapMode WrapMode = EditorWrapMode.Off,
    int WrapColumn = 100,
    [property: IgnoreEquality] ImmutableArray<int> Rulers = default)
{
    [OrderedEquality]
    private ImmutableArray<int> NormalizedRulers => Rulers.IsDefault ? [] : Rulers;

    public static EditorViewOptions Default { get; } = new(
        new FontFamily("fonts:Jewel#JetBrains Mono, fonts:Jewel#Noto Sans SC, JetBrains Mono, Cascadia Mono, Consolas, monospace"),
        Rulers: []);
}

public readonly record struct ViewportMetrics(
    int FirstVisibleLine,
    int LastVisibleLine,
    double VerticalOffset,
    double HorizontalOffset,
    double ViewportWidth,
    double ViewportHeight,
    double ExtentHeight);
