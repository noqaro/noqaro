using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Generator.Equals;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

public readonly record struct SearchOptions(
    bool MatchCase = false,
    bool WholeWord = false,
    bool UseRegex = false,
    bool PreserveCase = false,
    bool SearchInSelection = false)
{
    public static SearchOptions Default => new();
}

public sealed record SearchClosed
{
    public static SearchClosed Instance { get; } = new();
}

[Equatable]
public sealed partial record SearchOpen(
    string Query,
    string Replacement,
    SearchOptions Options,
    bool IsReplaceExpanded,
    [property: OrderedEquality] ImmutableArray<Interval<ByteOffset>> Matches,
    int ActiveMatchIndex,
    string RegexError,
    bool IsLimitReached = false,
    [property: IgnoreEquality] ImmutableArray<AnchoredInterval> SelectionScope = default)
{
    public bool HasRegexError => RegexError.Length > 0;

    [OrderedEquality]
    private ImmutableArray<AnchoredInterval> NormalizedSelectionScope => SelectionScope.IsDefault ? [] : SelectionScope;
}

public union SearchState(SearchClosed, SearchOpen) : IEquatable<SearchState>
{
    public static SearchState Closed => SearchClosed.Instance;
    public bool IsOpen => Value is SearchOpen;
    public bool Equals(SearchState other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is SearchState other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(SearchState left, SearchState right) => left.Equals(right);
    public static bool operator !=(SearchState left, SearchState right) => !left.Equals(right);
}

internal static class SearchEngine
{
    public const int MaxSearchMatches = 20_000;
    private static readonly TimeSpan s_regexMatchTimeout = TimeSpan.FromSeconds(5);

    public static (ImmutableArray<Interval<ByteOffset>> Matches, string RegexError, bool IsLimitReached) FindMatches(
        Rope text,
        string query,
        SearchOptions options,
        ImmutableArray<Interval<ByteOffset>> selectionScopes = default)
    {
        if (string.IsNullOrEmpty(query) || text.IsEmpty)
            return ([], string.Empty, false);

        bool hasScope = options.SearchInSelection && !selectionScopes.IsDefaultOrEmpty;

        ImmutableArray<Interval<ByteOffset>> rawMatches;
        string regexError = string.Empty;
        bool limitReached;

        if (!options.UseRegex && !options.WholeWord)
        {
            if (options.MatchCase)
            {
                byte[] utf8Needle = Encoding.UTF8.GetBytes(query);
                ImmutableArray<Interval<ByteOffset>> hits = text.FindAll(utf8Needle, maxMatches: MaxSearchMatches + 1);
                limitReached = hits.Length > MaxSearchMatches;
                rawMatches = limitReached ? [.. hits.AsSpan(0, MaxSearchMatches)] : hits;
            }
            else if (Ascii.IsValid(query.AsSpan()))
            {
                (rawMatches, limitReached) = FindAsciiIgnoreCaseStreaming(text, query);
            }
            else
            {
                (rawMatches, limitReached) = FindOrdinalIgnoreCase(text, query);
            }
        }
        else
        {
            if (!TryCompileRegex(query, options, out Regex? regex, out regexError))
                return ([], regexError, false);

            string content = text.ToString();
            var results = ImmutableArray.CreateBuilder<Interval<ByteOffset>>();
            limitReached = false;
            try
            {
                foreach (Match match in regex!.Matches(content))
                {
                    if (match.Length == 0)
                        continue;

                    int utf16Start = match.Index;
                    int utf16End = match.Index + match.Length;

                    if (SplitsSurrogatePair(content, utf16Start, utf16End))
                        continue;

                    ByteOffset start = text.ToByteOffset(new Utf16Offset(utf16Start));
                    ByteOffset end = text.ToByteOffset(new Utf16Offset(utf16End));
                    if (start < end)
                    {
                        if (results.Count >= MaxSearchMatches)
                        {
                            limitReached = true;
                            break;
                        }
                        results.Add(new Interval<ByteOffset>(start, end));
                    }
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return ([], EditorLocalization.SearchRegexTimeout, false);
            }

            rawMatches = results.ToImmutable();
        }

        if (!hasScope || rawMatches.IsEmpty)
            return (rawMatches, regexError, limitReached);

        var filtered = ImmutableArray.CreateBuilder<Interval<ByteOffset>>(rawMatches.Length);
        foreach (Interval<ByteOffset> match in rawMatches)
        {
            if (IsInsideAnyScope(match, selectionScopes))
                filtered.Add(match);
        }

        return (filtered.ToImmutable(), regexError, limitReached);
    }

    public static Rope BuildSingleReplacement(
        Rope text,
        Interval<ByteOffset> matchSpan,
        string query,
        string replacement,
        SearchOptions options)
    {
        if (!options.UseRegex && !options.PreserveCase)
            return Rope.FromChars(replacement);

        Regex? regex = null;
        if (options.UseRegex && !TryCompileRegex(query, options, out regex, out _))
            return Rope.FromChars(replacement);

        string matchedText = text.DecodeSlice(matchSpan);
        return Rope.FromChars(ComputeReplacementString(matchedText, replacement, options, regex));
    }

    public static ImmutableArray<Rope> BuildBatchReplacements(
        Rope text,
        ImmutableArray<Interval<ByteOffset>> matches,
        string query,
        string replacement,
        SearchOptions options)
    {
        if (matches.IsEmpty)
            return [];

        if (!options.UseRegex && !options.PreserveCase)
        {
            Rope shared = Rope.FromChars(replacement);
            var uniform = ImmutableArray.CreateBuilder<Rope>(matches.Length);
            for (int i = 0; i < matches.Length; i++)
                uniform.Add(shared);
            return uniform.MoveToImmutable();
        }

        Regex? regex = null;
        if (options.UseRegex)
            TryCompileRegex(query, options, out regex, out _);

        var builder = ImmutableArray.CreateBuilder<Rope>(matches.Length);
        foreach (Interval<ByteOffset> matchSpan in matches)
        {
            string matchedText = text.DecodeSlice(matchSpan);
            builder.Add(Rope.FromChars(ComputeReplacementString(matchedText, replacement, options, regex)));
        }

        return builder.MoveToImmutable();
    }

    private static string ComputeReplacementString(
        string matchedText,
        string replacement,
        SearchOptions options,
        Regex? regex)
    {
        string expanded = replacement;
        if (options.UseRegex && regex is not null && replacement.Contains('$'))
        {
            try
            {
                Match m = regex.Match(matchedText);
                if (m.Success)
                    expanded = m.Result(replacement);
            }
            catch (RegexMatchTimeoutException)
            {
            }
        }

        return options.PreserveCase ? ApplyPreserveCase(matchedText, expanded) : expanded;
    }

    internal static string ApplyPreserveCase(string matchedText, string replacement)
    {
        if (string.IsNullOrEmpty(matchedText) || string.IsNullOrEmpty(replacement))
            return replacement;

        int casedCount = 0;
        int upperCount = 0;
        int lowerCount = 0;
        bool firstIsUpper = false;
        bool firstIsLower = false;

        foreach (Rune rune in matchedText.EnumerateRunes())
        {
            if (Rune.IsUpper(rune))
            {
                if (casedCount == 0) firstIsUpper = true;
                casedCount++;
                upperCount++;
            }
            else if (Rune.IsLower(rune))
            {
                if (casedCount == 0) firstIsLower = true;
                casedCount++;
                lowerCount++;
            }
        }

        if (casedCount == 0)
            return replacement;
        if (upperCount == casedCount && (casedCount > 1 || replacement.Length == 1))
            return replacement.ToUpperInvariant();
        if (lowerCount == casedCount)
            return replacement.ToLowerInvariant();

        if (firstIsUpper)
        {
            bool replacementHasInternalUpper = false;
            for (int i = 1; i < replacement.Length; i++)
            {
                if (char.IsUpper(replacement[i]))
                {
                    replacementHasInternalUpper = true;
                    break;
                }
            }

            return upperCount == 1 && !replacementHasInternalUpper
                ? char.ToUpperInvariant(replacement[0]) + replacement[1..].ToLowerInvariant()
                : char.ToUpperInvariant(replacement[0]) + replacement[1..];
        }

        if (firstIsLower && upperCount > 0)
            return char.ToLowerInvariant(replacement[0]) + replacement[1..];

        return replacement;
    }

    private static bool TryCompileRegex(
        string query,
        SearchOptions options,
        out Regex? regex,
        out string error)
    {
        string pattern = options.UseRegex ? query : Regex.Escape(query);
        if (options.WholeWord)
            pattern = $@"\b(?:{pattern})\b";

        RegexOptions rxOptions = RegexOptions.Multiline | RegexOptions.NonBacktracking;
        if (!options.MatchCase)
            rxOptions |= RegexOptions.IgnoreCase;

        try
        {
            regex = new Regex(pattern, rxOptions, s_regexMatchTimeout);
            error = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            regex = null;
            error = ex.Message;
            return false;
        }
    }

    private static bool IsInsideAnyScope(
        Interval<ByteOffset> match,
        ImmutableArray<Interval<ByteOffset>> scopes)
    {
        foreach (Interval<ByteOffset> scope in scopes)
        {
            if (match.Start >= scope.Start && match.End <= scope.End)
                return true;
        }
        return false;
    }

    private static (ImmutableArray<Interval<ByteOffset>> Matches, bool IsLimitReached) FindAsciiIgnoreCaseStreaming(
        Rope text,
        string asciiQuery)
    {
        int m = asciiQuery.Length;
        Span<byte> needleLower = m <= 256 ? stackalloc byte[m] : new byte[m];
        for (int i = 0; i < m; i++)
            needleLower[i] = ToAsciiLower((byte)asciiQuery[i]);

        var results = ImmutableArray.CreateBuilder<Interval<ByteOffset>>();
        byte firstLower = needleLower[0];
        byte firstUpper = ToAsciiUpper(firstLower);

        if (m == 1)
        {
            int globalOffset = 0;
            foreach (ReadOnlyMemory<byte> chunkMem in text.EnumerateChunks())
            {
                ReadOnlySpan<byte> span = chunkMem.Span;
                int pos = 0;
                while (pos < span.Length)
                {
                    int rel = firstLower == firstUpper
                        ? span[pos..].IndexOf(firstLower)
                        : span[pos..].IndexOfAny(firstLower, firstUpper);
                    if (rel < 0)
                        break;
                    if (results.Count >= MaxSearchMatches)
                        return (results.ToImmutable(), true);

                    var at = new ByteOffset(globalOffset + pos + rel);
                    results.Add(new Interval<ByteOffset>(at, at + 1));
                    pos += rel + 1;
                }
                globalOffset += span.Length;
            }
            return (results.ToImmutable(), false);
        }

        int carryCap = m - 1;
        byte[]? rented = carryCap > 256 ? ArrayPool<byte>.Shared.Rent(carryCap) : null;
        Span<byte> carry = rented is not null ? rented.AsSpan(0, carryCap) : stackalloc byte[carryCap];
        int carryLen = 0;
        int chunkGlobalStart = 0;
        int minAllowedStart = 0;

        try
        {
            foreach (ReadOnlyMemory<byte> chunkMem in text.EnumerateChunks())
            {
                ReadOnlySpan<byte> span = chunkMem.Span;
                if (span.IsEmpty)
                    continue;

                if (carryLen > 0)
                {
                    for (int startInCarry = 0; startInCarry < carryLen; startInCarry++)
                    {
                        int absStart = chunkGlobalStart - carryLen + startInCarry;
                        if (absStart < minAllowedStart)
                            continue;

                        int neededFromSpan = m - (carryLen - startInCarry);
                        if (neededFromSpan > span.Length)
                            break;

                        if (MatchesCrossBoundaryAsciiIgnoreCase(carry[startInCarry..carryLen], span[..neededFromSpan], needleLower))
                        {
                            if (results.Count >= MaxSearchMatches)
                                return (results.ToImmutable(), true);

                            var at = new ByteOffset(absStart);
                            results.Add(new Interval<ByteOffset>(at, at + m));
                            minAllowedStart = absStart + m;
                        }
                    }
                }

                int localPos = Math.Max(0, minAllowedStart - chunkGlobalStart);
                while (localPos + m <= span.Length)
                {
                    int rel = firstLower == firstUpper
                        ? span[localPos..].IndexOf(firstLower)
                        : span[localPos..].IndexOfAny(firstLower, firstUpper);
                    if (rel < 0 || localPos + rel + m > span.Length)
                        break;

                    int candidate = localPos + rel;
                    if (MatchesAsciiIgnoreCase(span.Slice(candidate, m), needleLower))
                    {
                        if (results.Count >= MaxSearchMatches)
                            return (results.ToImmutable(), true);

                        int abs = chunkGlobalStart + candidate;
                        var at = new ByteOffset(abs);
                        results.Add(new Interval<ByteOffset>(at, at + m));
                        minAllowedStart = abs + m;
                        localPos = candidate + m;
                    }
                    else
                    {
                        localPos = candidate + 1;
                    }
                }

                if (span.Length >= carryCap)
                {
                    span[^carryCap..].CopyTo(carry);
                    carryLen = carryCap;
                }
                else
                {
                    int keep = Math.Min(carryLen, carryCap - span.Length);
                    if (keep > 0)
                        carry.Slice(carryLen - keep, keep).CopyTo(carry);
                    span.CopyTo(carry[keep..]);
                    carryLen = keep + span.Length;
                }

                chunkGlobalStart += span.Length;
            }

            return (results.ToImmutable(), false);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static bool MatchesAsciiIgnoreCase(ReadOnlySpan<byte> window, ReadOnlySpan<byte> needleLower)
    {
        for (int i = 0; i < needleLower.Length; i++)
        {
            if (ToAsciiLower(window[i]) != needleLower[i])
                return false;
        }
        return true;
    }

    private static bool MatchesCrossBoundaryAsciiIgnoreCase(
        ReadOnlySpan<byte> prefix,
        ReadOnlySpan<byte> suffix,
        ReadOnlySpan<byte> needleLower)
    {
        for (int i = 0; i < prefix.Length; i++)
        {
            if (ToAsciiLower(prefix[i]) != needleLower[i])
                return false;
        }
        int baseIdx = prefix.Length;
        for (int j = 0; j < suffix.Length; j++)
        {
            if (ToAsciiLower(suffix[j]) != needleLower[baseIdx + j])
                return false;
        }
        return true;
    }

    private static byte ToAsciiLower(byte b) => (uint)(b - 'A') <= ('Z' - 'A') ? (byte)(b + 32) : b;
    private static byte ToAsciiUpper(byte b) => (uint)(b - 'a') <= ('z' - 'a') ? (byte)(b - 32) : b;

    private static (ImmutableArray<Interval<ByteOffset>> Matches, bool IsLimitReached) FindOrdinalIgnoreCase(Rope text, string query)
    {
        string content = text.ToString();
        ReadOnlySpan<char> span = content.AsSpan();
        ReadOnlySpan<char> needle = query.AsSpan();
        var results = ImmutableArray.CreateBuilder<Interval<ByteOffset>>();

        int pos = 0;
        while (pos <= span.Length - needle.Length)
        {
            int rel = span[pos..].IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (rel < 0)
                break;

            int utf16Start = pos + rel;
            int utf16End = utf16Start + needle.Length;

            if (!SplitsSurrogatePair(content, utf16Start, utf16End))
            {
                ByteOffset start = text.ToByteOffset(new Utf16Offset(utf16Start));
                ByteOffset end = text.ToByteOffset(new Utf16Offset(utf16End));
                if (start < end)
                {
                    if (results.Count >= MaxSearchMatches)
                        return (results.ToImmutable(), true);
                    results.Add(new Interval<ByteOffset>(start, end));
                }
                pos = utf16End;
            }
            else
            {
                pos = utf16Start + 1;
            }
        }

        return (results.ToImmutable(), false);
    }

    private static bool SplitsSurrogatePair(string content, int utf16Start, int utf16End) =>
        (utf16Start > 0 && char.IsLowSurrogate(content[utf16Start]) && char.IsHighSurrogate(content[utf16Start - 1])) ||
        (utf16End < content.Length && char.IsLowSurrogate(content[utf16End]) && char.IsHighSurrogate(content[utf16End - 1]));

    public static int SelectNearestMatchIndex(ImmutableArray<Interval<ByteOffset>> matches, ByteOffset anchorOffset)
    {
        if (matches.IsEmpty)
            return -1;

        int lo = 0;
        int hi = matches.Length - 1;
        int candidate = 0;

        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (matches[mid].Start >= anchorOffset)
            {
                candidate = mid;
                hi = mid - 1;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return candidate;
    }

    public static int FindFirstMatchEndingAfter(ImmutableArray<Interval<ByteOffset>> matches, ByteOffset minEndOffset)
    {
        int lo = 0;
        int hi = matches.Length - 1;
        int result = matches.Length;

        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (matches[mid].End > minEndOffset)
            {
                result = mid;
                hi = mid - 1;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return result;
    }
}
