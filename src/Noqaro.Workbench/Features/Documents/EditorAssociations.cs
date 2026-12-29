using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Noqaro.Extensibility;
using R3;
using Zio;

namespace Noqaro.Workbench.Documents;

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
    Setting<ImmutableArray<EditorAssociationRule>> associationsSetting)
{
    private RulesSnapshot? _cached;

    public ImmutableArray<EditorAssociationRule> Rules => GetSnapshot().DeduplicatedRules;
    public ReadOnlyReactiveProperty<ImmutableArray<EditorAssociationRule>> RulesProperty => settings.Observe(associationsSetting);

    public IDisposable Subscribe(Action onChanged) =>
        settings.Observe(associationsSetting).Subscribe(_ => onChanged());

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
            return settings.ResetAsync(associationsSetting);

        var rules = Rules;
        var updated = edit.Value switch
        {
            SetEditorAssociation(var rule) => Upsert(rules, Normalize(rule)),
            RenameEditorAssociation(var originalPattern, var replacement) => Rename(rules, originalPattern, Normalize(replacement)),
            RemoveEditorAssociation(var pattern) => RemoveByPattern(rules, pattern),
            _ => rules
        };
        return settings.SetAsync(associationsSetting, updated);
    }

    private RulesSnapshot GetSnapshot()
    {
        var raw = settings.Get(associationsSetting);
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

        // Preserve latest rule per pattern while retaining relative order.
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
