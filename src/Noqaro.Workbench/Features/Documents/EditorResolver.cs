using System.Collections.Immutable;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Documents;

/// <summary>
/// Resolves resource paths to registered editors using user association rules
/// (Priority &gt; Specificity &gt; Last-added) and extension-declared file associations (Specificity).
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
                .OrderBy(e => e.EditorName, StringComparer.CurrentCulture)
                .ThenBy(e => e.EditorId.Value, StringComparer.Ordinal)
        ];

    public ImmutableArray<EditorDescriptor> GetCreatableEditors() =>
        [
            .. contributions.Current.EditorDescriptors
                .Where(static e => e.CanCreateNew)
                .OrderBy(e => e.EditorName, StringComparer.CurrentCulture)
                .ThenBy(e => e.EditorId.Value, StringComparer.Ordinal)
        ];

    public ImmutableArray<EditorAssociationDescriptor> GetExtensionAssociations() =>
        contributions.Current.Associations;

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
                if (IsEligible(ext.EditorId) &&
                    new DocumentGlob(ext.Pattern).Matches(resource.Path, workspacePath))
                {
                    matchedEditors.Add(ext.EditorId);
                }
            }
        }
        else
        {
            (winningEditors, matchedEditors) = MatchExtensionEditors(
                snapshot,
                pattern => new DocumentGlob(pattern).Matches(resource.Path, workspacePath),
                IsEligible);
        }

        var candidates = snapshot.EditorDescriptors
            .Where(editor => !requireCreatable || editor.CanCreateNew)
            .Select(editor => new EditorCandidate(editor, matchedEditors.Contains(editor.EditorId)))
            .OrderByDescending(c => c.IsPatternMatched)
            .ThenBy(c => c.EditorName, StringComparer.CurrentCulture)
            .ThenBy(c => c.EditorId.Value, StringComparer.Ordinal)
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
            .OrderBy(e => e.EditorName, StringComparer.CurrentCulture)
            .ThenBy(e => e.EditorId.Value, StringComparer.Ordinal)
            .ToImmutableArray();

        return new ResourceResolution.RequiresSelection(
            new ResourceResolutionReason.AmbiguousPatterns(tiedEditors),
            candidates);
    }

    public AssociationMatchPreview ResolveSamplePath(string samplePath)
    {
        var snapshot = contributions.Current;
        var trimmed = samplePath.Trim();

        var userMatch = preferences.MatchSamplePath(trimmed)
            .FirstOrDefault(rule => snapshot.TryGetEditor(rule.EditorId, out _));

        if (userMatch is not null)
        {
            var editor = snapshot.EditorsById[userMatch.EditorId].Descriptor;
            var source = $"User rule '{userMatch.Pattern}' (Priority {userMatch.Priority})";
            return new AssociationMatchPreview(
                trimmed,
                editor,
                userMatch.Pattern,
                source,
                [],
                $"{trimmed}  >  {editor.EditorName} ({editor.Source})  [{source}]");
        }

        var (winning, _) = MatchExtensionEditors(
            snapshot,
            pattern => new DocumentGlob(pattern).MatchesSamplePath(trimmed));

        if (winning.Count == 0)
        {
            return new AssociationMatchPreview(
                trimmed,
                null,
                null,
                null,
                [],
                $"{trimmed}  >  No matching rule");
        }

        if (winning.Count == 1)
        {
            var editorId = winning.First();
            var editor = snapshot.EditorsById[editorId].Descriptor;
            var matchedAssoc = snapshot.Associations
                .Where(a => a.EditorId == editorId && new DocumentGlob(a.Pattern).MatchesSamplePath(trimmed))
                .OrderByDescending(a => DocumentGlob.GetSpecificity(a.Pattern))
                .FirstOrDefault();
            var source = matchedAssoc is not null ? $"{matchedAssoc.Source} '{matchedAssoc.Pattern}'" : editor.Source;
            return new AssociationMatchPreview(
                trimmed,
                editor,
                matchedAssoc?.Pattern,
                source,
                [],
                $"{trimmed}  >  {editor.EditorName} ({editor.Source})  [{source}]");
        }

        var tied = winning
            .Select(id => snapshot.EditorsById[id].Descriptor)
            .OrderBy(e => e.EditorName, StringComparer.CurrentCulture)
            .ThenBy(e => e.EditorId.Value, StringComparer.Ordinal)
            .ToImmutableArray();
        var matchedPattern = snapshot.Associations
            .Where(a => winning.Contains(a.EditorId) && new DocumentGlob(a.Pattern).MatchesSamplePath(trimmed))
            .OrderByDescending(a => DocumentGlob.GetSpecificity(a.Pattern))
            .Select(a => a.Pattern)
            .FirstOrDefault();
        var names = string.Join(", ", tied.Select(e => e.EditorName));
        return new AssociationMatchPreview(
            trimmed,
            null,
            matchedPattern,
            "Extension conflict",
            tied,
            $"{trimmed}  >  Conflict between {names} (add a User rule to resolve)");
    }

    private static (HashSet<EditorId> Winning, HashSet<EditorId> AllMatched) MatchExtensionEditors(
        ContributionSnapshot snapshot,
        Func<string, bool> predicate,
        Func<EditorId, bool>? isEligible = null)
    {
        var allMatched = new HashSet<EditorId>();
        var winning = new HashSet<EditorId>();
        DocumentGlobSpecificity? bestSpecificity = null;

        foreach (var association in snapshot.Associations)
        {
            var eligible = isEligible is not null
                ? isEligible(association.EditorId)
                : snapshot.TryGetEditor(association.EditorId, out _);
            if (!eligible || !predicate(association.Pattern))
                continue;

            allMatched.Add(association.EditorId);
            var specificity = DocumentGlob.GetSpecificity(association.Pattern);
            if (bestSpecificity is null || specificity > bestSpecificity.Value)
            {
                bestSpecificity = specificity;
                winning.Clear();
                winning.Add(association.EditorId);
            }
            else if (specificity == bestSpecificity.Value)
            {
                winning.Add(association.EditorId);
            }
        }

        // At equal pattern specificity, extension-provided editors take precedence over built-in Workbench editors.
        if (winning.Count > 1 && winning.Any(static id => id.Owner != HostContract.WorkbenchOwner))
            winning.RemoveWhere(static id => id.Owner == HostContract.WorkbenchOwner);

        return (winning, allMatched);
    }
}
