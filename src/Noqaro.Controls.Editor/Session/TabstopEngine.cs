using System.Collections.Immutable;
using System.Text;
using Generator.Equals;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

[Equatable]
public sealed partial record TabstopGroup(
    int Index,
    [property: OrderedEquality] ImmutableArray<AnchoredInterval> Spans);

public sealed record NoTabstops
{
    public static NoTabstops Instance { get; } = new();
}

[Equatable]
public sealed partial record ActiveTabstops(
    [property: OrderedEquality] ImmutableArray<TabstopGroup> Groups,
    int ActiveGroupIndex)
{
    public TabstopGroup CurrentGroup => Groups[ActiveGroupIndex];

    public SelectionSet ResolveActiveSelections(CollaborativeBuffer buffer)
    {
        TabstopGroup group = CurrentGroup;
        if (group.Spans.IsEmpty)
            return SelectionSet.Caret(ByteOffset.Zero);

        var ranges = new SelectionRange[group.Spans.Length];
        for (int i = 0; i < group.Spans.Length; i++)
        {
            Interval<ByteOffset> resolved = group.Spans[i].Resolve(buffer);
            ranges[i] = new SelectionRange(resolved.Start, resolved.End);
        }

        return SelectionSet.Canonicalize(ranges);
    }

    public ActiveTabstops WithActiveGroupExpanded(CollaborativeBuffer buffer, int groupIndex)
    {
        if ((uint)groupIndex >= (uint)Groups.Length)
            return this;

        TabstopGroup group = Groups[groupIndex];
        if (group.Spans.IsEmpty)
            return this with { ActiveGroupIndex = groupIndex };

        var expanded = ImmutableArray.CreateBuilder<AnchoredInterval>(group.Spans.Length);
        foreach (AnchoredInterval item in group.Spans)
        {
            Interval<ByteOffset> resolved = item.Resolve(buffer);
            expanded.Add(AnchoredInterval.Capture(buffer, resolved, Affinity.Backward, Affinity.Forward));
        }

        return new ActiveTabstops(
            Groups.SetItem(groupIndex, group with { Spans = expanded.MoveToImmutable() }),
            groupIndex);
    }

    public bool ContainsSelections(CollaborativeBuffer buffer, SelectionSet selections)
    {
        ImmutableArray<AnchoredInterval> spans = CurrentGroup.Spans;
        foreach (SelectionRange range in selections.Ranges)
        {
            bool matched = false;
            foreach (AnchoredInterval anchored in spans)
            {
                Interval<ByteOffset> resolved = anchored.Resolve(buffer);
                if (range.Start >= resolved.Start && range.End <= resolved.End)
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
                return false;
        }

        return true;
    }

    public static TabstopState FromLinkedSpans(
        CollaborativeBuffer buffer,
        ReadOnlySpan<Interval<ByteOffset>> spans)
    {
        if (spans.IsEmpty)
            return TabstopState.None;

        var anchored = ImmutableArray.CreateBuilder<AnchoredInterval>(spans.Length);
        foreach (Interval<ByteOffset> span in spans)
            anchored.Add(AnchoredInterval.Capture(buffer, span, Affinity.Backward, Affinity.Forward));

        return new ActiveTabstops([new TabstopGroup(1, anchored.MoveToImmutable())], 0);
    }

    public static TabstopState FromParsedSnippet(
        CollaborativeBuffer buffer,
        ParsedSnippet parsed,
        ByteOffset insertionStart)
    {
        if (parsed.Tabstops.IsEmpty)
            return TabstopState.None;

        var grouped = new SortedDictionary<int, List<Interval<ByteOffset>>>();
        foreach (ParsedSnippetTabstop stop in parsed.Tabstops)
        {
            int sortKey = stop.Index == 0 ? int.MaxValue : stop.Index;
            if (!grouped.TryGetValue(sortKey, out List<Interval<ByteOffset>>? list))
            {
                list = [];
                grouped[sortKey] = list;
            }

            list.Add(new Interval<ByteOffset>(
                insertionStart + stop.Span.Start.Value,
                insertionStart + stop.Span.End.Value));
        }

        var groups = ImmutableArray.CreateBuilder<TabstopGroup>(grouped.Count);
        bool isFirstGroup = true;
        foreach ((int sortKey, List<Interval<ByteOffset>> spans) in grouped)
        {
            int displayIndex = sortKey == int.MaxValue ? 0 : sortKey;
            var anchored = ImmutableArray.CreateBuilder<AnchoredInterval>(spans.Count);
            foreach (Interval<ByteOffset> interval in spans)
            {
                AnchoredInterval captured = isFirstGroup
                    ? AnchoredInterval.Capture(buffer, interval, Affinity.Backward, Affinity.Forward)
                    : AnchoredInterval.Capture(
                        buffer,
                        interval,
                        Affinity.Forward,
                        interval.IsEmpty ? Affinity.Forward : Affinity.Backward);
                anchored.Add(captured);
            }
            groups.Add(new TabstopGroup(displayIndex, anchored.MoveToImmutable()));
            isFirstGroup = false;
        }

        return new ActiveTabstops(groups.MoveToImmutable(), 0);
    }
}

public union TabstopState(NoTabstops, ActiveTabstops) : IEquatable<TabstopState>
{
    public static TabstopState None => NoTabstops.Instance;
    public bool IsActive => Value is ActiveTabstops;
    public bool Equals(TabstopState other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is TabstopState other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(TabstopState left, TabstopState right) => left.Equals(right);
    public static bool operator !=(TabstopState left, TabstopState right) => !left.Equals(right);
}

public readonly record struct ParsedSnippetTabstop(int Index, Interval<ByteOffset> Span);

public sealed record ParsedSnippet(
    Rope ExpandedText,
    ImmutableArray<ParsedSnippetTabstop> Tabstops);

public static class SnippetParser
{
    public static ParsedSnippet Parse(string snippetText)
    {
        if (string.IsNullOrEmpty(snippetText))
            return new ParsedSnippet(Rope.Empty, []);

        var reader = new SnippetReader(snippetText.AsSpan());
        return reader.Parse();
    }

    private ref struct SnippetReader(ReadOnlySpan<char> source)
    {
        private readonly ReadOnlySpan<char> _source = source;
        private readonly StringBuilder _output = new(source.Length);
        private readonly ImmutableArray<ParsedSnippetTabstop>.Builder _stops = ImmutableArray.CreateBuilder<ParsedSnippetTabstop>();
        private int _pos;
        private int _utf8ByteLen;

        public ParsedSnippet Parse()
        {
            while (_pos < _source.Length)
            {
                char ch = _source[_pos];
                if (ch == '\\' && _pos + 1 < _source.Length)
                {
                    _pos++;
                    AppendNormalized();
                    continue;
                }

                if (ch == '$' && TryReadTabstop())
                    continue;

                AppendNormalized();
            }

            return new ParsedSnippet(Rope.FromChars(_output.ToString()), _stops.ToImmutable());
        }

        private bool TryReadTabstop()
        {
            if (_pos + 1 >= _source.Length)
                return false;

            char next = _source[_pos + 1];
            if (char.IsAsciiDigit(next))
                return TryReadBareTabstop();

            return next == '{' && TryReadBracedTabstop();
        }

        private bool TryReadBareTabstop()
        {
            int cursor = _pos + 1;
            if (!TryReadDigits(ref cursor, out int index))
                return false;

            var offset = new ByteOffset(_utf8ByteLen);
            _stops.Add(new ParsedSnippetTabstop(index, new Interval<ByteOffset>(offset, offset)));
            _pos = cursor;
            return true;
        }

        private bool TryReadBracedTabstop()
        {
            int cursor = _pos + 2;
            if (!TryReadDigits(ref cursor, out int index) || cursor >= _source.Length)
                return false;

            int spanStartByte = _utf8ByteLen;
            if (_source[cursor] == '}')
            {
                var offset = new ByteOffset(spanStartByte);
                _stops.Add(new ParsedSnippetTabstop(index, new Interval<ByteOffset>(offset, offset)));
                _pos = cursor + 1;
                return true;
            }

            return _source[cursor] == ':' && TryReadPlaceholderBody(cursor + 1, index, spanStartByte);
        }

        private bool TryReadPlaceholderBody(int bodyStart, int index, int spanStartByte)
        {
            int savedPos = _pos;
            int savedOutLen = _output.Length;
            int savedByteLen = _utf8ByteLen;

            _pos = bodyStart;
            int depth = 1;

            while (_pos < _source.Length && depth > 0)
            {
                char ch = _source[_pos];
                if (ch == '\\' && _pos + 1 < _source.Length)
                {
                    _pos++;
                    AppendNormalized();
                    continue;
                }

                if (ch == '{')
                {
                    depth++;
                }
                else if (ch == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        _pos++;
                        _stops.Add(new ParsedSnippetTabstop(
                            index,
                            new Interval<ByteOffset>(new ByteOffset(spanStartByte), new ByteOffset(_utf8ByteLen))));
                        return true;
                    }
                }

                AppendNormalized();
            }

            _pos = savedPos;
            _output.Length = savedOutLen;
            _utf8ByteLen = savedByteLen;
            return false;
        }

        private readonly bool TryReadDigits(ref int cursor, out int value)
        {
            int start = cursor;
            while (cursor < _source.Length && char.IsAsciiDigit(_source[cursor]))
                cursor++;

            if (cursor == start)
            {
                value = 0;
                return false;
            }

            return int.TryParse(_source[start..cursor], out value);
        }

        private void AppendNormalized()
        {
            char ch = _source[_pos++];
            if (ch == '\r')
            {
                if (_pos < _source.Length && _source[_pos] == '\n')
                    _pos++;
                _output.Append('\n');
                _utf8ByteLen += 1;
                return;
            }

            if (char.IsHighSurrogate(ch) && _pos < _source.Length && char.IsLowSurrogate(_source[_pos]))
            {
                _output.Append(ch);
                _output.Append(_source[_pos++]);
                _utf8ByteLen += 4;
                return;
            }

            if (char.IsSurrogate(ch))
            {
                _output.Append('\uFFFD');
                _utf8ByteLen += 3;
                return;
            }

            _output.Append(ch);
            _utf8ByteLen += ch < 0x80 ? 1 : (ch < 0x800 ? 2 : 3);
        }
    }
}
