using System.Collections.Immutable;
using R3;

namespace Noqaro.Extensibility;

public enum DiagnosticSeverity : byte
{
    Hint = 0,
    Information = 1,
    Warning = 2,
    Error = 3
}

public sealed record DiagnosticAction(
    string Title,
    CommandId CommandId);

public sealed record Diagnostic(
    string Code,
    DiagnosticSeverity Severity,
    string Message,
    ResourceUri Resource,
    string? LocationDetail = null,
    DiagnosticAction? Fix = null);

public sealed record DiagnosticEntry(
    DiagnosticSourceId SourceId,
    Diagnostic Diagnostic)
{
    public ResourceUri Resource => Diagnostic.Resource;
}

public interface IDiagnostics
{
    ReadOnlyReactiveProperty<ImmutableArray<DiagnosticEntry>> All { get; }
    Observable<ResourceUri> ResourceChanged { get; }

    ImmutableArray<DiagnosticEntry> GetForResource(ResourceUri resource);

    /// <summary>Replaces diagnostics from <paramref name="sourceId"/> for <paramref name="resource"/>; an empty array clears them.</summary>
    void Publish(
        DiagnosticSourceId sourceId,
        ResourceUri resource,
        ImmutableArray<Diagnostic> diagnostics);

    void ClearResource(ResourceUri resource);
    void ClearSource(DiagnosticSourceId sourceId);
}
