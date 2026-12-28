using System.Collections.Immutable;
using Generator.Equals;
using Noqaro.Text;

namespace Noqaro.Controls.Editor.TreeSitter;

public enum SyntaxSymbolKind : byte
{
    Namespace = 0,
    Module = 1,
    Class = 2,
    Struct = 3,
    Interface = 4,
    Enum = 5,
    Constructor = 6,
    Method = 7,
    Function = 8,
    Property = 9,
    Field = 10,
    Constant = 11,
    Variable = 12,
    Section = 13
}

[Equatable]
public sealed partial record SyntaxSymbolNode(
    string Name,
    SyntaxSymbolKind Kind,
    Interval<ByteOffset> Span,
    Interval<ByteOffset> SelectionSpan,
    int StartLine,
    int EndLine,
    [property: OrderedEquality] ImmutableArray<SyntaxSymbolNode> Children)
{
    /// <summary>
    /// Returns enclosing outline symbols from outermost to innermost covering <paramref name="offset"/>, along with sibling lists.
    /// </summary>
    public static ImmutableArray<(SyntaxSymbolNode Symbol, ImmutableArray<SyntaxSymbolNode> Siblings)> FindEnclosingChain(
        ImmutableArray<SyntaxSymbolNode> roots,
        ByteOffset offset)
    {
        if (roots.IsDefaultOrEmpty)
            return [];

        var chain = ImmutableArray.CreateBuilder<(SyntaxSymbolNode, ImmutableArray<SyntaxSymbolNode>)>(4);
        var currentLevel = roots;

        while (!currentLevel.IsDefaultOrEmpty)
        {
            SyntaxSymbolNode? matched = null;
            foreach (var candidate in currentLevel)
            {
                if (offset >= candidate.Span.Start && offset <= candidate.Span.End)
                {
                    int candLen = candidate.Span.End.Value - candidate.Span.Start.Value;
                    if (matched is null || candLen <= (matched.Span.End.Value - matched.Span.Start.Value))
                        matched = candidate;
                }
            }

            if (matched is null)
                break;

            chain.Add((matched, currentLevel));
            currentLevel = matched.Children;
        }

        return chain.ToImmutable();
    }

    public static ImmutableArray<(SyntaxSymbolNode Symbol, int Depth, string? ContainerName)> Flatten(
        ImmutableArray<SyntaxSymbolNode> roots)
    {
        if (roots.IsDefaultOrEmpty)
            return [];

        var builder = ImmutableArray.CreateBuilder<(SyntaxSymbolNode, int, string?)>();
        FlattenCore(roots, depth: 0, containerName: null, builder);
        return builder.ToImmutable();
    }

    private static void FlattenCore(
        ImmutableArray<SyntaxSymbolNode> nodes,
        int depth,
        string? containerName,
        ImmutableArray<(SyntaxSymbolNode, int, string?)>.Builder output)
    {
        foreach (var node in nodes)
        {
            output.Add((node, depth, containerName));
            if (!node.Children.IsDefaultOrEmpty)
                FlattenCore(node.Children, depth + 1, node.Name, output);
        }
    }

    internal static bool TryParseCaptureKind(string captureName, out SyntaxSymbolKind kind)
    {
        const string prefix = "symbol.";
        if (!captureName.StartsWith(prefix, StringComparison.Ordinal))
        {
            kind = default;
            return false;
        }

        var suffix = captureName.AsSpan(prefix.Length);
        switch (suffix)
        {
            case "namespace": kind = SyntaxSymbolKind.Namespace; return true;
            case "module": kind = SyntaxSymbolKind.Module; return true;
            case "class": kind = SyntaxSymbolKind.Class; return true;
            case "struct": kind = SyntaxSymbolKind.Struct; return true;
            case "interface": kind = SyntaxSymbolKind.Interface; return true;
            case "enum": kind = SyntaxSymbolKind.Enum; return true;
            case "constructor": kind = SyntaxSymbolKind.Constructor; return true;
            case "method": kind = SyntaxSymbolKind.Method; return true;
            case "function": kind = SyntaxSymbolKind.Function; return true;
            case "property": kind = SyntaxSymbolKind.Property; return true;
            case "field": kind = SyntaxSymbolKind.Field; return true;
            case "constant": kind = SyntaxSymbolKind.Constant; return true;
            case "variable": kind = SyntaxSymbolKind.Variable; return true;
            case "section": kind = SyntaxSymbolKind.Section; return true;
            default:
                kind = default;
                return false;
        }
    }
}
