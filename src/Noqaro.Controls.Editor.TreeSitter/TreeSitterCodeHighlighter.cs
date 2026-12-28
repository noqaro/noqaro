using System.Collections.Concurrent;
using System.Collections.Immutable;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Noqaro.Controls.Editor.Themes;
using Noqaro.Jewel.Controls;
using Noqaro.Text;

namespace Noqaro.Controls.Editor.TreeSitter;

/// <summary>
/// Tree-sitter backed <see cref="ICodeSyntaxHighlighter"/> for code blocks.
/// </summary>
public sealed class TreeSitterCodeHighlighter(TreeSitterRegistry? registry = null) : ICodeSyntaxHighlighter, IDisposable
{
    private readonly TreeSitterRegistry _registry = registry ?? TreeSitterRegistry.Default;
    private readonly ConcurrentDictionary<TreeSitterGrammar, ConcurrentBag<TreeSitterParser>> _parserPools = new();
    private int _disposed;

    public void PopulateInlines(InlineCollection target, string code, string? language, bool isDarkTheme)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (string.IsNullOrEmpty(code))
            return;

        if (!_registry.TryGetByLanguageId(language, out TreeSitterGrammar? grammar) || grammar is null)
        {
            CodeSyntaxHighlighter.PopulateInlines(target, code, language, isDarkTheme);
            return;
        }

        EditorPalette palette = isDarkTheme ? EditorPalette.Dark : EditorPalette.Light;
        Rope rope = Rope.FromChars(code);
        ConcurrentBag<TreeSitterParser> pool = _parserPools.GetOrAdd(grammar, static _ => []);
        TreeSitterParser parser = pool.TryTake(out TreeSitterParser? pooled) ? pooled : new TreeSitterParser(grammar);
        ImmutableArray<StyleSpan> spans;
        try
        {
            using SyntaxTreeSnapshot tree = parser.Parse(rope);
            spans = parser.QueryHighlights(tree);
        }
        finally
        {
            if (Volatile.Read(ref _disposed) == 0)
                pool.Add(parser);
            else
                parser.Dispose();
        }

        if (spans.IsEmpty)
        {
            target.Add(new Run(code) { Foreground = palette.Foreground });
            return;
        }

        var sorted = spans.Sort(static (a, b) => a.Span.Start.CompareTo(b.Span.Start));
        ByteOffset cursor = ByteOffset.Zero;

        foreach (StyleSpan styleSpan in sorted)
        {
            ByteOffset start = styleSpan.Span.Start;
            ByteOffset end = styleSpan.Span.End;
            if (end <= cursor || start >= rope.ByteLength)
                continue;
            if (start < cursor)
                start = cursor;
            if (end > rope.ByteLength)
                end = rope.ByteLength;

            if (start > cursor)
                target.Add(new Run(rope.DecodeSlice(new Interval<ByteOffset>(cursor, start))) { Foreground = palette.Foreground });

            IBrush fg = palette.ResolveStyleBrush(styleSpan.StyleClass);
            target.Add(new Run(rope.DecodeSlice(new Interval<ByteOffset>(start, end))) { Foreground = fg });
            cursor = end;
        }

        if (cursor < rope.ByteLength)
            target.Add(new Run(rope.DecodeSlice(new Interval<ByteOffset>(cursor, rope.ByteLength))) { Foreground = palette.Foreground });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        foreach (ConcurrentBag<TreeSitterParser> pool in _parserPools.Values)
        {
            while (pool.TryTake(out TreeSitterParser? parser))
                parser.Dispose();
        }

        _parserPools.Clear();
    }
}
