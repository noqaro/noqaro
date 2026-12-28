using System.Globalization;
using Markdig;
using Markdig.Parsers;
using Markdig.Renderers;
using Markdig.Syntax;

namespace Noqaro.Controls.Markdown.Markdig;

internal sealed class CardContainerBlock(BlockParser parser) : ContainerBlock(parser)
{
    public string Title { get; set; } = string.Empty;
    public string? IconName { get; set; }
    public string? Href { get; set; }
    public int? Columns { get; set; }
}

internal sealed class CardBlockParser : BlockParser
{
    public CardBlockParser()
    {
        OpeningCharacters = [':'];
    }

    public override BlockState TryOpen(BlockProcessor processor)
    {
        if (processor.IsCodeIndent)
            return BlockState.None;

        var line = processor.Line;
        var startPos = line.Start;

        int count = 0;
        while (line.CurrentChar == ':' && count < 4)
        {
            count++;
            line.NextChar();
        }

        if (count != 3)
            return BlockState.None;

        line.TrimStart();

        // Expect "card" keyword followed by whitespace
        if (!TryMatchKeyword(ref line, "card"))
            return BlockState.None;

        if (line.CurrentChar != ' ' && line.CurrentChar != '\t')
            return BlockState.None;

        line.TrimStart();
        if (line.IsEmpty || (line.CurrentChar != '"' && line.CurrentChar != '\''))
            return BlockState.None;

        char quote = line.CurrentChar;
        line.NextChar();
        int titleStart = line.Start;
        while (!line.IsEmpty && line.CurrentChar != quote)
            line.NextChar();

        if (line.CurrentChar != quote)
            return BlockState.None;

        string title = line.Text.Substring(titleStart, line.Start - titleStart);
        line.NextChar();

        string? iconName = null;
        string? href = null;
        int? columns = null;

        line.TrimStart();
        if (!line.IsEmpty && line.CurrentChar == '{')
        {
            line.NextChar();
            int attrStart = line.Start;
            while (!line.IsEmpty && line.CurrentChar != '}')
                line.NextChar();

            if (line.CurrentChar != '}')
                return BlockState.None;

            string attrs = line.Text.Substring(attrStart, line.Start - attrStart);
            ParseAttributes(attrs, out iconName, out href, out columns);
            line.NextChar();
        }

        var block = new CardContainerBlock(this)
        {
            Title = title,
            IconName = iconName,
            Href = href,
            Columns = columns,
            Column = processor.Column,
            Span = new SourceSpan(startPos, line.End),
        };

        processor.NewBlocks.Push(block);
        return BlockState.ContinueDiscard;
    }

    public override BlockState TryContinue(BlockProcessor processor, Block block)
    {
        if (processor.IsBlankLine)
            return BlockState.Continue;

        if (processor.Indent >= 4)
        {
            processor.GoToColumn(processor.ColumnBeforeIndent + 4);
            return BlockState.Continue;
        }

        return BlockState.Break;
    }

    private static bool TryMatchKeyword(ref global::Markdig.Helpers.StringSlice slice, string keyword)
    {
        if (slice.Length < keyword.Length)
            return false;

        for (int i = 0; i < keyword.Length; i++)
        {
            if (char.ToLowerInvariant(slice.PeekChar(i)) != keyword[i])
                return false;
        }

        for (int i = 0; i < keyword.Length; i++)
            slice.NextChar();

        return true;
    }

    private static void ParseAttributes(string attrs, out string? icon, out string? href, out int? cols)
    {
        icon = null;
        href = null;
        cols = null;

        int i = 0;
        while (i < attrs.Length)
        {
            while (i < attrs.Length && char.IsWhiteSpace(attrs[i]))
                i++;
            if (i >= attrs.Length)
                break;

            int keyStart = i;
            while (i < attrs.Length && attrs[i] != '=' && !char.IsWhiteSpace(attrs[i]))
                i++;

            string key = attrs[keyStart..i].Trim();
            while (i < attrs.Length && char.IsWhiteSpace(attrs[i]))
                i++;

            if (i >= attrs.Length || attrs[i] != '=')
                continue;
            i++;

            while (i < attrs.Length && char.IsWhiteSpace(attrs[i]))
                i++;
            if (i >= attrs.Length)
                break;

            string value;
            if (attrs[i] is '"' or '\'')
            {
                char q = attrs[i++];
                int valStart = i;
                while (i < attrs.Length && attrs[i] != q)
                    i++;
                value = attrs[valStart..i];
                if (i < attrs.Length)
                    i++;
            }
            else
            {
                int valStart = i;
                while (i < attrs.Length && !char.IsWhiteSpace(attrs[i]))
                    i++;
                value = attrs[valStart..i];
            }

            if (key.Equals("icon", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
                icon = value;
            else if (key.Equals("href", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
                href = value;
            else if (key.Equals("cols", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(value, CultureInfo.InvariantCulture, out int parsedCols) &&
                     parsedCols is >= 1 and <= 4)
                cols = parsedCols;
        }
    }
}

internal sealed class CardExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        if (!pipeline.BlockParsers.Contains<CardBlockParser>())
            pipeline.BlockParsers.Insert(0, new CardBlockParser());
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
    }
}
