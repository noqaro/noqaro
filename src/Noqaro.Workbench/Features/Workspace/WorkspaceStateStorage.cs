using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Runtime;
using Zio;

namespace Noqaro.Workbench.Workspace;

public sealed partial class WorkspaceStateStorage(AppHome home) : IDisposable
{
    private static readonly UPath SessionsDir = UPath.Root / "sessions";

    private readonly SerialQueue _queue = new();

    [JsonSourceGenerationOptions(
        WriteIndented = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(SessionDto))]
    private sealed partial class WorkspaceStateJsonContext : JsonSerializerContext;

    private sealed record OpenTabDto(string Resource, string EditorId);

    private sealed record SessionDto(
        string Id,
        List<string>? ExpandedPaths,
        List<OpenTabDto>? OpenTabs,
        OpenTabDto? ActiveTab);

    public Task<WorkspaceSessionRecord?> LoadSessionAsync(WorkspaceId workspaceId, CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync<WorkspaceSessionRecord?>(ct => ReadSessionLockedAsync(workspaceId, ct), cancellationToken);

    public Task SaveSessionAsync(WorkspaceSessionRecord session, CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(ct => WriteSessionLockedAsync(session, ct), cancellationToken);

    public Task UpdateExpandedPathsAsync(
        WorkspaceId workspaceId,
        ImmutableArray<string> expandedPaths,
        CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            var existing = await ReadSessionLockedAsync(workspaceId, ct).ConfigureAwait(false);
            await WriteSessionLockedAsync(
                new WorkspaceSessionRecord(
                    workspaceId,
                    expandedPaths,
                    existing?.OpenTabs ?? [],
                    existing?.ActiveTab),
                ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task UpdateOpenTabsAsync(
        WorkspaceId workspaceId,
        ImmutableArray<WorkspaceOpenTabRecord> openTabs,
        WorkspaceOpenTabRecord? activeTab,
        CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            var existing = await ReadSessionLockedAsync(workspaceId, ct).ConfigureAwait(false);
            await WriteSessionLockedAsync(
                new WorkspaceSessionRecord(
                    workspaceId,
                    existing?.ExpandedPaths ?? [],
                    openTabs,
                    activeTab),
                ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task DeleteSessionAsync(WorkspaceId workspaceId, CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            var path = SessionsDir / $"{workspaceId}.json";
            await AppHome.DeleteIfExistsAsync(home.State, path, recursive: false, ct).ConfigureAwait(false);
        }, cancellationToken);

    public void Dispose() => _queue.Dispose();

    private async Task<WorkspaceSessionRecord?> ReadSessionLockedAsync(WorkspaceId workspaceId, CancellationToken ct)
    {
        var path = SessionsDir / $"{workspaceId}.json";
        var json = await AppHome.ReadTextIfExistsAsync(home.State, path, ct).ConfigureAwait(false);
        if (json is null)
            return null;

        try
        {
            var dto = JsonSerializer.Deserialize(json, WorkspaceStateJsonContext.Default.SessionDto);
            if (dto is null)
                return null;

            var tabs = (dto.OpenTabs ?? [])
                .Select(TryParseTab)
                .Where(static t => t is not null)
                .Select(static t => t!)
                .ToImmutableArray();
            var active = TryParseTab(dto.ActiveTab);

            return new WorkspaceSessionRecord(
                workspaceId,
                [.. (dto.ExpandedPaths ?? [])],
                tabs,
                active);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private Task WriteSessionLockedAsync(WorkspaceSessionRecord session, CancellationToken ct)
    {
        var path = SessionsDir / $"{session.Id}.json";
        var dto = new SessionDto(
            session.Id.ToString(),
            [.. session.ExpandedPaths],
            [.. session.OpenTabs.Select(ToDto)],
            session.ActiveTab is { } active ? ToDto(active) : null);
        return AppHome.WriteTextAtomicallyAsync(
            home.State,
            path,
            JsonSerializer.Serialize(dto, WorkspaceStateJsonContext.Default.SessionDto),
            ct);
    }

    private static WorkspaceOpenTabRecord? TryParseTab(OpenTabDto? dto)
    {
        if (dto is null ||
            string.IsNullOrWhiteSpace(dto.Resource) ||
            string.IsNullOrWhiteSpace(dto.EditorId) ||
            !ResourceUri.TryParse(dto.Resource, out var uri) ||
            !EditorId.TryParse(dto.EditorId, null, out var editorId))
        {
            return null;
        }

        return new WorkspaceOpenTabRecord(uri, editorId);
    }

    private static OpenTabDto ToDto(WorkspaceOpenTabRecord record) =>
        new(record.Resource.ToString(), record.EditorId.Value);
}
