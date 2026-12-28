using Noqaro.Extensibility;

namespace Noqaro.Workbench.Documents;

public sealed record EditorAssociationRule(string Pattern, EditorId EditorId, int Priority = 0)
{
    public bool IsValid =>
        DocumentGlob.IsValid(Pattern) &&
        EditorId.IsInitialized;

    public bool HasSamePattern(EditorAssociationRule other) =>
        string.Equals(Pattern, other.Pattern, DocumentGlob.PathComparison);
}
