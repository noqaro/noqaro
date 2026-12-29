using Noqaro.Extensibility;

namespace Noqaro.Workbench.Documents;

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
