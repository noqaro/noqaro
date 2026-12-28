using System.Collections.Immutable;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

public enum CompletionItemKind : byte
{
    Text = 0,
    Method = 1,
    Function = 2,
    Constructor = 3,
    Field = 4,
    Variable = 5,
    Class = 6,
    Interface = 7,
    Module = 8,
    Property = 9,
    Unit = 10,
    Value = 11,
    Enum = 12,
    Keyword = 13,
    Snippet = 14,
    Color = 15,
    File = 16,
    Reference = 17,
    Constant = 18,
    Struct = 19,
    Event = 20,
    Operator = 21,
    TypeParameter = 22
}

public enum CompletionTriggerKind : byte
{
    Invoked = 0,
    TriggerCharacter = 1,
    Retrigger = 2
}

public sealed record PlainCompletionInsert(string Text);
public sealed record SnippetCompletionInsert(string Snippet);

public union CompletionInsertText(PlainCompletionInsert, SnippetCompletionInsert) : IEquatable<CompletionInsertText>
{
    public static CompletionInsertText Plain(string text) => new PlainCompletionInsert(text);
    public static CompletionInsertText Snippet(string snippet) => new SnippetCompletionInsert(snippet);

    public bool Equals(CompletionInsertText other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is CompletionInsertText other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(CompletionInsertText left, CompletionInsertText right) => left.Equals(right);
    public static bool operator !=(CompletionInsertText left, CompletionInsertText right) => !left.Equals(right);
}

public readonly record struct CodeActionEdit(Interval<ByteOffset> Span, string Replacement);

public sealed record CompletionItem(
    string Label,
    CompletionItemKind Kind = CompletionItemKind.Text,
    string Detail = "",
    string Documentation = "",
    string FilterText = "",
    string SortText = "",
    CompletionInsertText? Insert = null,
    int OverloadCount = 0,
    bool IsDeprecated = false,
    ImmutableArray<CodeActionEdit> AdditionalEdits = default)
{
    public string EffectiveFilterText => FilterText.Length > 0 ? FilterText : Label;
    public string EffectiveSortText => SortText.Length > 0 ? SortText : Label;
    public CompletionInsertText EffectiveInsert => Insert ?? CompletionInsertText.Plain(Label);
}

public readonly record struct CompletionContext(
    DocumentSnapshot Document,
    ByteOffset CaretOffset,
    CompletionTriggerKind TriggerKind,
    char TriggerCharacter = '\0');

public sealed record CompletionResponse(
    Interval<ByteOffset> ApplicableSpan,
    ImmutableArray<CompletionItem> Items,
    bool IsIncomplete = false)
{
    public static CompletionResponse Empty(ByteOffset at) =>
        new(Interval<ByteOffset>.EmptyAt(at), []);
}

public interface ICompletionSource
{
    ImmutableArray<char> TriggerCharacters => ['.'];

    Task<CompletionResponse> ProvideCompletionsAsync(
        CompletionContext context,
        CancellationToken cancellationToken = default);

    Task<CompletionItem> ResolveCompletionAsync(
        CompletionItem item,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(item);
}

public sealed record HoverSection(string Title, string Body = "", string CodePreview = "");

public sealed record HoverInfo(
    Interval<ByteOffset> Span,
    ImmutableArray<HoverSection> Sections);

public sealed record NoHover
{
    public static NoHover Instance { get; } = new();
}

public sealed record HoverFound(HoverInfo Info);

public union HoverResult(NoHover, HoverFound) : IEquatable<HoverResult>
{
    public static HoverResult None => NoHover.Instance;
    public bool Equals(HoverResult other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is HoverResult other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(HoverResult left, HoverResult right) => left.Equals(right);
    public static bool operator !=(HoverResult left, HoverResult right) => !left.Equals(right);
}

public interface IHoverSource
{
    Task<HoverResult> ProvideHoverAsync(
        DocumentSnapshot document,
        ByteOffset offset,
        CancellationToken cancellationToken = default);
}

public sealed record ParameterDocumentation(string Label, string Documentation = "");

public sealed record SignatureInformation(
    string Label,
    string Documentation,
    ImmutableArray<ParameterDocumentation> Parameters);

public sealed record SignatureHelp(
    ImmutableArray<SignatureInformation> Signatures,
    int ActiveSignatureIndex = 0,
    int ActiveParameterIndex = 0);

public sealed record NoSignatureHelp
{
    public static NoSignatureHelp Instance { get; } = new();
}

public sealed record SignatureHelpFound(SignatureHelp Help);

public union SignatureHelpResult(NoSignatureHelp, SignatureHelpFound) : IEquatable<SignatureHelpResult>
{
    public static SignatureHelpResult None => NoSignatureHelp.Instance;
    public bool Equals(SignatureHelpResult other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is SignatureHelpResult other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(SignatureHelpResult left, SignatureHelpResult right) => left.Equals(right);
    public static bool operator !=(SignatureHelpResult left, SignatureHelpResult right) => !left.Equals(right);
}

public interface ISignatureHelpSource
{
    ImmutableArray<char> TriggerCharacters => ['(', ','];
    ImmutableArray<char> RetriggerCharacters => [')'];

    Task<SignatureHelpResult> ProvideSignatureHelpAsync(
        DocumentSnapshot document,
        ByteOffset caretOffset,
        CancellationToken cancellationToken = default);
}

public enum CodeActionKind : byte
{
    QuickFix = 0,
    Refactor = 1,
    Source = 2
}

public sealed record CodeActionItem(
    string Title,
    CodeActionKind Kind,
    ImmutableArray<CodeActionEdit> Edits,
    bool IsPreferred = false,
    Action? CustomCallback = null);

public interface ICodeActionSource
{
    Task<ImmutableArray<CodeActionItem>> ProvideCodeActionsAsync(
        DocumentSnapshot document,
        Interval<ByteOffset> selectionSpan,
        ImmutableArray<DiagnosticSpan> overlappingDiagnostics,
        CancellationToken cancellationToken = default);
}

public sealed record CannotRename(string Reason = "")
{
    public static CannotRename Default { get; } = new();
}

public sealed record RenamePrepared(Interval<ByteOffset> SymbolSpan, string InitialName);

public union RenameTarget(CannotRename, RenamePrepared) : IEquatable<RenameTarget>
{
    public static RenameTarget None => CannotRename.Default;
    public bool Equals(RenameTarget other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is RenameTarget other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(RenameTarget left, RenameTarget right) => left.Equals(right);
    public static bool operator !=(RenameTarget left, RenameTarget right) => !left.Equals(right);
}

public sealed record RenameRejected(string ErrorMessage);
public sealed record RenameEdits(ImmutableArray<CodeActionEdit> Edits);

public union RenamePlan(RenameRejected, RenameEdits) : IEquatable<RenamePlan>
{
    public bool Equals(RenamePlan other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is RenamePlan other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(RenamePlan left, RenamePlan right) => left.Equals(right);
    public static bool operator !=(RenamePlan left, RenamePlan right) => !left.Equals(right);
}

public interface IInlineRenameSource
{
    Task<RenameTarget> PrepareRenameAsync(
        DocumentSnapshot document,
        ByteOffset caretOffset,
        CancellationToken cancellationToken = default);

    Task<RenamePlan> ComputeRenameAsync(
        DocumentSnapshot document,
        ByteOffset symbolOffset,
        string newName,
        CancellationToken cancellationToken = default);
}

public sealed record NoNavigationLink
{
    public static NoNavigationLink Instance { get; } = new();
}

public sealed record NavigationLinkFound(Interval<ByteOffset> LinkSpan);

public union NavigationLinkResult(NoNavigationLink, NavigationLinkFound) : IEquatable<NavigationLinkResult>
{
    public static NavigationLinkResult None => NoNavigationLink.Instance;
    public bool Equals(NavigationLinkResult other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is NavigationLinkResult other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(NavigationLinkResult left, NavigationLinkResult right) => left.Equals(right);
    public static bool operator !=(NavigationLinkResult left, NavigationLinkResult right) => !left.Equals(right);
}

public sealed record NoNavigationDestination
{
    public static NoNavigationDestination Instance { get; } = new();
}

public sealed record SameDocumentDestination(ByteOffset TargetOffset, Interval<ByteOffset> SelectionSpan = default);
public sealed record ExternalNavigationDestination(string TargetUri, int ZeroBasedLine = 0, int ZeroBasedColumn = 0);

public union NavigationDestination(
    NoNavigationDestination,
    SameDocumentDestination,
    ExternalNavigationDestination) : IEquatable<NavigationDestination>
{
    public static NavigationDestination None => NoNavigationDestination.Instance;
    public bool Equals(NavigationDestination other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is NavigationDestination other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(NavigationDestination left, NavigationDestination right) => left.Equals(right);
    public static bool operator !=(NavigationDestination left, NavigationDestination right) => !left.Equals(right);
}

public enum DocumentHighlightKind : byte
{
    Read = 0,
    Write = 1
}

public readonly record struct DocumentHighlightSpan(
    Interval<ByteOffset> Span,
    DocumentHighlightKind Kind = DocumentHighlightKind.Read);

public interface INavigationSource
{
    Task<NavigationLinkResult> ProbeLinkAsync(
        DocumentSnapshot document,
        ByteOffset offset,
        CancellationToken cancellationToken = default);

    Task<NavigationDestination> ResolveDefinitionAsync(
        DocumentSnapshot document,
        ByteOffset offset,
        CancellationToken cancellationToken = default);

    Task<ImmutableArray<DocumentHighlightSpan>> ProvideDocumentHighlightsAsync(
        DocumentSnapshot document,
        ByteOffset offset,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<ImmutableArray<DocumentHighlightSpan>>([]);
}

/// <summary>
/// Prefix-, word-boundary-, and camelCase-aware subsequence matcher for completion filtering.
/// </summary>
public static class FuzzyCompletionMatcher
{
    public static bool TryScore(
        ReadOnlySpan<char> query,
        ReadOnlySpan<char> candidate,
        out int score,
        out ImmutableArray<int> matchedIndices)
    {
        if (query.IsEmpty)
        {
            score = 0;
            matchedIndices = [];
            return true;
        }

        if (candidate.Length < query.Length)
        {
            score = int.MinValue;
            matchedIndices = [];
            return false;
        }

        var indices = ImmutableArray.CreateBuilder<int>(query.Length);
        int totalScore = 0;
        int candIdx = 0;
        int prevMatchIdx = -2;

        for (int qIdx = 0; qIdx < query.Length; qIdx++)
        {
            char qc = query[qIdx];
            char qcLower = char.ToLowerInvariant(qc);
            int foundIdx = -1;

            for (int i = candIdx; i < candidate.Length; i++)
            {
                char cc = candidate[i];
                if (cc == qc || char.ToLowerInvariant(cc) == qcLower)
                {
                    foundIdx = i;
                    if (i == prevMatchIdx + 1 || IsBoundary(candidate, i))
                        break;
                }
            }

            if (foundIdx < 0)
            {
                score = int.MinValue;
                matchedIndices = [];
                return false;
            }

            indices.Add(foundIdx);
            totalScore += 12;

            if (candidate[foundIdx] == qc)
                totalScore += 4;
            if (foundIdx == 0 && qIdx == 0)
                totalScore += 28;
            if (foundIdx == prevMatchIdx + 1)
                totalScore += 18;
            else if (IsBoundary(candidate, foundIdx))
                totalScore += 14;
            else
                totalScore -= Math.Min(10, foundIdx - candIdx);

            prevMatchIdx = foundIdx;
            candIdx = foundIdx + 1;
        }

        totalScore -= Math.Min(16, candidate.Length - query.Length);
        score = totalScore;
        matchedIndices = indices.MoveToImmutable();
        return true;
    }

    private static bool IsBoundary(ReadOnlySpan<char> text, int index)
    {
        if (index <= 0)
            return true;

        char prev = text[index - 1];
        char cur = text[index];
        if (prev is '_' or '.' or '-' or '/' or ':')
            return true;

        return char.IsLower(prev) && char.IsUpper(cur);
    }
}
