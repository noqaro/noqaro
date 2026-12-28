using System.Text;

namespace Noqaro.Controls.Markdown.Markdig;

internal static class StreamingHealer
{
    public static string Heal(string tail)
    {
        if (string.IsNullOrEmpty(tail))
            return tail;

        bool inFence = false;
        char fenceChar = '\0';
        int fenceLength = 0;

        ReadOnlySpan<char> span = tail.AsSpan();
        int lineStart = 0;
        for (int i = 0; i <= span.Length; i++)
        {
            if (i == span.Length || span[i] == '\n')
            {
                var line = span[lineStart..i].TrimEnd('\r');
                var trimmed = line.TrimStart();

                if (!inFence)
                {
                    if (TryGetFence(trimmed, out char ch, out int len))
                    {
                        inFence = true;
                        fenceChar = ch;
                        fenceLength = len;
                    }
                }
                else
                {
                    if (IsClosingFence(trimmed, fenceChar, fenceLength))
                    {
                        inFence = false;
                        fenceChar = '\0';
                        fenceLength = 0;
                    }
                }

                lineStart = i + 1;
            }
        }

        if (inFence)
        {
            var sb = new StringBuilder(tail.Length + fenceLength + 2);
            sb.Append(tail);
            if (!tail.EndsWith('\n'))
                sb.Append('\n');
            sb.Append(fenceChar, fenceLength);
            return sb.ToString();
        }

        int lastNewline = tail.LastIndexOf('\n');
        var lastLine = lastNewline >= 0 ? span[(lastNewline + 1)..] : span;
        var suffix = ComputeInlineClosure(lastLine);
        return suffix.Length == 0 ? tail : string.Concat(tail, suffix);
    }

    private static bool TryGetFence(ReadOnlySpan<char> trimmed, out char fenceChar, out int length)
    {
        fenceChar = '\0';
        length = 0;
        if (trimmed.Length < 2)
            return false;

        char ch = trimmed[0];
        if (ch == '$')
        {
            if (trimmed[1] != '$')
                return false;
            int dollars = 0;
            while (dollars < trimmed.Length && trimmed[dollars] == '$')
                dollars++;
            if (trimmed[dollars..].IndexOf("$$".AsSpan()) >= 0)
                return false;
            fenceChar = '$';
            length = dollars;
            return true;
        }

        if (trimmed.Length < 3 || (ch != '`' && ch != '~'))
            return false;

        int count = 0;
        while (count < trimmed.Length && trimmed[count] == ch)
            count++;

        if (count < 3)
            return false;

        if (ch == '`' && trimmed[count..].IndexOf('`') >= 0)
            return false;

        fenceChar = ch;
        length = count;
        return true;
    }

    private static bool IsClosingFence(ReadOnlySpan<char> trimmed, char fenceChar, int minLength)
    {
        if (trimmed.Length < minLength || trimmed[0] != fenceChar)
            return false;

        int count = 0;
        while (count < trimmed.Length && trimmed[count] == fenceChar)
            count++;

        if (count < minLength)
            return false;

        return trimmed[count..].Trim().IsEmpty;
    }

    private static string ComputeInlineClosure(ReadOnlySpan<char> line)
    {
        int backticks = 0;
        bool openBold = false;
        bool openStrike = false;
        bool openMark = false;
        bool openKeys = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\' && i + 1 < line.Length)
            {
                i++;
                continue;
            }

            if (c == '`')
            {
                int run = 1;
                while (i + run < line.Length && line[i + run] == '`')
                    run++;

                if (backticks == 0)
                    backticks = run;
                else if (backticks == run)
                    backticks = 0;

                i += run - 1;
                continue;
            }

            if (backticks > 0)
                continue;

            if (i + 1 < line.Length && line[i + 1] == c)
            {
                switch (c)
                {
                    case '*':
                        openBold = !openBold;
                        i++;
                        break;
                    case '~':
                        openStrike = !openStrike;
                        i++;
                        break;
                    case '=':
                        openMark = !openMark;
                        i++;
                        break;
                    case '+':
                        openKeys = !openKeys;
                        i++;
                        break;
                }
            }
        }

        if (backticks == 0 && !openBold && !openStrike && !openMark && !openKeys)
            return string.Empty;

        var sb = new StringBuilder(12);
        if (backticks > 0)
            sb.Append('`', backticks);
        if (openKeys)
            sb.Append("++");
        if (openMark)
            sb.Append("==");
        if (openStrike)
            sb.Append("~~");
        if (openBold)
            sb.Append("**");
        return sb.ToString();
    }

    public static int FindStableSplitOffset(string markdown)
    {
        if (markdown.Length < 128)
            return 0;

        bool inFence = false;
        char fenceChar = '\0';
        int fenceLength = 0;
        bool inFrontMatter = false;
        int lastStableOffset = 0;
        bool prevBlank = false;

        ReadOnlySpan<char> span = markdown.AsSpan();
        int lineStart = 0;
        int lineIndex = 0;

        for (int i = 0; i <= span.Length; i++)
        {
            if (i == span.Length || span[i] == '\n')
            {
                var line = span[lineStart..i].TrimEnd('\r');
                var trimmed = line.TrimStart();
                bool isBlank = trimmed.IsEmpty;

                if (lineIndex == 0 && trimmed.SequenceEqual("---"))
                {
                    inFrontMatter = true;
                }
                else if (inFrontMatter)
                {
                    if (trimmed.SequenceEqual("---"))
                        inFrontMatter = false;
                }
                else if (!inFence)
                {
                    if (TryGetFence(trimmed, out char ch, out int len))
                    {
                        inFence = true;
                        fenceChar = ch;
                        fenceLength = len;
                    }
                    else if (!isBlank && prevBlank && line.Length > 0 && !char.IsWhiteSpace(line[0])
                        && !trimmed.StartsWith("==="))
                    {
                        lastStableOffset = lineStart;
                    }
                }
                else if (IsClosingFence(trimmed, fenceChar, fenceLength))
                {
                    inFence = false;
                    fenceChar = '\0';
                    fenceLength = 0;
                }

                prevBlank = isBlank;
                lineStart = i + 1;
                lineIndex++;
            }
        }

        return lastStableOffset;
    }

    public static bool ContainsGlobalReferences(string markdown) =>
        markdown.Contains("[^", StringComparison.Ordinal) ||
        markdown.Contains("*[", StringComparison.Ordinal) ||
        markdown.Contains("[TOC]", StringComparison.Ordinal) ||
        markdown.Contains("]:", StringComparison.Ordinal);
}
