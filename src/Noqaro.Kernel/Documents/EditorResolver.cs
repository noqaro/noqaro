using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Noqaro.Extensibility;
using Noqaro.Kernel.Extensibility;
using Noqaro.Kernel.Settings;
using Noqaro.Kernel.Workspaces;
using R3;
using Zio;

namespace Noqaro.Kernel.Documents;

public sealed record SetEditorAssociation(EditorAssociationRule Rule);
public sealed record RenameEditorAssociation(string OriginalPattern, EditorAssociationRule Replacement);
public sealed record RemoveEditorAssociation(string Pattern);

public sealed record ResetAllEditorAssociations
{
    private ResetAllEditorAssociations() { }
    public static ResetAllEditorAssociations Instance { get; } = new();
}

public union EditorAssociationEdit(
    SetEditorAssociation,
    RenameEditorAssociation,
    RemoveEditorAssociation,
    ResetAllEditorAssociations);

public sealed class EditorAssociations(
    ISettings settings,
    Setting<ImmutableArray<EditorAssociationRule>>? associationsSetting = null)
{
    private readonly Setting<ImmutableArray<EditorAssociationRule>> _setting =
        associationsSetting ?? KernelSettings.DocumentAssociations;
    private RulesSnapshot? _cached;

    public ImmutableArray<EditorAssociationRule> Rules => GetSnapshot().DeduplicatedRules;
    public ReadOnlyReactiveProperty<ImmutableArray<EditorAssociationRule>> RulesProperty => settings.Observe(_setting);

    public IDisposable Subscribe(Action onChanged) =>
        settings.Observe(_setting).Subscribe(_ => onChanged());

    public IEnumerable<EditorAssociationRule> Match(UPath path, UPath? workspaceRelativePath)
    {
        foreach (var entry in GetSnapshot().OrderedValidRules)
        {
            if (entry.Glob.Matches(path, workspaceRelativePath))
                yield return entry.Rule;
        }
    }

    public IEnumerable<EditorAssociationRule> MatchSamplePath(string samplePath)
    {
        foreach (var entry in GetSnapshot().OrderedValidRules)
        {
            if (entry.Glob.MatchesSamplePath(samplePath))
                yield return entry.Rule;
        }
    }

    public Task ApplyAsync(EditorAssociationEdit edit)
    {
        if (edit.Value is ResetAllEditorAssociations)
            return settings.ResetAsync(_setting);

        var rules = Rules;
        var updated = edit switch
        {
            SetEditorAssociation(var rule) => Upsert(rules, Normalize(rule)),
            RenameEditorAssociation(var originalPattern, var replacement) => Rename(rules, originalPattern, Normalize(replacement)),
            RemoveEditorAssociation(var pattern) => RemoveByPattern(rules, pattern),
            ResetAllEditorAssociations => rules
        };
        return settings.SetAsync(_setting, updated);
    }

    private RulesSnapshot GetSnapshot()
    {
        var raw = settings.Get(_setting);
        var rawArray = ImmutableCollectionsMarshal.AsArray(raw);
        var cached = Volatile.Read(ref _cached);
        if (cached is not null && ReferenceEquals(cached.SourceArray, rawArray))
            return cached;

        var built = BuildSnapshot(raw, rawArray);
        Volatile.Write(ref _cached, built);
        return built;
    }

    private static RulesSnapshot BuildSnapshot(
        ImmutableArray<EditorAssociationRule> raw,
        EditorAssociationRule[]? rawArray)
    {
        var deduplicated = Deduplicate(raw);
        if (deduplicated.IsEmpty)
            return new RulesSnapshot(rawArray, [], []);

        var compiled = new List<(EditorAssociationRule Rule, DocumentGlob Glob, int Index)>(deduplicated.Length);
        for (var i = 0; i < deduplicated.Length; i++)
        {
            var rule = deduplicated[i];
            if (rule.EditorId.IsInitialized && DocumentGlob.TryCreate(rule.Pattern, out var glob))
                compiled.Add((rule, glob, i));
        }

        compiled.Sort(static (left, right) =>
        {
            int spec = right.Glob.Specificity.CompareTo(left.Glob.Specificity);
            return spec != 0 ? spec : right.Index.CompareTo(left.Index);
        });

        var ordered = ImmutableArray.CreateBuilder<CompiledRule>(compiled.Count);
        foreach (var (rule, glob, _) in compiled)
            ordered.Add(new CompiledRule(rule, glob));

        return new RulesSnapshot(rawArray, deduplicated, ordered.ToImmutable());
    }

    private static EditorAssociationRule Normalize(EditorAssociationRule rule) =>
        new(rule.Pattern.Trim(), rule.EditorId);

    private static ImmutableArray<EditorAssociationRule> Deduplicate(ImmutableArray<EditorAssociationRule> raw)
    {
        if (raw.IsEmpty)
            return [];

        if (raw.Length == 1)
        {
            var single = raw[0];
            var trimmed = single.Pattern.Trim();
            return ReferenceEquals(trimmed, single.Pattern) ? raw : [new EditorAssociationRule(trimmed, single.EditorId)];
        }

        var comparer = StringComparer.FromComparison(DocumentGlob.PathComparison);
        var seen = new HashSet<string>(comparer);
        var needsNormalization = false;
        foreach (var item in raw)
        {
            var trimmed = item.Pattern.Trim();
            if (!ReferenceEquals(trimmed, item.Pattern) || !seen.Add(trimmed))
            {
                needsNormalization = true;
                break;
            }
        }

        if (!needsNormalization)
            return raw;

        seen.Clear();
        var reversed = new List<EditorAssociationRule>(raw.Length);
        for (var i = raw.Length - 1; i >= 0; i--)
        {
            var normalized = Normalize(raw[i]);
            if (seen.Add(normalized.Pattern))
                reversed.Add(normalized);
        }

        reversed.Reverse();
        return [.. reversed];
    }

    private static ImmutableArray<EditorAssociationRule> Upsert(
        ImmutableArray<EditorAssociationRule> rules,
        EditorAssociationRule normalized)
    {
        for (var i = 0; i < rules.Length; i++)
        {
            if (rules[i].HasSamePattern(normalized.Pattern))
                return rules.SetItem(i, normalized);
        }

        return rules.Add(normalized);
    }

    private static ImmutableArray<EditorAssociationRule> Rename(
        ImmutableArray<EditorAssociationRule> rules,
        string originalPattern,
        EditorAssociationRule normalized)
    {
        var builder = ImmutableArray.CreateBuilder<EditorAssociationRule>(rules.Length);
        var replaced = false;

        foreach (var existing in rules)
        {
            if (existing.HasSamePattern(originalPattern))
            {
                if (!replaced)
                {
                    builder.Add(normalized);
                    replaced = true;
                }
                continue;
            }

            if (existing.HasSamePattern(normalized.Pattern))
                continue;

            builder.Add(existing);
        }

        if (!replaced)
            builder.Add(normalized);

        return builder.ToImmutable();
    }

    private static ImmutableArray<EditorAssociationRule> RemoveByPattern(
        ImmutableArray<EditorAssociationRule> rules,
        string pattern) =>
        [.. rules.Where(r => !r.HasSamePattern(pattern))];

    private readonly record struct CompiledRule(EditorAssociationRule Rule, DocumentGlob Glob);

    private sealed record RulesSnapshot(
        EditorAssociationRule[]? SourceArray,
        ImmutableArray<EditorAssociationRule> DeduplicatedRules,
        ImmutableArray<CompiledRule> OrderedValidRules);
}

public sealed record EditorCandidate(
    RegisteredEditor Editor,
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

    public sealed record AmbiguousPatterns(ImmutableArray<RegisteredEditor> TiedEditors) : ResourceResolutionReason;
}

public closed record ResourceResolution
{
    public abstract ImmutableArray<EditorCandidate> Candidates { get; init; }
    public RegisteredEditor? AutomaticEditor => (this as Automatic)?.Editor;

    public sealed record Automatic(
        RegisteredEditor Editor,
        ImmutableArray<EditorCandidate> Candidates) : ResourceResolution;

    public sealed record RequiresSelection(
        ResourceResolutionReason Reason,
        ImmutableArray<EditorCandidate> Candidates) : ResourceResolution;
}

public sealed record SamplePathMatched(
    RegisteredEditor Editor,
    string MatchedPattern,
    bool IsUserRule);

public sealed record SamplePathConflict(
    string? MatchedPattern,
    ImmutableArray<RegisteredEditor> ConflictingEditors);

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
    RegisteredEditor Editor,
    ImmutableArray<RegisteredEditor> DeclaredEditors);

public sealed record ModifiedPatternAssociation(
    RegisteredEditor Editor,
    EditorAssociationRule UserRule,
    ImmutableArray<RegisteredEditor> DeclaredEditors,
    ImmutableArray<RegisteredEditor> WinningDefaultEditors);

public sealed record CustomPatternAssociation(
    RegisteredEditor Editor,
    EditorAssociationRule UserRule);

public sealed record ConflictingPatternAssociation(
    ImmutableArray<RegisteredEditor> ConflictingEditors,
    ImmutableArray<RegisteredEditor> DeclaredEditors);

public sealed record UnavailablePatternAssociation(
    EditorAssociationRule UserRule,
    ImmutableArray<RegisteredEditor> DeclaredEditors,
    ImmutableArray<RegisteredEditor> WinningDefaultEditors);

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
    public RegisteredEditor? ResolvedEditor => State switch
    {
        DefaultPatternAssociation(var ed, _) => ed,
        ModifiedPatternAssociation(var ed, _, _, _) => ed,
        CustomPatternAssociation(var ed, _) => ed,
        _ => null
    };

    public EditorAssociationRule? UserRule => State switch
    {
        ModifiedPatternAssociation(_, var rule, _, _) => rule,
        CustomPatternAssociation(_, var rule) => rule,
        UnavailablePatternAssociation(var rule, _, _) => rule,
        _ => null
    };

    public ImmutableArray<RegisteredEditor> DeclaredEditors => State switch
    {
        DefaultPatternAssociation(_, var declared) => declared,
        ModifiedPatternAssociation(_, _, var declared, _) => declared,
        ConflictingPatternAssociation(_, var declared) => declared,
        UnavailablePatternAssociation(_, var declared, _) => declared,
        CustomPatternAssociation => []
    };

    public ImmutableArray<RegisteredEditor> WinningDefaultEditors => State switch
    {
        DefaultPatternAssociation(var ed, _) => [ed],
        ModifiedPatternAssociation(_, _, _, var winning) => winning,
        ConflictingPatternAssociation(var conflicting, _) => conflicting,
        UnavailablePatternAssociation(_, _, var winning) => winning,
        CustomPatternAssociation => []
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

public sealed class EditorResolver(
    ContributionRegistry contributions,
    EditorAssociations preferences,
    WorkspaceAccessPolicy workspace)
{
    public IconSource TryGetEditorIcon(EditorId editorId) =>
        contributions.Current.TryGetEditor(editorId, out var editor) ? editor.Editor.Icon : IconSource.None;

    public IconSource ResolveFileIcon(ResourceUri resource) =>
        Resolve(resource, chooseEditor: false).AutomaticEditor?.Icon ?? IconSource.None;

    public ImmutableArray<RegisteredEditor> GetEditors() =>
    [
        .. contributions.Current.RegisteredEditors
            .OrderBy(static e => e.EditorId.Value, StringComparer.Ordinal)
    ];

    public ImmutableArray<RegisteredEditor> GetCreatableEditors() =>
    [
        .. contributions.Current.RegisteredEditors
            .Where(static e => e.CanCreateNew)
            .OrderBy(static e => e.EditorId.Value, StringComparer.Ordinal)
    ];

    public ImmutableArray<RegisteredEditorAssociation> GetExtensionAssociations() =>
        contributions.Current.Associations;

    public ImmutableArray<PatternAssociationEntry> GetPatternCatalog()
    {
        var snapshot = contributions.Current;
        var comparer = StringComparer.FromComparison(DocumentGlob.PathComparison);
        var buckets = new Dictionary<string, (string CanonicalPattern, List<RegisteredEditor> Declared, EditorAssociationRule? UserRule)>(comparer);

        foreach (var assoc in snapshot.Associations)
        {
            if (!snapshot.TryGetEditor(assoc.EditorId, out var item))
                continue;

            var editor = item.Editor;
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
                .OrderBy(static e => e.EditorId.Value, StringComparer.Ordinal)
                .ToImmutableArray();

            var winningDefaults = SelectWinningDefaults(declared);
            PatternAssociationState state;

            if (userRule is not null)
            {
                if (snapshot.TryGetEditor(userRule.EditorId, out var userEditorItem))
                {
                    state = declared.IsEmpty
                        ? new CustomPatternAssociation(userEditorItem.Editor, userRule)
                        : new ModifiedPatternAssociation(userEditorItem.Editor, userRule, declared, winningDefaults);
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
            snapshot.TryGetEditor(editorId, out var item) && (!requireCreatable || item.Editor.CanCreateNew);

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

        var candidates = snapshot.RegisteredEditors
            .Where(editor => !requireCreatable || editor.CanCreateNew)
            .Select(editor => new EditorCandidate(editor, matchedEditors.Contains(editor.EditorId)))
            .OrderByDescending(static c => c.IsPatternMatched)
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
            var winner = snapshot.EditorsById[winningEditors.First()].Editor;
            return new ResourceResolution.Automatic(winner, candidates);
        }

        var tiedEditors = winningEditors
            .Select(id => snapshot.EditorsById[id].Editor)
            .OrderBy(static e => e.EditorId.Value, StringComparer.Ordinal)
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
            var editor = snapshot.EditorsById[userMatch.EditorId].Editor;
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
            var editor = snapshot.EditorsById[editorId].Editor;
            var pattern = extMatch.WinningPatternByEditor.GetValueOrDefault(editorId, string.Empty);
            return new SamplePathMatched(editor, pattern, IsUserRule: false);
        }

        var tied = extMatch.WinningEditors
            .Select(id => snapshot.EditorsById[id].Editor)
            .OrderBy(static e => e.EditorId.Value, StringComparer.Ordinal)
            .ToImmutableArray();
        var matchedPattern = extMatch.WinningEditors
            .Select(id => extMatch.WinningPatternByEditor.GetValueOrDefault(id))
            .FirstOrDefault(static p => !string.IsNullOrEmpty(p));
        return new SamplePathConflict(matchedPattern, tied);
    }

    private static ImmutableArray<RegisteredEditor> SelectWinningDefaults(ImmutableArray<RegisteredEditor> declared)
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

        if (winning.Count > 1 && winning.Any(id => !snapshot.EditorsById[id].Editor.Origin.IsBuiltIn))
            winning.RemoveWhere(id => snapshot.EditorsById[id].Editor.Origin.IsBuiltIn);

        return new ExtensionMatchResult(winning, allMatched, winningPatterns);
    }

    private readonly record struct ExtensionMatchResult(
        HashSet<EditorId> WinningEditors,
        HashSet<EditorId> AllMatchedEditors,
        Dictionary<EditorId, string> WinningPatternByEditor);
}
