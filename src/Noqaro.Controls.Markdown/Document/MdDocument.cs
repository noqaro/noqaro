using System.Collections.Immutable;
using Generator.Equals;

namespace Noqaro.Controls.Markdown;

public enum MdAdmonitionKind : byte
{
    Note,
    Tip,
    Important,
    Warning,
    Caution,
}

public enum MdTableAlignment : byte
{
    Left,
    Center,
    Right,
}

[Equatable]
public sealed partial record MdFrontMatter(
    string RawYaml,
    [property: UnorderedEquality] ImmutableDictionary<string, string> Properties);

public sealed record MdOutlineItem(
    int Level,
    string Title,
    string AnchorId,
    int BlockIndex);

public sealed record MdCodeAnnotation(
    int Number,
    int LineIndex,
    MdRichText Content);

public sealed record MdDocument(
    MdFrontMatter? FrontMatter,
    ImmutableArray<MdBlock> Blocks,
    ImmutableArray<MdOutlineItem> Outline,
    ImmutableDictionary<string, int> AnchorToBlockIndex,
    int Version)
{
    public static MdDocument Empty { get; } = new(
        null,
        [],
        [],
        ImmutableDictionary<string, int>.Empty,
        0);

    public static MdDocument Create(params ReadOnlySpan<MdBlock> blocks)
    {
        var arr = new MdBlock[blocks.Length];
        blocks.CopyTo(arr);
        return Create(null, arr);
    }

    public static MdDocument Create(MdFrontMatter? frontMatter, IEnumerable<MdBlock> blocks)
    {
        var list = ImmutableArray.CreateBuilder<MdBlock>();
        var outline = ImmutableArray.CreateBuilder<MdOutlineItem>();
        var anchors = ImmutableDictionary.CreateBuilder<string, int>(StringComparer.OrdinalIgnoreCase);

        int nextId = 1;
        foreach (var raw in blocks)
        {
            var block = raw.BlockId > 0 ? raw : raw with { BlockId = nextId++ };
            int idx = list.Count;
            list.Add(block);

            if (block is MdHeadingBlock h)
            {
                outline.Add(new MdOutlineItem(h.Level, h.Text.PlainText, h.AnchorId, idx));
                if (!string.IsNullOrEmpty(h.AnchorId) && !anchors.ContainsKey(h.AnchorId))
                    anchors[h.AnchorId] = idx;
            }
        }

        var outlineImmutable = outline.ToImmutable();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] is MdTocBlock toc)
                list[i] = toc with { Entries = outlineImmutable };
        }

        return new MdDocument(frontMatter, list.ToImmutable(), outlineImmutable, anchors.ToImmutable(), 1);
    }
}

[Equatable]
public abstract partial record MdBlock([property: IgnoreEquality] int BlockId)
{
    [IgnoreEquality]
    public int SourceStartLine { get; init; }

    [IgnoreEquality]
    public int SourceEndLine { get; init; }
}

[Equatable]
public sealed partial record MdHeadingBlock(
    int BlockId,
    int Level,
    string AnchorId,
    MdRichText Text) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdParagraphBlock(
    int BlockId,
    MdRichText Text) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdCodeBlock(
    int BlockId,
    string? Language,
    string? Title,
    string Code,
    int? StartLineNumber,
    [property: SetEquality] ImmutableHashSet<int> HighlightedLines,
    [property: OrderedEquality] ImmutableArray<MdCodeAnnotation> Annotations) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdQuoteBlock(
    int BlockId,
    [property: OrderedEquality] ImmutableArray<MdBlock> Children) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdListItem(
    string Marker,
    bool? TaskChecked,
    [property: OrderedEquality] ImmutableArray<MdBlock> Children);

[Equatable]
public sealed partial record MdListBlock(
    int BlockId,
    bool IsOrdered,
    [property: OrderedEquality] ImmutableArray<MdListItem> Items) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdAdmonitionBlock(
    int BlockId,
    MdAdmonitionKind Kind,
    string? CustomTitle,
    bool IsCollapsible,
    bool IsExpandedByDefault,
    [property: OrderedEquality] ImmutableArray<MdBlock> Children) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdTabItem(
    string Title,
    [property: OrderedEquality] ImmutableArray<MdBlock> Children);

[Equatable]
public sealed partial record MdTabGroupBlock(
    int BlockId,
    [property: OrderedEquality] ImmutableArray<MdTabItem> Tabs) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdCardItem(
    string Title,
    string? IconName,
    string? Href,
    MdLinkKind LinkKind,
    [property: OrderedEquality] ImmutableArray<MdBlock> Children);

[Equatable]
public sealed partial record MdCardGridBlock(
    int BlockId,
    int? FixedColumns,
    [property: OrderedEquality] ImmutableArray<MdCardItem> Cards) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdMathBlock(
    int BlockId,
    string LaTeX) : MdBlock(BlockId);

public sealed record MdTableCell(MdRichText Content);

[Equatable]
public sealed partial record MdTableRow(
    bool IsHeader,
    [property: OrderedEquality] ImmutableArray<MdTableCell> Cells);

[Equatable]
public sealed partial record MdTableBlock(
    int BlockId,
    [property: OrderedEquality] ImmutableArray<MdTableAlignment> Alignments,
    [property: OrderedEquality] ImmutableArray<MdTableRow> Rows) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdDefinitionItem(
    [property: OrderedEquality] ImmutableArray<MdRichText> Terms,
    [property: OrderedEquality] ImmutableArray<MdBlock> Definitions);

[Equatable]
public sealed partial record MdDefinitionListBlock(
    int BlockId,
    [property: OrderedEquality] ImmutableArray<MdDefinitionItem> Items) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdTocBlock(
    int BlockId,
    [property: OrderedEquality] ImmutableArray<MdOutlineItem> Entries) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdFootnoteItem(
    int Index,
    string Label,
    [property: OrderedEquality] ImmutableArray<MdBlock> Children);

[Equatable]
public sealed partial record MdFootnoteSectionBlock(
    int BlockId,
    [property: OrderedEquality] ImmutableArray<MdFootnoteItem> Items) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdImageBlock(
    int BlockId,
    string Url,
    string Alt,
    string? Caption,
    MdImageThemeFilter ThemeFilter) : MdBlock(BlockId);

[Equatable]
public sealed partial record MdThematicBreakBlock(
    int BlockId) : MdBlock(BlockId);
