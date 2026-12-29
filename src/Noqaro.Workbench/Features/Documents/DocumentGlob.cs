using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using DotNet.Globbing;
using Zio;

namespace Noqaro.Workbench.Documents;

public readonly record struct DocumentGlobSpecificity(int Tier, int SegmentDetail, int LiteralLength)
    : IComparable<DocumentGlobSpecificity>
{
    public int CompareTo(DocumentGlobSpecificity other)
    {
        int tier = Tier.CompareTo(other.Tier);
        if (tier != 0)
            return tier;

        int detail = SegmentDetail.CompareTo(other.SegmentDetail);
        return detail != 0 ? detail : LiteralLength.CompareTo(other.LiteralLength);
    }

    public static bool operator >(DocumentGlobSpecificity left, DocumentGlobSpecificity right) => left.CompareTo(right) > 0;
    public static bool operator <(DocumentGlobSpecificity left, DocumentGlobSpecificity right) => left.CompareTo(right) < 0;
    public static bool operator >=(DocumentGlobSpecificity left, DocumentGlobSpecificity right) => left.CompareTo(right) >= 0;
    public static bool operator <=(DocumentGlobSpecificity left, DocumentGlobSpecificity right) => left.CompareTo(right) <= 0;
}

public sealed class DocumentGlob
{
    private const char Separator = '/';
    private static readonly SearchValues<char> ForbiddenChars = SearchValues.Create("\\:");
    private static readonly SearchValues<char> WildcardChars = SearchValues.Create("*?[");

    public static StringComparison PathComparison { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly GlobOptions GlobOpts = new()
    {
        Evaluation = { CaseInsensitive = PathComparison == StringComparison.OrdinalIgnoreCase }
    };

    private readonly bool _matchWorkspacePath;
    private readonly Glob _glob;
    private readonly Glob? _rootFallbackGlob;

    public DocumentGlob(string pattern)
    {
        if (!IsValid(pattern))
            throw new ArgumentException($"Invalid document glob pattern '{pattern}'.", nameof(pattern));

        var normalized = pattern.Trim();
        Pattern = normalized;
        _matchWorkspacePath = normalized.Contains(Separator);
        _glob = Glob.Parse(normalized, GlobOpts);
        // Leading "**/" globs (e.g. "**/*.ext") must also match root-level files without re-parsing per check.
        _rootFallbackGlob = normalized.StartsWith("**/", StringComparison.Ordinal)
            ? Glob.Parse(normalized[3..], GlobOpts)
            : null;
        Specificity = GetSpecificity(normalized);
    }

    public string Pattern { get; }
    public DocumentGlobSpecificity Specificity { get; }

    public static bool TryCreate(string? pattern, [NotNullWhen(true)] out DocumentGlob? glob)
    {
        if (!IsValid(pattern))
        {
            glob = null;
            return false;
        }

        glob = new DocumentGlob(pattern!);
        return true;
    }

    public static bool IsValid(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;

        ReadOnlySpan<char> span = pattern.AsSpan().Trim();
        if (span.IndexOfAny(ForbiddenChars) >= 0)
            return false;

        foreach (char c in span)
        {
            if (char.IsControl(c))
                return false;
        }

        foreach (var range in span.Split(Separator))
        {
            var seg = span[range];
            if (seg.IsEmpty || seg is "." or "..")
                return false;
        }

        return true;
    }

    public static DocumentGlobSpecificity GetSpecificity(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return default;

        ReadOnlySpan<char> trimmed = pattern.AsSpan().Trim().TrimStart(Separator);
        bool hasWildcard = trimmed.IndexOfAny(WildcardChars) >= 0;
        bool hasSeparator = trimmed.Contains(Separator);
        int literalLength = 0;
        foreach (char ch in trimmed)
        {
            if (!WildcardChars.Contains(ch))
                literalLength++;
        }

        if (!hasWildcard)
        {
            int segments = trimmed.Count(Separator) + 1;
            return new DocumentGlobSpecificity(hasSeparator ? 5 : 4, segments, literalLength);
        }

        if (trimmed is "*" or "**" or "**/*")
            return new DocumentGlobSpecificity(0, 0, 0);

        if (hasSeparator)
        {
            int fixedSegments = 0;
            foreach (var range in trimmed.Split(Separator))
            {
                if (trimmed[range].IndexOfAny(WildcardChars) < 0)
                    fixedSegments++;
            }

            return new DocumentGlobSpecificity(3, fixedSegments, literalLength);
        }

        if (trimmed.StartsWith("*.", StringComparison.Ordinal) && trimmed[1..].IndexOfAny(WildcardChars) < 0)
            return new DocumentGlobSpecificity(2, trimmed.Count('.'), literalLength);

        return new DocumentGlobSpecificity(1, 0, literalLength);
    }

    public bool Matches(UPath resourcePath, UPath? workspaceRelativePath)
    {
        string? candidate = _matchWorkspacePath
            ? (workspaceRelativePath is { IsNull: false } rel ? rel.FullName.TrimStart(Separator) : null)
            : resourcePath.GetName();
        return !string.IsNullOrEmpty(candidate) && IsGlobMatch(candidate);
    }

    public bool MatchesSamplePath(string samplePath)
    {
        var normalized = samplePath.Trim().Replace('\\', Separator).TrimStart(Separator);
        if (normalized.Length == 0)
            return false;

        int lastSlash = normalized.LastIndexOf(Separator);
        var candidate = _matchWorkspacePath
            ? normalized
            : (lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized);
        return candidate.Length > 0 && IsGlobMatch(candidate);
    }

    private bool IsGlobMatch(string candidate) =>
        _glob.IsMatch(candidate) ||
        (_rootFallbackGlob is not null && !candidate.Contains(Separator) && _rootFallbackGlob.IsMatch(candidate));
}
