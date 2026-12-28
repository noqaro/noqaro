using Markdig;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Renderers;
using Markdig.Syntax.Inlines;

namespace Noqaro.Controls.Markdown.Markdig;

internal sealed class KeysInline : LeafInline
{
    public required IReadOnlyList<string> Keys { get; init; }
}

internal sealed class KeysInlineParser : InlineParser
{
    public KeysInlineParser()
    {
        OpeningCharacters = ['+'];
    }

    public override bool Match(InlineProcessor processor, ref StringSlice slice)
    {
        if (slice.CurrentChar != '+' || slice.PeekChar(1) != '+')
            return false;

        int start = slice.Start;
        int end = slice.End;
        int cursor = start + 2;

        if (cursor > end || slice.Text[cursor] == '+' || char.IsWhiteSpace(slice.Text[cursor]))
            return false;

        int closePos = -1;
        for (int i = cursor; i < end; i++)
        {
            char c = slice.Text[i];
            if (c == '\r' || c == '\n')
                return false;

            if (c == '+' && slice.Text[i + 1] == '+')
            {
                closePos = i;
                break;
            }
        }

        if (closePos <= cursor)
            return false;

        var raw = slice.Text.AsSpan(cursor, closePos - cursor);
        var keys = new List<string>(4);
        int segStart = 0;
        for (int i = 0; i <= raw.Length; i++)
        {
            if (i == raw.Length || raw[i] == '+')
            {
                var part = raw[segStart..i].Trim();
                if (part.Length > 0)
                    keys.Add(NormalizeKeyName(part));
                segStart = i + 1;
            }
        }

        if (keys.Count == 0)
            return false;

        processor.Inline = new KeysInline { Keys = keys };
        slice.Start = closePos + 2;
        return true;
    }

    private static string NormalizeKeyName(ReadOnlySpan<char> key)
    {
        if (key.Equals("ctrl", StringComparison.OrdinalIgnoreCase) || key.Equals("control", StringComparison.OrdinalIgnoreCase))
            return "Ctrl";
        if (key.Equals("alt", StringComparison.OrdinalIgnoreCase))
            return "Alt";
        if (key.Equals("shift", StringComparison.OrdinalIgnoreCase))
            return "Shift";
        if (key.Equals("cmd", StringComparison.OrdinalIgnoreCase) || key.Equals("command", StringComparison.OrdinalIgnoreCase))
            return "Cmd";
        if (key.Equals("meta", StringComparison.OrdinalIgnoreCase) || key.Equals("win", StringComparison.OrdinalIgnoreCase))
            return "Win";
        if (key.Equals("enter", StringComparison.OrdinalIgnoreCase) || key.Equals("return", StringComparison.OrdinalIgnoreCase))
            return "Enter";
        if (key.Equals("esc", StringComparison.OrdinalIgnoreCase) || key.Equals("escape", StringComparison.OrdinalIgnoreCase))
            return "Esc";
        if (key.Equals("tab", StringComparison.OrdinalIgnoreCase))
            return "Tab";
        if (key.Equals("space", StringComparison.OrdinalIgnoreCase))
            return "Space";
        if (key.Equals("del", StringComparison.OrdinalIgnoreCase) || key.Equals("delete", StringComparison.OrdinalIgnoreCase))
            return "Del";
        if (key.Equals("backspace", StringComparison.OrdinalIgnoreCase))
            return "Backspace";
        if (key.Equals("up", StringComparison.OrdinalIgnoreCase))
            return "↑";
        if (key.Equals("down", StringComparison.OrdinalIgnoreCase))
            return "↓";
        if (key.Equals("left", StringComparison.OrdinalIgnoreCase))
            return "←";
        if (key.Equals("right", StringComparison.OrdinalIgnoreCase))
            return "→";
        if (key.Length == 1 && char.IsAsciiLetterLower(key[0]))
            return char.ToUpperInvariant(key[0]).ToString();
        return key.ToString();
    }
}

internal sealed class KeysInlineExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        if (!pipeline.InlineParsers.Contains<KeysInlineParser>())
            pipeline.InlineParsers.Insert(0, new KeysInlineParser());
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
    }
}

internal sealed class IconInline : LeafInline
{
    public required string Name { get; init; }
}

internal sealed class IconInlineParser : InlineParser
{
    public IconInlineParser()
    {
        OpeningCharacters = [':'];
    }

    public override bool Match(InlineProcessor processor, ref StringSlice slice)
    {
        if (slice.CurrentChar != ':')
            return false;

        int start = slice.Start;
        if (start > 0 && char.IsLetterOrDigit(slice.Text[start - 1]))
            return false;

        const string prefix = ":icon-";
        int end = slice.End;
        if (end - start + 1 <= prefix.Length + 1)
            return false;

        if (!slice.Text.AsSpan(start, prefix.Length).Equals(prefix, StringComparison.Ordinal))
            return false;

        int nameStart = start + prefix.Length;
        int closePos = -1;
        for (int i = nameStart; i <= end; i++)
        {
            char c = slice.Text[i];
            if (c == ':')
            {
                closePos = i;
                break;
            }
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
                return false;
        }

        if (closePos <= nameStart)
            return false;

        string name = slice.Text.Substring(nameStart, closePos - nameStart);
        processor.Inline = new IconInline { Name = name };
        slice.Start = closePos + 1;
        return true;
    }
}

internal sealed class IconInlineExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        if (!pipeline.InlineParsers.Contains<IconInlineParser>())
            pipeline.InlineParsers.Insert(0, new IconInlineParser());
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
    }
}

internal sealed class HardBreakTagInline : LeafInline;

internal sealed class BreakTagInlineParser : InlineParser
{
    public BreakTagInlineParser()
    {
        OpeningCharacters = ['<'];
    }

    public override bool Match(InlineProcessor processor, ref StringSlice slice)
    {
        if (slice.CurrentChar != '<')
            return false;

        int cursor = slice.Start + 1;
        int end = slice.End;
        if (cursor + 2 > end)
            return false;

        char b = slice.Text[cursor];
        char r = slice.Text[cursor + 1];
        if ((b != 'b' && b != 'B') || (r != 'r' && r != 'R'))
            return false;

        cursor += 2;
        while (cursor <= end && slice.Text[cursor] is ' ' or '\t')
            cursor++;

        if (cursor <= end && slice.Text[cursor] == '/')
        {
            cursor++;
            while (cursor <= end && slice.Text[cursor] is ' ' or '\t')
                cursor++;
        }

        if (cursor > end || slice.Text[cursor] != '>')
            return false;

        // Emit a dedicated leaf inline instead of LineBreakInline so Markdig's PipeTableParser
        // does not treat <br> inside a table cell as a row delimiter.
        processor.Inline = new HardBreakTagInline();
        slice.Start = cursor + 1;
        return true;
    }
}

internal sealed class BreakTagInlineExtension : IMarkdownExtension
{
    public void Setup(MarkdownPipelineBuilder pipeline)
    {
        if (!pipeline.InlineParsers.Contains<BreakTagInlineParser>())
            pipeline.InlineParsers.Insert(0, new BreakTagInlineParser());
    }

    public void Setup(MarkdownPipeline pipeline, IMarkdownRenderer renderer)
    {
    }
}
