using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Workspace;
using Zio;

namespace Noqaro.Workbench.Documents;

public sealed record RecoveryDraftEntry(
    DocumentId DocumentId,
    WorkspaceId WorkspaceId,
    ResourceUri Resource,
    DocumentModelId ModelId,
    ImmutableArray<EditorId> EditorIds,
    ContentFingerprint BaseFingerprint);

public sealed record LoadedRecoveryDraft(
    RecoveryDraftEntry Entry,
    byte[] DraftBytes);

public sealed partial class DocumentRecoveryStore(AppHome home) : IDisposable
{
    private static readonly UPath RecoveryDir = UPath.Root / "recovery";
    private static readonly UPath IndexPath = RecoveryDir / "index.json";

    private readonly SerialQueue _queue = new();
    private readonly Dictionary<DocumentId, RecoveryEntryDto> _activeEntries = [];
    private int _disposed;

    [JsonSourceGenerationOptions(
        WriteIndented = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(RecoveryIndexDto))]
    private sealed partial class DocumentRecoveryJsonContext : JsonSerializerContext;

    private sealed record RecoveryIndexDto(List<RecoveryEntryDto> Entries);

    private sealed record RecoveryEntryDto(
        string DocumentId,
        string WorkspaceId,
        string Resource,
        string ModelId,
        List<string> EditorIds,
        long BaseLength,
        long BaseLastWriteUtcTicks,
        string? BaseSha256Hex,
        string DraftFileName);

    public Task<ImmutableArray<LoadedRecoveryDraft>> LoadPendingDraftsAsync(CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync<ImmutableArray<LoadedRecoveryDraft>>(async ct =>
        {
            var json = await AppHome.ReadTextIfExistsAsync(home.State, IndexPath, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
                return [];

            RecoveryIndexDto? index;
            try
            {
                index = JsonSerializer.Deserialize(json, DocumentRecoveryJsonContext.Default.RecoveryIndexDto);
            }
            catch (JsonException)
            {
                return [];
            }

            if (index?.Entries is not { Count: > 0 } entries)
                return [];

            var results = ImmutableArray.CreateBuilder<LoadedRecoveryDraft>(entries.Count);
            foreach (var dto in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (!TryFromDto(dto, out var entry))
                    continue;

                var blobPath = RecoveryDir / dto.DraftFileName;
                if (!await home.State.FileExistsAsync(blobPath, ct).ConfigureAwait(false))
                    continue;

                try
                {
                    var bytes = await AppHome.ReadBytesAsync(home.State, blobPath, ct).ConfigureAwait(false);
                    results.Add(new LoadedRecoveryDraft(entry, bytes));
                }
                catch (IOException)
                {
                }
            }

            return results.ToImmutable();
        }, cancellationToken);

    public Task UpsertDraftAsync(
        RecoveryDraftEntry entry,
        ReadOnlyMemory<byte> draftBytes,
        CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            var draftFileName = $"{entry.DocumentId.Value:N}.bak";
            var blobPath = RecoveryDir / draftFileName;
            await AppHome.WriteBytesAtomicallyAsync(home.State, blobPath, draftBytes, ct).ConfigureAwait(false);

            _activeEntries[entry.DocumentId] = ToDto(entry, draftFileName);
            await WriteIndexLockedAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task RemoveDraftAsync(DocumentId documentId, CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            var draftFileName = _activeEntries.Remove(documentId, out var removed)
                ? removed.DraftFileName
                : $"{documentId.Value:N}.bak";

            await AppHome.DeleteIfExistsAsync(home.State, RecoveryDir / draftFileName, recursive: false, ct).ConfigureAwait(false);
            if (_activeEntries.Count == 0)
            {
                await AppHome.DeleteIfExistsAsync(home.State, RecoveryDir, recursive: true, ct).ConfigureAwait(false);
            }
            else
            {
                await WriteIndexLockedAsync(ct).ConfigureAwait(false);
            }
        }, cancellationToken);

    public Task PruneStaleDraftFilesAsync(CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            if (_activeEntries.Count == 0)
            {
                await AppHome.DeleteIfExistsAsync(home.State, RecoveryDir, recursive: true, ct).ConfigureAwait(false);
                return;
            }

            if (!await home.State.DirectoryExistsAsync(RecoveryDir, ct).ConfigureAwait(false))
                return;

            var keepFiles = _activeEntries.Values
                .Select(static e => e.DraftFileName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            keepFiles.Add("index.json");

            await foreach (var filePath in home.State.EnumerateFilesAsync(RecoveryDir, ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                var name = filePath.GetName();
                if (!keepFiles.Contains(name))
                    await AppHome.DeleteIfExistsAsync(home.State, filePath, recursive: false, ct).ConfigureAwait(false);
            }

            await WriteIndexLockedAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task ClearAllAsync(CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            _activeEntries.Clear();
            await AppHome.DeleteIfExistsAsync(home.State, RecoveryDir, recursive: true, ct).ConfigureAwait(false);
        }, cancellationToken);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _queue.Dispose();
    }

    private Task WriteIndexLockedAsync(CancellationToken ct)
    {
        var dto = new RecoveryIndexDto([.. _activeEntries.Values]);
        var json = JsonSerializer.Serialize(dto, DocumentRecoveryJsonContext.Default.RecoveryIndexDto);
        return AppHome.WriteTextAtomicallyAsync(home.State, IndexPath, json, ct);
    }

    private static RecoveryEntryDto ToDto(RecoveryDraftEntry entry, string draftFileName) =>
        new(
            entry.DocumentId.Value.ToString("N"),
            entry.WorkspaceId.Value.ToString("D"),
            entry.Resource.ToString(),
            entry.ModelId.Value,
            [.. entry.EditorIds.Select(static e => e.Value)],
            entry.BaseFingerprint.Length,
            entry.BaseFingerprint.LastWriteUtc.Ticks,
            entry.BaseFingerprint.HasHash ? Convert.ToHexString(entry.BaseFingerprint.Sha256.AsSpan()) : null,
            draftFileName);

    private static bool TryFromDto(
        RecoveryEntryDto dto,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out RecoveryDraftEntry? entry)
    {
        entry = null;
        if (!Guid.TryParse(dto.DocumentId, out var docGuid) ||
            string.IsNullOrWhiteSpace(dto.Resource) ||
            !ResourceUri.TryParse(dto.Resource, out var resource) ||
            string.IsNullOrWhiteSpace(dto.ModelId) ||
            !DocumentModelId.TryParse(dto.ModelId, null, out var modelId) ||
            string.IsNullOrWhiteSpace(dto.DraftFileName))
        {
            return false;
        }

        var wsId = Guid.TryParse(dto.WorkspaceId, out var wsGuid)
            ? new WorkspaceId(wsGuid)
            : WorkspacePathRules.EmptySessionId;

        var editorIds = ImmutableArray.CreateBuilder<EditorId>();
        if (dto.EditorIds is not null)
        {
            foreach (var rawEditor in dto.EditorIds)
            {
                if (EditorId.TryParse(rawEditor, null, out var parsedEditor) && !editorIds.Contains(parsedEditor))
                    editorIds.Add(parsedEditor);
            }
        }

        ImmutableArray<byte> sha256 = [];
        if (!string.IsNullOrWhiteSpace(dto.BaseSha256Hex))
        {
            try
            {
                sha256 = ImmutableCollectionsMarshal.AsImmutableArray(Convert.FromHexString(dto.BaseSha256Hex));
            }
            catch (FormatException)
            {
                sha256 = [];
            }
        }

        var baseFp = new ContentFingerprint(
            dto.BaseLength,
            new DateTime(dto.BaseLastWriteUtcTicks, DateTimeKind.Utc),
            sha256);

        entry = new RecoveryDraftEntry(
            new DocumentId(docGuid),
            wsId,
            resource,
            modelId,
            editorIds.ToImmutable(),
            baseFp);
        return true;
    }
}
