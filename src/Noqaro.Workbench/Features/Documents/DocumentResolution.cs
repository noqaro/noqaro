using System.Collections.Immutable;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Documents;

public sealed record DocumentModelDescriptor(
    DocumentModelId ModelId,
    string DisplayName,
    string Source = "Host",
    bool CanCreateNew = false);

public sealed record EditorAssociationDescriptor(
    EditorId EditorId,
    string Pattern,
    string Source = "Host");

public sealed record EditorDescriptor(
    DocumentModelId ModelId,
    EditorId EditorId,
    string ModelName,
    string EditorName,
    bool SupportsConcurrentEditors = false,
    IconSource Icon = default,
    string Source = "Host",
    bool CanCreateNew = false)
{
    public string ModeSummary => SupportsConcurrentEditors
        ? $"{ModelName} (Concurrent)"
        : $"{ModelName} (Exclusive)";

    public override string ToString() => $"{EditorName} ({Source})";
}

public sealed record EditorCandidate(
    EditorDescriptor Editor,
    bool IsPatternMatched)
{
    public EditorId EditorId => Editor.EditorId;
    public DocumentModelId ModelId => Editor.ModelId;
    public string EditorName => Editor.EditorName;
    public string ModelName => Editor.ModelName;
    public string Source => Editor.Source;
    public IconSource Icon => Editor.Icon;
    public string ModeSummary => Editor.ModeSummary;
    public string TooltipText => $"{EditorName} ({Source}) - {ModeSummary}";

    public override string ToString() => $"{EditorName} ({Source})";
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

public sealed record AssociationMatchPreview(
    string SamplePath,
    EditorDescriptor? ResolvedEditor,
    string? MatchedPattern,
    string? RuleSource,
    ImmutableArray<EditorDescriptor> ConflictingEditors,
    string Summary)
{
    public bool IsConflict => !ConflictingEditors.IsDefaultOrEmpty;
}
