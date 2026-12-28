using Markdig;
using Markdig.Parsers;
using Markdig.Renderers;
using Markdig.Syntax;

namespace Noqaro.Controls.Markdown.Markdig;

internal sealed class TabContainerBlock(BlockParser parser) : ContainerBlock(parser)
{
    public string Title { get; set; } = string.Empty;
}

internal sealed class TabBlockParser : BlockParser
{
    public TabBlockParser()
    {
        OpeningCharacters = ['='];
    }

    public override BlockState TryOpen(BlockProcessor processor)
    {
        if (processor.IsCodeIndent)
            return BlockState.None;

        var line = processor.Line;
        var startPos = line.Start;

        int count = 0;
        while (line.CurrentChar == '=' && count < 4)
        {
            count++;
            line.NextChar();
        }

        if (count != 3)
            return BlockState.None;

        if (line.CurrentChar != ' ' && line.CurrentChar != '\t')
            return BlockState.None;

        line.TrimStart();
        if (line.IsEmpty || line.CurrentChar != '"')
            return BlockState.None;

        line.NextChar();
        int titleStart = line.Start;
        while (!line.IsEmpty && line.CurrentChar != '"')
            line.NextChar();

        if (line.CurrentChar != '"')
            return BlockState.None;

        string title = line.Text.Substring(titleStart, line.Start - titleStart);
        line.NextChar();

        var block = new TabContainerBlock(this)
        {
            Title = title,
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

internal sealed class TabbedExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        if (!pipeline.BlockParsers.Contains<TabBlockParser>())
            pipeline.BlockParsers.Insert(0, new TabBlockParser());
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
    }
}
