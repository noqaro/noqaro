namespace Noqaro.Extensibility;

/// <summary>Opaque token identifying a distinct document content state; allocate new tokens via <see cref="Next"/>.</summary>
public readonly struct ContentVersion : IEquatable<ContentVersion>
{
    private static long _nextToken;
    private readonly long _token;

    private ContentVersion(long token) => _token = token;

    public bool IsValid => _token > 0;

    public static ContentVersion Next() => new(Interlocked.Increment(ref _nextToken));

    public bool Equals(ContentVersion other) => _token == other._token;
    public override bool Equals(object? obj) => obj is ContentVersion other && Equals(other);
    public override int GetHashCode() => _token.GetHashCode();
    public override string ToString() => _token > 0 ? $"v{_token}" : "uninitialized";

    public static bool operator ==(ContentVersion left, ContentVersion right) => left.Equals(right);
    public static bool operator !=(ContentVersion left, ContentVersion right) => !left.Equals(right);
}

[Flags]
public enum DocumentReadOnlyReasons
{
    None = 0,
    ContentModel = 1 << 0,
    FileAttribute = 1 << 1,
    MountPolicy = 1 << 2
}

public enum DocumentExternalStatus
{
    InSync,
    ModifiedExternally,
    DeletedExternally
}

public sealed record DocumentInfo(
    DocumentId Id,
    ContentVersion Version,
    ResourceUri Resource,
    DocumentModelId ModelId,
    string Title,
    DocumentReadOnlyReasons ReadOnlyReasons = DocumentReadOnlyReasons.None,
    bool IsDirty = false,
    DocumentExternalStatus ExternalStatus = DocumentExternalStatus.InSync)
{
    public bool IsReadOnly => ReadOnlyReasons != DocumentReadOnlyReasons.None;
    public bool HasExternalConflict => ExternalStatus != DocumentExternalStatus.InSync;
}

public enum DocumentContentRejectionKind
{
    UnsupportedContent,
    InvalidContent
}

public sealed record DocumentContentRejection(DocumentContentRejectionKind Kind, string Message);

public sealed record DocumentRead<TContent>(TContent Content);
public sealed record DocumentReadRejected(DocumentContentRejection Reason);
public union DocumentReadResult<TContent>(DocumentRead<TContent>, DocumentReadRejected);

public enum SaveAsMode
{
    CreateNew,
    ReplaceExisting
}

public enum SaveConflictPolicy
{
    Reject,
    Overwrite
}

public sealed record DocumentSaved(DocumentInfo Info);
public sealed record DocumentSaveConflict(string Message);
public sealed record DocumentSaveFailed(string Message);
public union DocumentSaveResult(DocumentSaved, DocumentSaveConflict, DocumentSaveFailed);

public sealed record DocumentReloaded(DocumentInfo Info);
public sealed record DocumentReloadRejected(string Message);
public union DocumentReloadResult(DocumentReloaded, DocumentReloadRejected);
