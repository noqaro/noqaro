using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Workspace;

namespace Noqaro.Workbench.Documents;

/// <summary>
/// Resolves resource paths to registered editors using user association rules
/// (Specificity &gt; Last-added) and extension-declared file associations (Specificity).
/// </summary>
public sealed class EditorResolver(
    ContributionRegistry contributions,
    EditorAssociations preferences,
    WorkspaceAccessPolicy workspace)
{
    public IconSource TryGetEditorIcon(EditorId editorId) =>
        contributions.Current.TryGetEditor(editorId, out var editor) ? editor.Descriptor.Icon : IconSource.None;

    public IconSource ResolveFileIcon(ResourceUri resource) =>
        Resolve(resource, chooseEditor: false).AutomaticEditor?.Icon ?? IconSource.None;

    public ImmutableArray<EditorDescriptor> GetEditors() =>
    [
        .. contributions.Current.EditorDescriptors
            .OrderBy(static e => e.EditorName, StringComparer.CurrentCulture)
            .ThenBy(static e => e.EditorId.Value, StringComparer.Ordinal)
    ];

    public ImmutableArray<EditorDescriptor> GetCreatableEditors() =>
    [
        .. contributions.Current.EditorDescriptors
            .Where(static e => e.CanCreateNew)
            .OrderBy(static e => e.EditorName, StringComparer.CurrentCulture)
            .ThenBy(static e => e.EditorId.Value, StringComparer.Ordinal)
    ];

    public ImmutableArray<EditorAssociationDescriptor> GetExtensionAssociations() =>
        contributions.Current.Associations;

    /// <summary>
    /// Projects the unified catalog of declared and user-configured file association patterns
    /// using the exact same precedence and conflict rules as runtime resource resolution.
    /// </summary>
    public ImmutableArray<PatternAssociationEntry> GetPatternCatalog()
    {
        var snapshot = contributions.Current;
        var comparer = StringComparer.FromComparison(DocumentGlob.PathComparison);
        var buckets = new Dictionary<string, (string CanonicalPattern, List<EditorDescriptor> Declared, EditorAssociationRule? UserRule)>(comparer);

        foreach (var assoc in snapshot.Associations)
        {
            if (!snapshot.TryGetEditor(assoc.EditorId, out var item))
                continue;

            var editor = item.Descriptor;
            if (!buckets.TryGetValue(assoc.Pattern, out var bucket))
            {
                bucket = (assoc.Pattern, [], null);
                buckets[assoc.Pattern] = bucket;
            }

            if (bucket.Declared.All(e => e.EditorId != editor.EditorId))
                bucket.Declared.Add(editor);
        }

        foreach (var rule in preferences.Rules)
        {
            var trimmed = rule.Pattern.Trim();
            if (buckets.TryGetValue(trimmed, out var existing))
                buckets[trimmed] = (existing.CanonicalPattern, existing.Declared, rule);
            else
                buckets[trimmed] = (trimmed, [], rule);
        }

        if (buckets.Count == 0)
            return [];

        var entries = new List<PatternAssociationEntry>(buckets.Count);
        foreach (var (_, (pattern, declaredList, userRule)) in buckets)
        {
            var declared = declaredList
                .OrderBy(static e => e.EditorName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(static e => e.EditorId.Value, StringComparer.Ordinal)
                .ToImmutableArray();

            var winningDefaults = SelectWinningDefaults(declared);
            PatternAssociationState state;

            if (userRule is not null)
            {
                if (snapshot.TryGetEditor(userRule.EditorId, out var userEditorItem))
                {
                    state = declared.IsEmpty
                        ? new CustomPatternAssociation(userEditorItem.Descriptor, userRule)
                        : new ModifiedPatternAssociation(userEditorItem.Descriptor, userRule, declared, winningDefaults);
                }
                else
                {
                    state = new UnavailablePatternAssociation(userRule, declared, winningDefaults);
                }
            }
            else if (winningDefaults.Length == 1)
            {
                state = new DefaultPatternAssociation(winningDefaults[0], declared);
            }
            else
            {
                state = new ConflictingPatternAssociation(winningDefaults, declared);
            }

            entries.Add(new PatternAssociationEntry(pattern, state));
        }

        return
        [
            .. entries
                .OrderByDescending(static e => e.IsConflict || e.IsUnavailable)
                .ThenBy(static e => e.Pattern, StringComparer.OrdinalIgnoreCase)
        ];
    }

    public ResourceResolution Resolve(ResourceUri resource, bool chooseEditor = false)
    {
        var snapshot = contributions.Current;
        var workspacePath = workspace.GetRelativePath(resource);
        var requireCreatable = resource.Scheme == ResourceScheme.Untitled;

        bool IsEligible(EditorId editorId) =>
            snapshot.TryGetEditor(editorId, out var item) && (!requireCreatable || item.Descriptor.CanCreateNew);

        var userMatch = preferences.Match(resource.Path, workspacePath)
            .FirstOrDefault(rule => IsEligible(rule.EditorId));

        HashSet<EditorId> matchedEditors;
        HashSet<EditorId> winningEditors;
        if (userMatch is not null)
        {
            winningEditors = [userMatch.EditorId];
            matchedEditors = [userMatch.EditorId];
            foreach (var ext in snapshot.Associations)
            {
                if (IsEligible(ext.EditorId) && ext.Glob.Matches(resource.Path, workspacePath))
                    matchedEditors.Add(ext.EditorId);
            }
        }
        else
        {
            var extMatch = MatchExtensionEditors(
                snapshot,
                glob => glob.Matches(resource.Path, workspacePath),
                IsEligible);
            winningEditors = extMatch.WinningEditors;
            matchedEditors = extMatch.AllMatchedEditors;
        }

        var candidates = snapshot.EditorDescriptors
            .Where(editor => !requireCreatable || editor.CanCreateNew)
            .Select(editor => new EditorCandidate(editor, matchedEditors.Contains(editor.EditorId)))
            .OrderByDescending(static c => c.IsPatternMatched)
            .ThenBy(static c => c.EditorName, StringComparer.CurrentCulture)
            .ThenBy(static c => c.EditorId.Value, StringComparer.Ordinal)
            .ToImmutableArray();

        if (chooseEditor)
        {
            return new ResourceResolution.RequiresSelection(
                ResourceResolutionReason.ExplicitChoiceRequested.Instance,
                candidates);
        }

        if (winningEditors.Count == 0)
        {
            return new ResourceResolution.RequiresSelection(
                ResourceResolutionReason.NoPatternMatched.Instance,
                candidates);
        }

        if (winningEditors.Count == 1)
        {
            var winner = snapshot.EditorsById[winningEditors.First()].Descriptor;
            return new ResourceResolution.Automatic(winner, candidates);
        }

        var tiedEditors = winningEditors
            .Select(id => snapshot.EditorsById[id].Descriptor)
            .OrderBy(static e => e.EditorName, StringComparer.CurrentCulture)
            .ThenBy(static e => e.EditorId.Value, StringComparer.Ordinal)
            .ToImmutableArray();

        return new ResourceResolution.RequiresSelection(
            new ResourceResolutionReason.AmbiguousPatterns(tiedEditors),
            candidates);
    }

    public SamplePathResolution ResolveSamplePath(string samplePath)
    {
        var snapshot = contributions.Current;
        var trimmed = samplePath.Trim();
        if (trimmed.Length == 0)
            return SamplePathUnmatched.Instance;

        var userMatch = preferences.MatchSamplePath(trimmed)
            .FirstOrDefault(rule => snapshot.TryGetEditor(rule.EditorId, out _));

        if (userMatch is not null)
        {
            var editor = snapshot.EditorsById[userMatch.EditorId].Descriptor;
            return new SamplePathMatched(editor, userMatch.Pattern, IsUserRule: true);
        }

        var extMatch = MatchExtensionEditors(
            snapshot,
            glob => glob.MatchesSamplePath(trimmed));

        if (extMatch.WinningEditors.Count == 0)
            return SamplePathUnmatched.Instance;

        if (extMatch.WinningEditors.Count == 1)
        {
            var editorId = extMatch.WinningEditors.First();
            var editor = snapshot.EditorsById[editorId].Descriptor;
            var pattern = extMatch.WinningPatternByEditor.GetValueOrDefault(editorId, string.Empty);
            return new SamplePathMatched(editor, pattern, IsUserRule: false);
        }

        var tied = extMatch.WinningEditors
            .Select(id => snapshot.EditorsById[id].Descriptor)
            .OrderBy(static e => e.EditorName, StringComparer.CurrentCulture)
            .ThenBy(static e => e.EditorId.Value, StringComparer.Ordinal)
            .ToImmutableArray();
        var matchedPattern = extMatch.WinningEditors
            .Select(id => extMatch.WinningPatternByEditor.GetValueOrDefault(id))
            .FirstOrDefault(static p => !string.IsNullOrEmpty(p));
        return new SamplePathConflict(matchedPattern, tied);
    }

    private static ImmutableArray<EditorDescriptor> SelectWinningDefaults(ImmutableArray<EditorDescriptor> declared)
    {
        if (declared.Length <= 1)
            return declared;

        return declared.Any(static e => !e.Origin.IsBuiltIn)
            ? [.. declared.Where(static e => !e.Origin.IsBuiltIn)]
            : declared;
    }

    private static ExtensionMatchResult MatchExtensionEditors(
        ContributionSnapshot snapshot,
        Func<DocumentGlob, bool> predicate,
        Func<EditorId, bool>? isEligible = null)
    {
        var allMatched = new HashSet<EditorId>();
        var winning = new HashSet<EditorId>();
        var winningPatterns = new Dictionary<EditorId, string>();
        DocumentGlobSpecificity? bestSpecificity = null;

        foreach (var association in snapshot.Associations)
        {
            var eligible = isEligible is not null
                ? isEligible(association.EditorId)
                : snapshot.TryGetEditor(association.EditorId, out _);
            if (!eligible || !predicate(association.Glob))
                continue;

            allMatched.Add(association.EditorId);
            var specificity = association.Glob.Specificity;
            if (bestSpecificity is null || specificity > bestSpecificity.Value)
            {
                bestSpecificity = specificity;
                winning.Clear();
                winningPatterns.Clear();
                winning.Add(association.EditorId);
                winningPatterns[association.EditorId] = association.Pattern;
            }
            else if (specificity == bestSpecificity.Value)
            {
                winning.Add(association.EditorId);
                winningPatterns.TryAdd(association.EditorId, association.Pattern);
            }
        }

        // At equal pattern specificity, extension-provided editors take precedence over built-in editors.
        if (winning.Count > 1 && winning.Any(id => !snapshot.EditorsById[id].Descriptor.Origin.IsBuiltIn))
            winning.RemoveWhere(id => snapshot.EditorsById[id].Descriptor.Origin.IsBuiltIn);

        return new ExtensionMatchResult(winning, allMatched, winningPatterns);
    }

    private readonly record struct ExtensionMatchResult(
        HashSet<EditorId> WinningEditors,
        HashSet<EditorId> AllMatchedEditors,
        Dictionary<EditorId, string> WinningPatternByEditor);
}
