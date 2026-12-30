using System.Collections.Immutable;
using R3;

namespace Noqaro.Extensibility;

/// <summary>Stateless background reader and writer between byte streams and <typeparamref name="TContent"/>. Do not retain the <see cref="Stream"/> after returning.</summary>
public interface IDocumentFormat<TContent>
{
    Task<DocumentReadResult<TContent>> ReadAsync(
        ResourceUri resource,
        Stream input,
        CancellationToken cancellationToken = default);

    Task WriteAsync(
        TContent content,
        ResourceUri destination,
        Stream output,
        CancellationToken cancellationToken = default);
}

public interface IDocumentContext
{
    DocumentId Id { get; }
    ReadOnlyReactiveProperty<ResourceUri> Resource { get; }
    ReadOnlyReactiveProperty<bool> IsReadOnly { get; }
    CancellationToken Closed { get; }

    void SetTitle(LocalizedText title);
    void ResetTitle();
    void SetReadOnly(bool isReadOnly);
}

public interface IDocumentContext<out TContent> : IDocumentContext
{
    /// <summary>Initial content produced by <see cref="IDocumentFormat{TContent}.ReadAsync"/> or <see cref="ICreatableDocument{TContent}.CreateInitialContent"/>.</summary>
    TContent InitialContent { get; }
}

public interface IDocument : IAsyncDisposable
{
    ReadOnlyReactiveProperty<ContentVersion> Version { get; }
}

public interface IDocument<out TContent> : IDocument
{
    /// <summary>Captures current content synchronously on the UI thread for <see cref="IDocumentFormat{TContent}.WriteAsync"/>.</summary>
    TContent ExportContent();
}

public interface ICreatableDocument<TContent>
{
    static abstract TContent CreateInitialContent(ResourceUri resource);
}

public interface IReloadableDocument<in TContent>
{
    /// <summary>Applies freshly read <paramref name="content"/> from <see cref="IDocumentFormat{TContent}.ReadAsync"/> in place on the UI thread.</summary>
    void Reload(TContent content);
}

public sealed record DocumentOpened<TDocument>(DocumentId Id, TDocument Document)
    where TDocument : class, IDocument;
public sealed record DocumentOpenRejected(DocumentContentRejection Reason);
public sealed record DocumentOpenOccupied(string Message);

public union DocumentOpenResult<TDocument>(
    DocumentOpened<TDocument>,
    DocumentOpenRejected,
    DocumentOpenOccupied)
    where TDocument : class, IDocument;

public interface IDocuments
{
    ReadOnlyReactiveProperty<ImmutableArray<DocumentInfo>> OpenDocuments { get; }
    Observable<DocumentInfo> Opened { get; }
    Observable<DocumentInfo> Saved { get; }
    Observable<DocumentInfo> Closed { get; }

    Task<DocumentOpenResult<TDocument>> OpenAsync<TDocument>(
        ResourceUri resource,
        CancellationToken cancellationToken = default)
        where TDocument : class, IDocument;

    Task<DocumentOpenResult<IDocument>> OpenAsync(
        DocumentModelId modelId,
        ResourceUri resource,
        CancellationToken cancellationToken = default);

    Task<DocumentSaveResult> SaveAsync(
        DocumentId documentId,
        SaveConflictPolicy conflictPolicy = SaveConflictPolicy.Reject,
        CancellationToken cancellationToken = default);

    Task<DocumentSaveResult> SaveAsAsync(
        DocumentId documentId,
        ResourceUri destination,
        SaveAsMode mode = SaveAsMode.CreateNew,
        CancellationToken cancellationToken = default);

    Task<DocumentReloadResult> ReloadAsync(
        DocumentId documentId,
        CancellationToken cancellationToken = default);

    Task CloseAsync(DocumentId documentId);
}

public static class DocumentExtensions
{
    extension(IDocuments documents)
    {
        /// <summary>Accepts <see langword="null"/>, an extension (e.g. <c>.md</c>), or a file name (e.g. <c>notes.md</c>).</summary>
        public ResourceUri NextUntitledUri(string? suggestedName = null)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var doc in documents.OpenDocuments.CurrentValue)
            {
                if (doc.Resource.Scheme == ResourceScheme.Untitled)
                    used.Add(doc.Resource.Path.FullName);
            }

            var trimmed = suggestedName?.Trim();
            if (string.IsNullOrEmpty(trimmed))
                return AllocateNumbered(used, "Untitled", string.Empty, startAtOne: true);

            if (trimmed.StartsWith('.') && trimmed.IndexOfAny(['/', '\\']) < 0)
                return AllocateNumbered(used, "Untitled", trimmed, startAtOne: true);

            var cleanName = trimmed.Replace('\\', '/').Trim('/');
            var fileName = cleanName.Contains('/') ? cleanName[(cleanName.LastIndexOf('/') + 1)..] : cleanName;
            if (string.IsNullOrWhiteSpace(fileName))
                return AllocateNumbered(used, "Untitled", string.Empty, startAtOne: true);

            var candidatePath = "/" + fileName;
            if (!used.Contains(candidatePath))
                return ResourceUri.Untitled(candidatePath);

            var dot = fileName.LastIndexOf('.');
            var stem = dot > 0 ? fileName[..dot] : fileName;
            var ext = dot > 0 ? fileName[dot..] : string.Empty;
            return AllocateNumbered(used, stem, ext, startAtOne: false);
        }
    }

    private static ResourceUri AllocateNumbered(HashSet<string> used, string stem, string extension, bool startAtOne)
    {
        var index = startAtOne ? 1 : 2;
        while (true)
        {
            var path = $"/{stem}-{index}{extension}";
            if (!used.Contains(path))
                return ResourceUri.Untitled(path);
            index++;
        }
    }
}

public enum ResourceOpenFailureKind
{
    NoAvailableEditor,
    DecodeRejected,
    DocumentOccupied
}

public sealed record ResourceOpened(DocumentId DocumentId, DocumentModelId ModelId, EditorId EditorId);

public sealed record ResourceOpenCanceled
{
    private ResourceOpenCanceled() { }
    public static ResourceOpenCanceled Instance { get; } = new();
}

public sealed record ResourceOpenFailed(ResourceOpenFailureKind Kind, string Message);
public union ResourceOpenResult(ResourceOpened, ResourceOpenCanceled, ResourceOpenFailed);

public sealed record EditorShown(DocumentId DocumentId, EditorId EditorId);
public sealed record EditorShowRejected(string Reason);
public union EditorShowResult(EditorShown, EditorShowRejected);

public sealed record NoActiveEditor
{
    private NoActiveEditor() { }
    public static NoActiveEditor Instance { get; } = new();
}

/// <summary>The active editor belongs to the current extension and exposes its live <see cref="Document"/> and <see cref="Session"/>.</summary>
public sealed record LocalActiveEditor(
    DocumentId DocumentId,
    EditorId EditorId,
    IDocument Document,
    IEditorSession Session);

/// <summary>The active editor belongs to the host or another extension; only safe identifiers are exposed.</summary>
public sealed record ExternalActiveEditor(
    DocumentId DocumentId,
    EditorId EditorId);

public union ActiveEditor(
    NoActiveEditor,
    LocalActiveEditor,
    ExternalActiveEditor);

public interface IEditors
{
    ReadOnlyReactiveProperty<ActiveEditor> Active { get; }

    Task<EditorShowResult> ShowAsync(
        DocumentId documentId,
        EditorId editorId);

    Task<EditorShowResult> ShowAsync<TSession>(
        DocumentId documentId)
        where TSession : class, IEditorSession;

    Task<ResourceOpenResult> OpenAsync(ResourceUri resource, bool chooseEditor = false, CancellationToken cancellationToken = default);

    /// <summary>Closes all tabs for <paramref name="documentId"/> when <paramref name="editorId"/> is <see langword="null"/>.</summary>
    Task<bool> CloseAsync(DocumentId documentId, EditorId? editorId = null);

    Task<bool> CloseAllAsync();
}
