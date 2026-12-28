using Markdig;
using Markdig.Parsers;
using Markdig.Renderers;
using Markdig.Syntax;

namespace Noqaro.Controls.Markdown.Markdig;

internal sealed class AdmonitionContainerBlock(BlockParser parser) : ContainerBlock(parser)
{
    public string Kind { get; set; } = "note";
    public string? Title { get; set; }
    public bool IsCollapsible { get; set; }
    public bool IsExpandedByDefault { get; set; } = true;
}

internal sealed class AdmonitionBlockParser : BlockParser
{
    public AdmonitionBlockParser()
    {
        OpeningCharacters = ['!', '?'];
    }

    public override BlockState TryOpen(BlockProcessor processor)
    {
        if (processor.IsCodeIndent)
            return BlockState.None;

        var line = processor.Line;
        var startPos = line.Start;
        char marker = line.CurrentChar;

        if (marker != '!' && marker != '?')
            return BlockState.None;

        int count = 0;
        while (line.CurrentChar == marker && count < 4)
        {
            count++;
            line.NextChar();
        }

        if (count != 3)
            return BlockState.None;

        bool isCollapsible = marker == '?';
        bool isExpandedByDefault = !isCollapsible;

        if (isCollapsible && line.CurrentChar == '+')
        {
            isExpandedByDefault = true;
            line.NextChar();
        }

        if (line.CurrentChar != ' ' && line.CurrentChar != '\t')
            return BlockState.None;

        line.TrimStart();

        int kindStart = line.Start;
        while (!line.IsEmpty && !char.IsWhiteSpace(line.CurrentChar) && line.CurrentChar != '"')
            line.NextChar();

        if (line.Start == kindStart)
            return BlockState.None;

        string kind = line.Text.Substring(kindStart, line.Start - kindStart).Trim().ToLowerInvariant();
        line.TrimStart();

        string? title = null;
        if (!line.IsEmpty && line.CurrentChar == '"')
        {
            line.NextChar();
            int titleStart = line.Start;
            while (!line.IsEmpty && line.CurrentChar != '"')
                line.NextChar();

            if (line.CurrentChar == '"')
            {
                title = line.Text.Substring(titleStart, line.Start - titleStart);
                line.NextChar();
            }
            else
            {
                title = line.Text.Substring(titleStart, line.End - titleStart + 1);
            }
        }

        var block = new AdmonitionContainerBlock(this)
        {
            Kind = kind,
            Title = title,
            IsCollapsible = isCollapsible,
            IsExpandedByDefault = isExpandedByDefault,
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
}

internal sealed class AdmonitionExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        if (!pipeline.BlockParsers.Contains<AdmonitionBlockParser>())
            pipeline.BlockParsers.Insert(0, new AdmonitionBlockParser());
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
    }
}
