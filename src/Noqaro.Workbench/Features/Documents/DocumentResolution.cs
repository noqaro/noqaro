using System.Collections.Immutable;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Documents;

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

public sealed record DocumentModelDescriptor(
    DocumentModelId ModelId,
    ScopedLocalizationKey DisplayName,
    ContributionOrigin Origin,
    bool CanCreateNew = false);

public sealed record EditorAssociationDescriptor
{
    public EditorAssociationDescriptor(EditorId editorId, string pattern, ContributionOrigin origin)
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

public sealed record EditorDescriptor(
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

public sealed record EditorCandidate(
    EditorDescriptor Editor,
    bool IsPatternMatched)
{
    public EditorId EditorId => Editor.EditorId;
    public DocumentModelId ModelId => Editor.ModelId;
    public ScopedLocalizationKey EditorName => Editor.EditorName;
    public ScopedLocalizationKey ModelName => Editor.ModelName;
    public ContributionOrigin Origin => Editor.Origin;
    public IconSource Icon => Editor.Icon;
    public string ModeSummary => Editor.ModeSummary;

    public override string ToString() => Editor.ToString();
}

public closed record ResourceResolutionReason
{
    public sealed record ExplicitChoiceRequested : ResourceResolutionReason
    {
        private ExplicitChoiceRequested() { }
        public static ExplicitChoiceRequested Instance { get; } = new();
    }

    public sealed record NoPatternMatched : ResourceResolutionReason
    {
        private NoPatternMatched() { }
        public static NoPatternMatched Instance { get; } = new();
    }

    public sealed record AmbiguousPatterns(ImmutableArray<EditorDescriptor> TiedEditors) : ResourceResolutionReason;
}

public closed record ResourceResolution
{
    public abstract ImmutableArray<EditorCandidate> Candidates { get; init; }

    public EditorDescriptor? AutomaticEditor => (this as Automatic)?.Editor;

    public sealed record Automatic(
        EditorDescriptor Editor,
        ImmutableArray<EditorCandidate> Candidates) : ResourceResolution;

    public sealed record RequiresSelection(
        ResourceResolutionReason Reason,
        ImmutableArray<EditorCandidate> Candidates) : ResourceResolution;
}

public sealed record SamplePathMatched(
    EditorDescriptor Editor,
    string MatchedPattern,
    bool IsUserRule);

public sealed record SamplePathConflict(
    string? MatchedPattern,
    ImmutableArray<EditorDescriptor> ConflictingEditors);

public sealed record SamplePathUnmatched
{
    private SamplePathUnmatched() { }
    public static SamplePathUnmatched Instance { get; } = new();
}

public union SamplePathResolution(
    SamplePathMatched,
    SamplePathConflict,
    SamplePathUnmatched);

public sealed record DefaultPatternAssociation(
    EditorDescriptor Editor,
    ImmutableArray<EditorDescriptor> DeclaredEditors);

public sealed record ModifiedPatternAssociation(
    EditorDescriptor Editor,
    EditorAssociationRule UserRule,
    ImmutableArray<EditorDescriptor> DeclaredEditors,
    ImmutableArray<EditorDescriptor> WinningDefaultEditors);

public sealed record CustomPatternAssociation(
    EditorDescriptor Editor,
    EditorAssociationRule UserRule);

public sealed record ConflictingPatternAssociation(
    ImmutableArray<EditorDescriptor> ConflictingEditors,
    ImmutableArray<EditorDescriptor> DeclaredEditors);

public sealed record UnavailablePatternAssociation(
    EditorAssociationRule UserRule,
    ImmutableArray<EditorDescriptor> DeclaredEditors,
    ImmutableArray<EditorDescriptor> WinningDefaultEditors);

public union PatternAssociationState(
    DefaultPatternAssociation,
    ModifiedPatternAssociation,
    CustomPatternAssociation,
    ConflictingPatternAssociation,
    UnavailablePatternAssociation);

public sealed record PatternAssociationEntry(
    string Pattern,
    PatternAssociationState State)
{
    public EditorDescriptor? ResolvedEditor => State.Value switch
    {
        DefaultPatternAssociation(var ed, _) => ed,
        ModifiedPatternAssociation(var ed, _, _, _) => ed,
        CustomPatternAssociation(var ed, _) => ed,
        _ => null
    };

    public EditorAssociationRule? UserRule => State.Value switch
    {
        ModifiedPatternAssociation(_, var rule, _, _) => rule,
        CustomPatternAssociation(_, var rule) => rule,
        UnavailablePatternAssociation(var rule, _, _) => rule,
        _ => null
    };

    public ImmutableArray<EditorDescriptor> DeclaredEditors => State.Value switch
    {
        DefaultPatternAssociation(_, var declared) => declared,
        ModifiedPatternAssociation(_, _, var declared, _) => declared,
        ConflictingPatternAssociation(_, var declared) => declared,
        UnavailablePatternAssociation(_, var declared, _) => declared,
        _ => []
    };

    public ImmutableArray<EditorDescriptor> WinningDefaultEditors => State.Value switch
    {
        DefaultPatternAssociation(var ed, _) => [ed],
        ModifiedPatternAssociation(_, _, _, var winning) => winning,
        ConflictingPatternAssociation(var conflicting, _) => conflicting,
        UnavailablePatternAssociation(_, _, var winning) => winning,
        _ => []
    };

    public bool IsUserCustomized => UserRule is not null;
    public bool IsConflict => State.Value is ConflictingPatternAssociation;
    public bool IsUnavailable => State.Value is UnavailablePatternAssociation;
    public bool IsCustomPattern =>
        State.Value is CustomPatternAssociation ||
        (State.Value is UnavailablePatternAssociation(_, var declared, _) && declared.IsEmpty);
    public bool CanReset => UserRule is not null && !DeclaredEditors.IsEmpty;
    public bool CanRemove => UserRule is not null && DeclaredEditors.IsEmpty;
}
