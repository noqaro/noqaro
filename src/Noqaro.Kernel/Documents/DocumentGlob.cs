using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using DotNet.Globbing;
using Noqaro.Extensibility;
using Noqaro.Kernel.Localization;
using Zio;

namespace Noqaro.Kernel.Documents;

public readonly record struct DocumentGlobSpecificity(int Tier, int SegmentDetail, int LiteralLength)
    : IComparable<DocumentGlobSpecificity>
{
    public int CompareTo(DocumentGlobSpecificity other)
    {
        var tier = Tier.CompareTo(other.Tier);
        if (tier != 0)
            return tier;

        var detail = SegmentDetail.CompareTo(other.SegmentDetail);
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

        var span = pattern.AsSpan().Trim();
        if (span.IndexOfAny(ForbiddenChars) >= 0)
            return false;

        foreach (var c in span)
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

        var trimmed = pattern.AsSpan().Trim().TrimStart(Separator);
        var hasWildcard = trimmed.IndexOfAny(WildcardChars) >= 0;
        var hasSeparator = trimmed.Contains(Separator);
        var literalLength = 0;
        foreach (var ch in trimmed)
        {
            if (!WildcardChars.Contains(ch))
                literalLength++;
        }

        if (!hasWildcard)
        {
            var segments = trimmed.Count(Separator) + 1;
            return new DocumentGlobSpecificity(hasSeparator ? 5 : 4, segments, literalLength);
        }

        if (trimmed is "*" or "**" or "**/*")
            return new DocumentGlobSpecificity(0, 0, 0);

        if (hasSeparator)
        {
            var fixedSegments = 0;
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
        var candidate = _matchWorkspacePath
            ? (workspaceRelativePath is { IsNull: false } rel ? rel.FullName.TrimStart(Separator) : null)
            : resourcePath.GetName();
        return !string.IsNullOrEmpty(candidate) && IsGlobMatch(candidate);
    }

    public bool MatchesSamplePath(string samplePath)
    {
        var normalized = samplePath.Trim().Replace('\\', Separator).TrimStart(Separator);
        if (normalized.Length == 0)
            return false;

        var lastSlash = normalized.LastIndexOf(Separator);
        var candidate = _matchWorkspacePath
            ? normalized
            : (lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized);
        return candidate.Length > 0 && IsGlobMatch(candidate);
    }

    private bool IsGlobMatch(string candidate) =>
        _glob.IsMatch(candidate) ||
        (_rootFallbackGlob is not null && !candidate.Contains(Separator) && _rootFallbackGlob.IsMatch(candidate));
}

public readonly record struct ContributionOrigin(
    bool IsBuiltIn,
    ExtensionId Owner,
    ScopedLocalizationKey? ProviderName = null)
{
    public static ContributionOrigin BuiltIn(ExtensionId owner = default) =>
        new(IsBuiltIn: true, owner.IsInitialized ? owner : HostContract.WorkbenchOwner, ProviderName: null);

    public static ContributionOrigin Extension(ExtensionId owner, ScopedLocalizationKey? providerName = null) =>
        new(IsBuiltIn: false, owner, providerName);

    public static ContributionOrigin Extension(ExtensionId owner, LocalizationKey providerNameKey) =>
        new(IsBuiltIn: false, owner, new ScopedLocalizationKey(owner, providerNameKey));

    public string? FormatProviderSubtitle(ILocalization localization) =>
        IsBuiltIn
            ? null
            : (ProviderName is { IsInitialized: true } key ? localization[key] : (Owner.IsInitialized ? Owner.Value : null));

    public string FormatDisplayName(ILocalization localization, LocalizationKey builtInKey) =>
        IsBuiltIn
            ? localization[builtInKey]
            : (ProviderName is { IsInitialized: true } key ? localization[key] : Owner.Value);
}

public sealed record RegisteredDocumentModel(
    DocumentModelId ModelId,
    ScopedLocalizationKey DisplayName,
    ContributionOrigin Origin,
    bool CanCreateNew = false);

public sealed record RegisteredEditorAssociation
{
    public RegisteredEditorAssociation(EditorId editorId, string pattern, ContributionOrigin origin)
    {
        if (!DocumentGlob.TryCreate(pattern, out var glob))
            throw new ArgumentException($"Invalid file association pattern '{pattern}'.", nameof(pattern));

        EditorId = editorId;
        Glob = glob;
        Pattern = glob.Pattern;
        Origin = origin;
    }

    public EditorId EditorId { get; }
    public string Pattern { get; }
    public DocumentGlob Glob { get; }
    public ContributionOrigin Origin { get; }
}

public sealed record RegisteredEditor(
    DocumentModelId ModelId,
    EditorId EditorId,
    ScopedLocalizationKey ModelName,
    ScopedLocalizationKey EditorName,
    ContributionOrigin Origin,
    bool SupportsConcurrentEditors = false,
    IconSource Icon = default,
    bool CanCreateNew = false)
{
    public string ModeSummary => SupportsConcurrentEditors
        ? $"{ModelName} (Concurrent)"
        : $"{ModelName} (Exclusive)";

    public override string ToString() =>
        Origin.IsBuiltIn || Origin.ProviderName is not { IsInitialized: true } providerName
            ? EditorName.ToString()
            : $"{EditorName} ({providerName})";
}

public sealed record EditorAssociationRule(string Pattern, EditorId EditorId)
{
    public bool IsValid =>
        DocumentGlob.IsValid(Pattern) &&
        EditorId.IsInitialized;

    public bool HasSamePattern(string pattern) =>
        string.Equals(Pattern.Trim(), pattern.Trim(), DocumentGlob.PathComparison);

    public bool HasSamePattern(EditorAssociationRule other) =>
        HasSamePattern(other.Pattern);
}

public sealed record EditorOpened(DocumentId DocumentId);
public sealed record EditorOpenRejected(DocumentContentRejection Reason);
public sealed record EditorOpenOccupied(string Message);
public union EditorOpenResult(EditorOpened, EditorOpenRejected, EditorOpenOccupied);

public static class EditorOpener
{
    public static async Task<EditorOpenResult> OpenAsync(
        RegisteredEditor editor,
        IDocuments documents,
        IEditors editors,
        ResourceUri resource,
        CancellationToken ct = default)
    {
        var result = await documents.OpenAsync(editor.ModelId, resource, ct).ConfigureAwait(false);
        if (result.Value is DocumentOpenRejected rejected)
            return new EditorOpenRejected(rejected.Reason);
        if (result.Value is DocumentOpenOccupied occupied)
            return new EditorOpenOccupied(occupied.Message);

        var opened = (DocumentOpened<IDocument>)result.Value;
        try
        {
            var showResult = await editors.ShowAsync(opened.Id, editor.EditorId).ConfigureAwait(false);
            if (showResult.Value is EditorShowRejected showRejected)
            {
                await documents.CloseAsync(opened.Id).ConfigureAwait(false);
                return new EditorOpenOccupied(showRejected.Reason);
            }

            return new EditorOpened(opened.Id);
        }
        catch
        {
            try { await documents.CloseAsync(opened.Id).ConfigureAwait(false); }
            catch (InvalidOperationException) { }
            throw;
        }
    }
}
