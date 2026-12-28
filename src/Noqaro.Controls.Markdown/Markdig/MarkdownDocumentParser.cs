using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.Abbreviations;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Extensions.DefinitionLists;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.TableOfContents;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Extensions.Yaml;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Noqaro.Controls.Markdown.Markdig;

public static class MarkdigMarkdownParser
{
    public static MdDocument Parse(string? markdown) =>
        new MarkdigIncrementalParser().Parse(markdown, isStreaming: false);
}

public sealed class MarkdigStreamBuffer
{
    private readonly StringBuilder _buffer = new();
    private readonly MarkdigIncrementalParser _parser = new();

    public bool IsDirty { get; private set; }

    public void Append(ReadOnlySpan<char> chunk)
    {
        if (chunk.IsEmpty)
            return;
        _buffer.Append(chunk);
        IsDirty = true;
    }

    public void Append(string? chunk)
    {
        if (!string.IsNullOrEmpty(chunk))
            Append(chunk.AsSpan());
    }

    public MdDocument Flush(bool isFinal = false)
    {
        IsDirty = false;
        return _parser.Parse(_buffer.ToString(), isStreaming: !isFinal);
    }

    public void Reset()
    {
        _buffer.Clear();
        _parser.Reset();
        IsDirty = false;
    }
}

public sealed partial class MarkdigIncrementalParser
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UseYamlFrontMatter()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
        .UseAutoLinks()
        .UsePipeTables()
        .UseTaskLists()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough | EmphasisExtraOptions.Marked | EmphasisExtraOptions.Superscript | EmphasisExtraOptions.Subscript)
        .UseListExtras()
        .UseDefinitionLists()
        .UseFootnotes()
        .UseAbbreviations()
        .UseTableOfContents()
        .UseGenericAttributes()
        .UseMathematics()
        .Use<AdmonitionExtension>()
        .Use<TabbedExtension>()
        .Use<CardExtension>()
        .Use<KeysInlineExtension>()
        .Use<IconInlineExtension>()
        .Use<BreakTagInlineExtension>()
        .Build();

    private string _frozenSource = string.Empty;
    private int _frozenLineCount;
    private MdFrontMatter? _frozenFrontMatter;
    private ImmutableArray<MdBlock> _frozenBlocks = [];
    private ImmutableArray<MdBlock> _previousBlocks = [];
    private int _nextBlockId = 1;
    private int _version;

    public MdDocument Parse(string? markdown, bool isStreaming = false)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            ResetIncrementalState();
            return MdDocument.Empty;
        }

        if (isStreaming &&
            _frozenSource.Length > 0 &&
            markdown.StartsWith(_frozenSource, StringComparison.Ordinal) &&
            !StreamingHealer.ContainsGlobalReferences(markdown))
        {
            string tailRaw = markdown[_frozenSource.Length..];
            int localSplit = StreamingHealer.FindStableSplitOffset(tailRaw);
            if (localSplit > 0)
            {
                string newlyFrozen = tailRaw[..localSplit];
                var newlyFrozenDoc = ParseCore(newlyFrozen, isStreaming: false, lineOffset: _frozenLineCount);
                _frozenSource = string.Concat(_frozenSource, newlyFrozen);
                _frozenLineCount += CountLines(newlyFrozen);
                _frozenBlocks = _frozenBlocks.AddRange(newlyFrozenDoc.Blocks);
                tailRaw = tailRaw[localSplit..];
            }

            var tailDoc = ParseCore(tailRaw, isStreaming: true, lineOffset: _frozenLineCount);
            var combinedBlocks = _frozenBlocks.AddRange(tailDoc.Blocks);
            return FinalizeDocument(_frozenFrontMatter, combinedBlocks);
        }

        if (isStreaming && !StreamingHealer.ContainsGlobalReferences(markdown))
        {
            int split = StreamingHealer.FindStableSplitOffset(markdown);
            if (split > 0)
            {
                string prefix = markdown[..split];
                string tail = markdown[split..];
                var prefixDoc = ParseCore(prefix, isStreaming: false, lineOffset: 0);
                _frozenSource = prefix;
                _frozenLineCount = CountLines(prefix);
                _frozenFrontMatter = prefixDoc.FrontMatter;
                _frozenBlocks = prefixDoc.Blocks;

                var tailDoc = ParseCore(tail, isStreaming: true, lineOffset: _frozenLineCount);
                var combined = _frozenBlocks.AddRange(tailDoc.Blocks);
                return FinalizeDocument(_frozenFrontMatter, combined);
            }
        }

        ResetIncrementalState();
        var doc = ParseCore(markdown, isStreaming, lineOffset: 0);
        return FinalizeDocument(doc.FrontMatter, doc.Blocks);
    }

    public void Reset() => ResetIncrementalState();

    public void ResetIncrementalState()
    {
        _frozenSource = string.Empty;
        _frozenLineCount = 0;
        _frozenFrontMatter = null;
        _frozenBlocks = [];
    }

    private (MdFrontMatter? FrontMatter, ImmutableArray<MdBlock> Blocks) ParseCore(string source, bool isStreaming, int lineOffset)
    {
        string effective = isStreaming ? StreamingHealer.Heal(source) : source;
        if (string.IsNullOrWhiteSpace(effective))
            return (null, []);

        MarkdownDocument md = global::Markdig.Markdown.Parse(effective, Pipeline);
        var blocks = ConvertContainerBlocks(md, effective, lineOffset, stampSourceLines: true, out MdFrontMatter? frontMatter);
        return (frontMatter, blocks);
    }

    private MdDocument FinalizeDocument(MdFrontMatter? frontMatter, ImmutableArray<MdBlock> blocks)
    {
        var outline = ImmutableArray.CreateBuilder<MdOutlineItem>();
        var anchors = ImmutableDictionary.CreateBuilder<string, int>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < blocks.Length; i++)
        {
            if (blocks[i] is MdHeadingBlock h)
            {
                outline.Add(new MdOutlineItem(h.Level, h.Text.PlainText, h.AnchorId, i));
                if (!string.IsNullOrEmpty(h.AnchorId) && !anchors.ContainsKey(h.AnchorId))
                    anchors[h.AnchorId] = i;
            }
        }

        var outlineImmutable = outline.ToImmutable();
        var populated = blocks;
        for (int i = 0; i < populated.Length; i++)
        {
            if (populated[i] is MdTocBlock toc)
                populated = populated.SetItem(i, toc with { Entries = outlineImmutable });
        }

        var finalBlocks = ReconcileBlockIds(_previousBlocks, populated);
        _previousBlocks = finalBlocks;

        return new MdDocument(
            frontMatter,
            finalBlocks,
            outlineImmutable,
            anchors.ToImmutable(),
            ++_version);
    }

    private ImmutableArray<MdBlock> ConvertContainerChildren(ContainerBlock container, string source) =>
        ConvertContainerBlocks(container, source, lineOffset: 0, stampSourceLines: false, out _);

    private ImmutableArray<MdBlock> ConvertContainerBlocks(
        ContainerBlock container,
        string source,
        int lineOffset,
        bool stampSourceLines,
        out MdFrontMatter? frontMatter,
        int startIndex = 0)
    {
        frontMatter = null;
        var list = ImmutableArray.CreateBuilder<MdBlock>();

        for (int i = startIndex; i < container.Count; i++)
        {
            Block raw = container[i];

            if (stampSourceLines && raw is YamlFrontMatterBlock yaml)
            {
                frontMatter = ParseFrontMatter(yaml);
                continue;
            }

            if (raw is TabContainerBlock)
            {
                var tabs = ImmutableArray.CreateBuilder<MdTabItem>();
                while (i < container.Count && container[i] is TabContainerBlock tabBlock)
                {
                    tabs.Add(new MdTabItem(tabBlock.Title, ConvertContainerChildren(tabBlock, source)));
                    i++;
                }
                i--;

                MdBlock group = new MdTabGroupBlock(_nextBlockId++, tabs.ToImmutable());
                if (stampSourceLines)
                {
                    group = group with
                    {
                        SourceStartLine = lineOffset + raw.Line,
                        SourceEndLine = lineOffset + container[i].Line + CountLinesInSpan(source, container[i].Span),
                    };
                }
                list.Add(group);
                continue;
            }

            if (raw is CardContainerBlock)
            {
                var cards = ImmutableArray.CreateBuilder<MdCardItem>();
                int? fixedCols = null;
                while (i < container.Count && container[i] is CardContainerBlock cardBlock)
                {
                    fixedCols ??= cardBlock.Columns;
                    var linkKind = string.IsNullOrEmpty(cardBlock.Href) ? MdLinkKind.Relative : ClassifyLink(cardBlock.Href);
                    cards.Add(new MdCardItem(
                        cardBlock.Title,
                        cardBlock.IconName,
                        cardBlock.Href,
                        linkKind,
                        ConvertContainerChildren(cardBlock, source)));
                    i++;
                }
                i--;

                MdBlock grid = new MdCardGridBlock(_nextBlockId++, fixedCols, cards.ToImmutable());
                if (stampSourceLines)
                {
                    grid = grid with
                    {
                        SourceStartLine = lineOffset + raw.Line,
                        SourceEndLine = lineOffset + container[i].Line + CountLinesInSpan(source, container[i].Span),
                    };
                }
                list.Add(grid);
                continue;
            }

            if (raw is MathBlock mathBlock)
            {
                MdBlock math = new MdMathBlock(_nextBlockId++, ExtractLeafLines(mathBlock).Trim());
                if (stampSourceLines)
                    math = StampLines(math, mathBlock, source, lineOffset);
                list.Add(math);
                continue;
            }

            if (raw is FencedCodeBlock fenced)
            {
                MdBlock codeBlock = ConvertCodeBlock(fenced, source, container, ref i);
                if (stampSourceLines)
                    codeBlock = StampLines(codeBlock, fenced, source, lineOffset);
                list.Add(codeBlock);
                continue;
            }

            if (raw is ParagraphBlock para && TryExtractImageBlocks(para, source, out var imgBlocks))
            {
                if (stampSourceLines)
                {
                    int sLine = lineOffset + para.Line;
                    int eLine = lineOffset + para.Line + CountLinesInSpan(source, para.Span);
                    foreach (var img in imgBlocks)
                        list.Add(img with { SourceStartLine = sLine, SourceEndLine = eLine });
                }
                else
                {
                    list.AddRange(imgBlocks);
                }
                continue;
            }

            if (ConvertBlock(raw, source) is { } block)
                list.Add(stampSourceLines ? StampLines(block, raw, source, lineOffset) : block);
        }

        return list.ToImmutable();
    }

    private static MdBlock StampLines(MdBlock block, Block raw, string source, int lineOffset) =>
        block with
        {
            SourceStartLine = lineOffset + raw.Line,
            SourceEndLine = lineOffset + raw.Line + CountLinesInSpan(source, raw.Span),
        };

    private MdBlock? ConvertBlock(Block block, string source)
    {
        switch (block)
        {
            case HeadingBlock heading:
                string anchor = heading.TryGetAttributes()?.Id ?? GenerateFallbackAnchor(heading);
                return new MdHeadingBlock(_nextBlockId++, heading.Level, anchor, ConvertInlines(heading.Inline));

            case ParagraphBlock paragraph:
                if (TryExtractStandaloneImage(paragraph, out var imgBlock))
                    return imgBlock;
                return new MdParagraphBlock(_nextBlockId++, ConvertInlines(paragraph.Inline));

            case CodeBlock indentedCode:
                return new MdCodeBlock(
                    _nextBlockId++,
                    null,
                    null,
                    ExtractLeafLines(indentedCode),
                    null,
                    ImmutableHashSet<int>.Empty,
                    []);

            case AdmonitionContainerBlock admonition:
                return new MdAdmonitionBlock(
                    _nextBlockId++,
                    ParseAdmonitionKind(admonition.Kind),
                    admonition.Title,
                    admonition.IsCollapsible,
                    admonition.IsExpandedByDefault,
                    ConvertContainerChildren(admonition, source));

            case QuoteBlock quote:
                return new MdQuoteBlock(_nextBlockId++, ConvertContainerChildren(quote, source));

            case ListBlock list:
                return ConvertList(list, source);

            case Table table:
                return ConvertTable(table);

            case DefinitionList defList:
                return ConvertDefinitionList(defList, source);

            case TableOfContentsBlock:
                return new MdTocBlock(_nextBlockId++, []);

            case FootnoteGroup footnoteGroup:
                return ConvertFootnotes(footnoteGroup, source);

            case ThematicBreakBlock:
                return new MdThematicBreakBlock(_nextBlockId++);

            default:
                return null;
        }
    }

    private MdCodeBlock ConvertCodeBlock(FencedCodeBlock fenced, string source, ContainerBlock parent, ref int index)
    {
        string? language = string.IsNullOrWhiteSpace(fenced.Info) ? null : fenced.Info.Trim();
        ParseCodeArguments(fenced.Arguments, out string? title, out int? startLine, out var highlightedLines);

        string rawCode = ExtractLeafLines(fenced);
        var annotations = ImmutableArray<MdCodeAnnotation>.Empty;

        var markerLines = FindCodeAnnotationMarkers(rawCode, out string cleanedCode);
        if (markerLines.Count > 0 && index + 1 < parent.Count && parent[index + 1] is ListBlock { IsOrdered: true } annList)
        {
            var annBuilder = ImmutableArray.CreateBuilder<MdCodeAnnotation>();
            int itemNum = int.TryParse(annList.OrderedStart, out int s) ? s : 1;
            foreach (Block item in annList)
            {
                if (item is ListItemBlock li && markerLines.TryGetValue(itemNum, out int lineIdx))
                {
                    var rich = ExtractFirstParagraphText(li);
                    annBuilder.Add(new MdCodeAnnotation(itemNum, lineIdx, rich));
                }
                itemNum++;
            }

            if (annBuilder.Count > 0)
            {
                annotations = annBuilder.ToImmutable();
                rawCode = cleanedCode;
                index++;
            }
        }

        return new MdCodeBlock(_nextBlockId++, language, title, rawCode, startLine, highlightedLines, annotations);
    }

    private MdListBlock ConvertList(ListBlock list, string source)
    {
        var items = ImmutableArray.CreateBuilder<MdListItem>();
        int num = int.TryParse(list.OrderedStart, out int start) ? start : 1;

        foreach (Block child in list)
        {
            if (child is not ListItemBlock li)
                continue;

            bool? taskChecked = null;
            if (li.Count > 0 && li[0] is ParagraphBlock { Inline.FirstChild: TaskList tl })
                taskChecked = tl.Checked;

            string marker = list.IsOrdered ? FormatOrderedMarker(num, list.BulletType) : "•";
            items.Add(new MdListItem(marker, taskChecked, ConvertContainerChildren(li, source)));
            num++;
        }

        return new MdListBlock(_nextBlockId++, list.IsOrdered, items.ToImmutable());
    }

    private MdTableBlock ConvertTable(Table table)
    {
        int colCount = table.ColumnDefinitions.Count;
        if (colCount == 0 && table.Count > 0 && table[0] is TableRow firstRow)
            colCount = firstRow.Count;

        var alignments = ImmutableArray.CreateBuilder<MdTableAlignment>(colCount);
        for (int c = 0; c < colCount; c++)
        {
            var align = c < table.ColumnDefinitions.Count ? table.ColumnDefinitions[c].Alignment : null;
            alignments.Add(align switch
            {
                TableColumnAlign.Center => MdTableAlignment.Center,
                TableColumnAlign.Right => MdTableAlignment.Right,
                _ => MdTableAlignment.Left,
            });
        }

        var rows = ImmutableArray.CreateBuilder<MdTableRow>();
        foreach (Block block in table)
        {
            if (block is not TableRow tr)
                continue;

            var cells = ImmutableArray.CreateBuilder<MdTableCell>(colCount);
            for (int c = 0; c < colCount; c++)
            {
                if (c < tr.Count && tr[c] is TableCell cell)
                    cells.Add(new MdTableCell(ExtractCellText(cell)));
                else
                    cells.Add(new MdTableCell(MdRichText.Empty));
            }
            rows.Add(new MdTableRow(tr.IsHeader, cells.ToImmutable()));
        }

        return new MdTableBlock(_nextBlockId++, alignments.ToImmutable(), rows.ToImmutable());
    }

    private MdDefinitionListBlock ConvertDefinitionList(DefinitionList defList, string source)
    {
        var items = ImmutableArray.CreateBuilder<MdDefinitionItem>();
        foreach (Block child in defList)
        {
            if (child is not DefinitionItem di)
                continue;

            var terms = ImmutableArray.CreateBuilder<MdRichText>();
            int defStartIndex = 0;
            while (defStartIndex < di.Count && di[defStartIndex] is DefinitionTerm term)
            {
                terms.Add(ConvertInlines(term.Inline));
                defStartIndex++;
            }

            var defs = ConvertContainerBlocks(di, source, lineOffset: 0, stampSourceLines: false, out _, defStartIndex);
            items.Add(new MdDefinitionItem(terms.ToImmutable(), defs));
        }

        return new MdDefinitionListBlock(_nextBlockId++, items.ToImmutable());
    }

    private MdFootnoteSectionBlock ConvertFootnotes(FootnoteGroup group, string source)
    {
        var items = ImmutableArray.CreateBuilder<MdFootnoteItem>();
        int idx = 1;
        foreach (Block child in group)
        {
            if (child is Footnote fn)
            {
                items.Add(new MdFootnoteItem(fn.Order > 0 ? fn.Order : idx, fn.Label ?? idx.ToString(), ConvertContainerChildren(fn, source)));
                idx++;
            }
        }

        return new MdFootnoteSectionBlock(_nextBlockId++, items.ToImmutable());
    }

    private bool TryExtractImageBlocks(ParagraphBlock paragraph, string source, out List<MdImageBlock> images)
    {
        images = [];
        if (paragraph.Inline is null)
            return false;

        var found = new List<LinkInline>();
        for (Inline? cur = paragraph.Inline.FirstChild; cur is not null; cur = cur.NextSibling)
        {
            if (cur is LinkInline { IsImage: true } link)
            {
                found.Add(link);
            }
            else if (cur is LineBreakInline)
            {
                continue;
            }
            else if (cur is LiteralInline lit && string.IsNullOrWhiteSpace(lit.Content.ToString()))
            {
                continue;
            }
            else
            {
                return false;
            }
        }

        if (found.Count == 0)
            return false;

        foreach (var img in found)
        {
            if (string.IsNullOrWhiteSpace(img.Url))
                continue;

            var (cleanUrl, filter) = ParseImageThemeFilter(img.Url);
            string alt = ExtractPlainText(img);
            string? caption = string.IsNullOrWhiteSpace(img.Title) ? null : img.Title;
            images.Add(new MdImageBlock(_nextBlockId++, cleanUrl, alt, caption, filter));
        }

        return images.Count > 0;
    }

    private bool TryExtractStandaloneImage(ParagraphBlock paragraph, out MdImageBlock? imageBlock)
    {
        imageBlock = null;
        if (paragraph.Inline is null)
            return false;

        LinkInline? img = null;
        for (Inline? cur = paragraph.Inline.FirstChild; cur is not null; cur = cur.NextSibling)
        {
            if (cur is LinkInline { IsImage: true } link && img is null)
            {
                img = link;
            }
            else if (cur is LiteralInline lit && string.IsNullOrWhiteSpace(lit.Content.ToString()))
            {
                continue;
            }
            else
            {
                return false;
            }
        }

        if (img is null || string.IsNullOrWhiteSpace(img.Url))
            return false;

        var (cleanUrl, filter) = ParseImageThemeFilter(img.Url);
        string alt = ExtractPlainText(img);
        string? caption = string.IsNullOrWhiteSpace(img.Title) ? null : img.Title;

        imageBlock = new MdImageBlock(_nextBlockId++, cleanUrl, alt, caption, filter);
        return true;
    }

    private static MdRichText ConvertInlines(ContainerInline? container)
    {
        if (container is null)
            return MdRichText.Empty;

        var sb = new StringBuilder();
        var styles = ImmutableArray.CreateBuilder<MdStyleSpan>();
        var atoms = ImmutableArray.CreateBuilder<MdInlineAtom>();
        var links = ImmutableArray.CreateBuilder<MdLinkSpan>();
        var abbrs = ImmutableArray.CreateBuilder<MdAbbreviationSpan>();
        var fnRefs = ImmutableArray.CreateBuilder<MdFootnoteRefSpan>();

        bool trimNextLeadingSpace = false;
        VisitInlines(container, MdInlineStyle.None, sb, styles, atoms, links, abbrs, fnRefs, ref trimNextLeadingSpace);

        return new MdRichText(
            sb.ToString(),
            styles.ToImmutable(),
            atoms.ToImmutable(),
            links.ToImmutable(),
            abbrs.ToImmutable(),
            fnRefs.ToImmutable());
    }

    private static void VisitInlines(
        ContainerInline container,
        MdInlineStyle currentStyle,
        StringBuilder sb,
        ImmutableArray<MdStyleSpan>.Builder styles,
        ImmutableArray<MdInlineAtom>.Builder atoms,
        ImmutableArray<MdLinkSpan>.Builder links,
        ImmutableArray<MdAbbreviationSpan>.Builder abbrs,
        ImmutableArray<MdFootnoteRefSpan>.Builder fnRefs,
        ref bool trimNextLeadingSpace)
    {
        for (Inline? cur = container.FirstChild; cur is not null; cur = cur.NextSibling)
        {
            switch (cur)
            {
                case LiteralInline literal:
                    string text = literal.Content.ToString();
                    if (trimNextLeadingSpace)
                    {
                        text = text.TrimStart(' ');
                        trimNextLeadingSpace = false;
                    }
                    if (text.Length > 0)
                        AppendStyled(sb, styles, text, currentStyle);
                    break;

                case LineBreakInline lb:
                    trimNextLeadingSpace = false;
                    AppendStyled(sb, styles, lb.IsHard ? "\n" : " ", currentStyle);
                    break;

                case HardBreakTagInline:
                    trimNextLeadingSpace = false;
                    AppendStyled(sb, styles, "\n", currentStyle);
                    break;

                case CodeInline code:
                    trimNextLeadingSpace = false;
                    if (code.Content.Length > 0)
                    {
                        int cStart = sb.Length;
                        AppendStyled(sb, styles, code.Content, currentStyle | MdInlineStyle.Code);
                        atoms.Add(new MdCodeAtom(cStart, code.Content.Length, code.Content, currentStyle | MdInlineStyle.Code));
                    }
                    break;

                case EmphasisInline em:
                    trimNextLeadingSpace = false;
                    var extra = em.DelimiterChar switch
                    {
                        '~' when em.DelimiterCount >= 2 => MdInlineStyle.Strikethrough,
                        '~' => MdInlineStyle.Subscript,
                        '^' => MdInlineStyle.Superscript,
                        '=' => MdInlineStyle.Highlight,
                        _ when em.DelimiterCount >= 2 => MdInlineStyle.Bold,
                        _ => MdInlineStyle.Italic,
                    };
                    VisitInlines(em, currentStyle | extra, sb, styles, atoms, links, abbrs, fnRefs, ref trimNextLeadingSpace);
                    break;

                case KeysInline keys:
                    trimNextLeadingSpace = false;
                    for (int k = 0; k < keys.Keys.Count; k++)
                    {
                        if (k > 0)
                        {
                            int sepStart = sb.Length;
                            AppendStyled(sb, styles, "+", currentStyle);
                            atoms.Add(new MdKeySeparatorAtom(sepStart, 1, currentStyle));
                        }
                        int kStart = sb.Length;
                        string keyText = keys.Keys[k];
                        AppendStyled(sb, styles, keyText, currentStyle);
                        atoms.Add(new MdKeycapAtom(kStart, keyText.Length, keyText, currentStyle));
                    }
                    break;

                case IconInline icon:
                    trimNextLeadingSpace = false;
                    int iconStart = sb.Length;
                    AppendStyled(sb, styles, "\uFFFC", currentStyle);
                    atoms.Add(new MdIconAtom(iconStart, 1, icon.Name, currentStyle));
                    break;

                case MathInline math:
                    trimNextLeadingSpace = false;
                    string latex = math.Content.ToString().Trim();
                    if (latex.Length > 0)
                    {
                        int mStart = sb.Length;
                        AppendStyled(sb, styles, latex, currentStyle);
                        atoms.Add(new MdMathAtom(mStart, latex.Length, latex, currentStyle));
                    }
                    break;

                case AbbreviationInline { Abbreviation: { } abbrDef }:
                    trimNextLeadingSpace = false;
                    string abbrText = abbrDef.Label ?? string.Empty;
                    int aStart = sb.Length;
                    AppendStyled(sb, styles, abbrText, currentStyle | MdInlineStyle.Abbreviation);
                    abbrs.Add(new MdAbbreviationSpan(aStart, abbrText.Length, abbrDef.Text.ToString()));
                    break;

                case FootnoteLink fnLink:
                    trimNextLeadingSpace = false;
                    if (fnLink.IsBackLink)
                        break;
                    string fnText = $"[{fnLink.Index}]";
                    int fStart = sb.Length;
                    AppendStyled(sb, styles, fnText, currentStyle | MdInlineStyle.FootnoteRef | MdInlineStyle.Superscript);
                    fnRefs.Add(new MdFootnoteRefSpan(fStart, fnText.Length, fnLink.Footnote.Label ?? fnLink.Index.ToString(), fnLink.Index));
                    break;

                case LinkInline link when link.IsImage:
                    trimNextLeadingSpace = false;
                    if (!string.IsNullOrWhiteSpace(link.Url))
                    {
                        var (cleanUrl, filter) = ParseImageThemeFilter(link.Url);
                        string alt = ExtractPlainText(link);
                        int imgStart = sb.Length;
                        AppendStyled(sb, styles, "\uFFFC", currentStyle);
                        atoms.Add(new MdImageAtom(imgStart, 1, cleanUrl, alt, filter, currentStyle));
                    }
                    break;

                case LinkInline link when !link.IsImage:
                    trimNextLeadingSpace = false;
                    int lStart = sb.Length;
                    VisitInlines(link, currentStyle | MdInlineStyle.Link, sb, styles, atoms, links, abbrs, fnRefs, ref trimNextLeadingSpace);
                    if (sb.Length == lStart && !string.IsNullOrEmpty(link.Url))
                        AppendStyled(sb, styles, link.Url, currentStyle | MdInlineStyle.Link);

                    var kind = ClassifyLink(link.Url);
                    if (kind == MdLinkKind.External && HasNonObjectText(sb, lStart, sb.Length))
                    {
                        int glyphStart = sb.Length;
                        AppendStyled(sb, styles, "\uFFFC", currentStyle | MdInlineStyle.Link);
                        atoms.Add(new MdExternalLinkGlyphAtom(glyphStart, 1, currentStyle | MdInlineStyle.Link));
                    }

                    if (!string.IsNullOrEmpty(link.Url))
                        links.Add(new MdLinkSpan(lStart, sb.Length - lStart, link.Url, link.Title, kind));
                    break;

                case AutolinkInline autoLink:
                    trimNextLeadingSpace = false;
                    int alStart = sb.Length;
                    string alUrl = autoLink.IsEmail ? $"mailto:{autoLink.Url}" : autoLink.Url;
                    AppendStyled(sb, styles, autoLink.Url, currentStyle | MdInlineStyle.Link);
                    var alKind = ClassifyLink(alUrl);
                    if (alKind == MdLinkKind.External)
                    {
                        int glyphStart = sb.Length;
                        AppendStyled(sb, styles, "\uFFFC", currentStyle | MdInlineStyle.Link);
                        atoms.Add(new MdExternalLinkGlyphAtom(glyphStart, 1, currentStyle | MdInlineStyle.Link));
                    }
                    links.Add(new MdLinkSpan(alStart, sb.Length - alStart, alUrl, null, alKind));
                    break;

                case TaskList:
                    trimNextLeadingSpace = true;
                    break;

                case ContainerInline nested:
                    trimNextLeadingSpace = false;
                    VisitInlines(nested, currentStyle, sb, styles, atoms, links, abbrs, fnRefs, ref trimNextLeadingSpace);
                    break;
            }
        }
    }

    private static bool HasNonObjectText(StringBuilder sb, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (sb[i] != '\uFFFC' && !char.IsWhiteSpace(sb[i]))
                return true;
        }
        return false;
    }

    private static void AppendStyled(StringBuilder sb, ImmutableArray<MdStyleSpan>.Builder styles, string text, MdInlineStyle style)
    {
        int start = sb.Length;
        sb.Append(text);
        if (style != MdInlineStyle.None)
            styles.Add(new MdStyleSpan(start, text.Length, style));
    }

    private static MdRichText ExtractCellText(TableCell cell)
    {
        if (cell.Count == 1 && cell[0] is ParagraphBlock singlePara)
            return ConvertInlines(singlePara.Inline);

        var sb = new StringBuilder();
        var styles = ImmutableArray.CreateBuilder<MdStyleSpan>();
        var atoms = ImmutableArray.CreateBuilder<MdInlineAtom>();
        var links = ImmutableArray.CreateBuilder<MdLinkSpan>();
        var abbrs = ImmutableArray.CreateBuilder<MdAbbreviationSpan>();
        var fnRefs = ImmutableArray.CreateBuilder<MdFootnoteRefSpan>();

        bool first = true;
        foreach (Block b in cell)
        {
            if (b is ParagraphBlock p && p.Inline is not null)
            {
                if (!first)
                    sb.Append('\n');
                first = false;
                bool trim = false;
                VisitInlines(p.Inline, MdInlineStyle.None, sb, styles, atoms, links, abbrs, fnRefs, ref trim);
            }
        }

        return new MdRichText(sb.ToString(), styles.ToImmutable(), atoms.ToImmutable(), links.ToImmutable(), abbrs.ToImmutable(), fnRefs.ToImmutable());
    }

    private static MdRichText ExtractFirstParagraphText(ListItemBlock li)
    {
        foreach (Block b in li)
        {
            if (b is ParagraphBlock p)
                return ConvertInlines(p.Inline);
        }
        return MdRichText.Empty;
    }

    private static MdFrontMatter ParseFrontMatter(YamlFrontMatterBlock yaml)
    {
        string raw = ExtractLeafLines(yaml);
        var props = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string line in raw.Split('\n'))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0)
                continue;

            string key = line[..colon].Trim();
            string val = line[(colon + 1)..].Trim().Trim('"', '\'');
            if (key.Length > 0)
                props[key] = val;
        }

        return new MdFrontMatter(raw, props.ToImmutable());
    }

    private static void ParseCodeArguments(
        string? arguments,
        out string? title,
        out int? startLine,
        out ImmutableHashSet<int> highlightedLines)
    {
        title = null;
        startLine = null;
        highlightedLines = ImmutableHashSet<int>.Empty;

        if (string.IsNullOrWhiteSpace(arguments))
            return;

        var titleMatch = TitleArgRegex().Match(arguments);
        if (titleMatch.Success)
            title = titleMatch.Groups[1].Value;

        var linenumsMatch = LineNumsArgRegex().Match(arguments);
        if (linenumsMatch.Success && int.TryParse(linenumsMatch.Groups[1].Value, out int lineNum))
            startLine = Math.Max(1, lineNum);

        var hlMatch = HlLinesArgRegex().Match(arguments);
        if (hlMatch.Success)
        {
            var set = ImmutableHashSet.CreateBuilder<int>();
            foreach (string token in hlMatch.Groups[1].Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries))
            {
                int dash = token.IndexOf('-');
                if (dash > 0 &&
                    int.TryParse(token[..dash], out int from) &&
                    int.TryParse(token[(dash + 1)..], out int to))
                {
                    for (int n = Math.Min(from, to); n <= Math.Max(from, to); n++)
                        set.Add(n);
                }
                else if (int.TryParse(token, out int single))
                {
                    set.Add(single);
                }
            }
            highlightedLines = set.ToImmutable();
        }
    }

    private static Dictionary<int, int> FindCodeAnnotationMarkers(string rawCode, out string cleanedCode)
    {
        var markers = new Dictionary<int, int>();
        var lines = rawCode.Split('\n');
        bool any = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            var match = CodeAnnotationRegex().Match(line);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int num))
            {
                markers[num] = i;
                lines[i] = line[..match.Index].TrimEnd();
                any = true;
            }
        }

        cleanedCode = any ? string.Join('\n', lines) : rawCode;
        return markers;
    }

    private static (string CleanUrl, MdImageThemeFilter Filter) ParseImageThemeFilter(string url)
    {
        if (url.EndsWith("#only-light", StringComparison.OrdinalIgnoreCase))
            return (url[..^"#only-light".Length], MdImageThemeFilter.LightOnly);
        if (url.EndsWith("#only-dark", StringComparison.OrdinalIgnoreCase))
            return (url[..^"#only-dark".Length], MdImageThemeFilter.DarkOnly);
        return (url, MdImageThemeFilter.Both);
    }

    private static MdLinkKind ClassifyLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return MdLinkKind.Relative;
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

    private static MdAdmonitionKind ParseAdmonitionKind(string kind) => kind switch
    {
        "tip" or "hint" or "success" => MdAdmonitionKind.Tip,
        "important" or "info" => MdAdmonitionKind.Important,
        "warning" or "attention" => MdAdmonitionKind.Warning,
        "caution" or "danger" or "error" => MdAdmonitionKind.Caution,
        _ => MdAdmonitionKind.Note,
    };

    private static string FormatOrderedMarker(int number, char bulletType) => bulletType switch
    {
        'a' => $"{(char)('a' + (number - 1) % 26)}.",
        'A' => $"{(char)('A' + (number - 1) % 26)}.",
        'i' => $"{ToRoman(number).ToLowerInvariant()}.",
        'I' => $"{ToRoman(number)}.",
        _ => $"{number}.",
    };

    private static string ToRoman(int number)
    {
        if (number <= 0 || number > 3999)
            return number.ToString();
        ReadOnlySpan<(int Val, string Sym)> map =
        [
            (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"),
            (100, "C"), (90, "XC"), (50, "L"), (40, "XL"),
            (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"),
        ];
        var sb = new StringBuilder();
        foreach (var (val, sym) in map)
        {
            while (number >= val)
            {
                sb.Append(sym);
                number -= val;
            }
        }
        return sb.ToString();
    }

    private static string GenerateFallbackAnchor(HeadingBlock heading)
    {
        string text = ExtractPlainText(heading.Inline);
        var sb = new StringBuilder(text.Length);
        foreach (char c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
                sb.Append(c);
            else if (c is ' ' or '-' or '_')
                sb.Append('-');
        }
        return sb.ToString().Trim('-');
    }

    private static string ExtractPlainText(ContainerInline? container)
    {
        if (container is null)
            return string.Empty;
        var sb = new StringBuilder();
        for (Inline? cur = container.FirstChild; cur is not null; cur = cur.NextSibling)
        {
            switch (cur)
            {
                case LiteralInline lit:
                    sb.Append(lit.Content.ToString());
                    break;
                case CodeInline code:
                    sb.Append(code.Content);
                    break;
                case ContainerInline nested:
                    sb.Append(ExtractPlainText(nested));
                    break;
            }
        }
        return sb.ToString();
    }

    private static string ExtractLeafLines(LeafBlock leaf)
    {
        var lines = leaf.Lines;
        if (lines.Lines is null || lines.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0)
                sb.Append('\n');
            sb.Append(lines.Lines[i].Slice.ToString());
        }
        return sb.ToString();
    }

    private static ImmutableArray<MdBlock> ReconcileBlockIds(ImmutableArray<MdBlock> prev, ImmutableArray<MdBlock> next)
    {
        if (prev.IsEmpty || next.IsEmpty)
            return next;

        int prefix = 0;
        int minLen = Math.Min(prev.Length, next.Length);
        while (prefix < minLen && prev[prefix].Equals(next[prefix]))
            prefix++;

        int suffix = 0;
        while (suffix < minLen - prefix && prev[prev.Length - 1 - suffix].Equals(next[next.Length - 1 - suffix]))
            suffix++;

        if (prefix == 0 && suffix == 0)
            return next;

        var builder = next.ToBuilder();
        for (int i = 0; i < prefix; i++)
        {
            if (builder[i].BlockId != prev[i].BlockId)
                builder[i] = builder[i] with { BlockId = prev[i].BlockId };
        }
        for (int s = 0; s < suffix; s++)
        {
            int pi = prev.Length - 1 - s;
            int ni = next.Length - 1 - s;
            if (builder[ni].BlockId != prev[pi].BlockId)
                builder[ni] = builder[ni] with { BlockId = prev[pi].BlockId };
        }

        return builder.ToImmutable();
    }

    private static int CountLines(string text)
    {
        int count = 0;
        foreach (char c in text)
        {
            if (c == '\n')
                count++;
        }
        return count;
    }

    private static int CountLinesInSpan(string text, SourceSpan span)
    {
        int s = Math.Clamp(span.Start, 0, text.Length);
        int e = Math.Clamp(span.End + 1, s, text.Length);
        int count = 0;
        for (int i = s; i < e; i++)
        {
            if (text[i] == '\n')
                count++;
        }
        return count;
    }

    [GeneratedRegex(@"title=""([^""]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex TitleArgRegex();

    [GeneratedRegex(@"linenums=""(\d+)""", RegexOptions.CultureInvariant)]
    private static partial Regex LineNumsArgRegex();

    [GeneratedRegex(@"hl_lines=""([^""]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex HlLinesArgRegex();

    [GeneratedRegex(@"\s*(?://|#|/\*|<!--)\s*\((\d+)\)\s*(?:\*/|-->)?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex CodeAnnotationRegex();
}
