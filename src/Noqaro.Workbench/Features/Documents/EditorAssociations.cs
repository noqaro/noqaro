using System.Collections.Immutable;
using Noqaro.Extensibility;
using R3;
using Zio;

namespace Noqaro.Workbench.Documents;

public sealed record AddEditorAssociation(EditorAssociationRule Rule);
public sealed record ReplaceEditorAssociation(EditorAssociationRule Original, EditorAssociationRule Replacement);
public sealed record RemoveEditorAssociation(EditorAssociationRule Rule);
public union EditorAssociationEdit(AddEditorAssociation, ReplaceEditorAssociation, RemoveEditorAssociation);

public sealed class EditorAssociations(
    ISettings settings,
    Setting<ImmutableArray<EditorAssociationRule>> associationsSetting)
{
    public ImmutableArray<EditorAssociationRule> Rules => settings.Get(associationsSetting);
    public ReadOnlyReactiveProperty<ImmutableArray<EditorAssociationRule>> RulesProperty => settings.Observe(associationsSetting);

    public IDisposable Subscribe(Action onChanged) =>
        settings.Observe(associationsSetting).Subscribe(_ => onChanged());

    public IEnumerable<EditorAssociationRule> Match(UPath path, UPath? workspaceRelativePath) =>
        Rules
            .Select((rule, index) => (rule, index))
            .Where(item => item.rule.IsValid && new DocumentGlob(item.rule.Pattern).Matches(path, workspaceRelativePath))
            .OrderByDescending(item => item.rule.Priority)
            .ThenByDescending(item => DocumentGlob.GetSpecificity(item.rule.Pattern))
            .ThenByDescending(item => item.index)
            .Select(item => item.rule);

    public IEnumerable<EditorAssociationRule> MatchSamplePath(string samplePath) =>
        Rules
            .Select((rule, index) => (rule, index))
            .Where(item => item.rule.IsValid && new DocumentGlob(item.rule.Pattern).MatchesSamplePath(samplePath))
            .OrderByDescending(item => item.rule.Priority)
            .ThenByDescending(item => DocumentGlob.GetSpecificity(item.rule.Pattern))
            .ThenByDescending(item => item.index)
            .Select(item => item.rule);

    public Task ApplyAsync(EditorAssociationEdit edit)
    {
        var rules = Rules;
        var updated = edit switch
        {
            AddEditorAssociation add => rules.Add(add.Rule),
            ReplaceEditorAssociation replace => rules.SetItem(FindOriginal(rules, replace.Original), replace.Replacement),
            RemoveEditorAssociation remove => rules.RemoveAt(FindOriginal(rules, remove.Rule))
        };
        return settings.SetAsync(associationsSetting, updated);
    }

    private static int FindOriginal(ImmutableArray<EditorAssociationRule> rules, EditorAssociationRule original)
    {
        var index = rules.IndexOf(original);
        return index >= 0 ? index : throw new InvalidDataException("This rule changed. Select the current rule and try again.");
    }
}
