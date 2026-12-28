using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Runtime;
using Zio;

namespace Noqaro.Workbench.Workspace;

public sealed record WorkspaceCatalogSnapshot(
    ImmutableArray<ManagedWorkspaceRecord> Workspaces,
    WorkspaceId? ActiveWorkspaceId);

public sealed partial class WorkspaceCatalogStorage(AppHome home) : IDisposable
{
    private static readonly UPath CatalogPath = UPath.Root / "workspaces" / "catalog.json";
    private readonly SerialQueue _queue = new();

    [JsonSourceGenerationOptions(
        WriteIndented = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(CatalogDto))]
    private sealed partial class CatalogJsonContext : JsonSerializerContext;

    private sealed record CatalogDto(
        int SchemaVersion,
        string? ActiveWorkspaceId,
        List<WorkspaceDto>? Workspaces);

    private sealed record WorkspaceDto(
        string Id,
        string Name,
        List<WorkspaceMountJsonDto>? Mounts,
        Dictionary<string, string>? LocalVariables,
        Dictionary<string, string>? VariableHints,
        List<string>? Excludes,
        DateTimeOffset LastOpenedUtc,
        DateTimeOffset? ArchivedAtUtc = null);

    public Task<WorkspaceCatalogSnapshot> LoadAsync(CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync<WorkspaceCatalogSnapshot>(async ct =>
        {
            var json = await AppHome.ReadTextIfExistsAsync(home.State, CatalogPath, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(json))
                return new WorkspaceCatalogSnapshot([], null);

            try
            {
                var dto = JsonSerializer.Deserialize(json, CatalogJsonContext.Default.CatalogDto);
                if (dto is null)
                    return new WorkspaceCatalogSnapshot([], null);

                WorkspaceId? activeId = Guid.TryParse(dto.ActiveWorkspaceId, out var activeGuid) && activeGuid != Guid.Empty
                    ? new WorkspaceId(activeGuid)
                    : null;

                if (dto.Workspaces is not { Count: > 0 })
                    return new WorkspaceCatalogSnapshot([], null);

                var builder = ImmutableArray.CreateBuilder<ManagedWorkspaceRecord>(dto.Workspaces.Count);
                foreach (var item in dto.Workspaces)
                {
                    if (!Guid.TryParse(item.Id, out var guid) || guid == Guid.Empty || string.IsNullOrWhiteSpace(item.Name))
                        continue;

                    var mounts = ImmutableArray.CreateBuilder<MountDefinition>();
                    foreach (var m in item.Mounts ?? [])
                    {
                        if (m.TryToDefinition(out var def, out _))
                            mounts.Add(def);
                    }

                    var localVars = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (item.LocalVariables is { Count: > 0 })
                    {
                        foreach (var (k, v) in item.LocalVariables)
                        {
                            var trimmed = v?.Trim();
                            if (TemplateVariableName.IsValid(k) && !string.IsNullOrEmpty(trimmed))
                                localVars[k] = trimmed;
                        }
                    }

                    var hints = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (item.VariableHints is { Count: > 0 })
                    {
                        foreach (var (k, v) in item.VariableHints)
                        {
                            if (TemplateVariableName.IsValid(k))
                                hints[k] = v ?? string.Empty;
                        }
                    }

                    ImmutableArray<string> excludes = item.Excludes is { Count: > 0 }
                        ? [.. item.Excludes.Where(static e => !string.IsNullOrWhiteSpace(e)).Select(static e => e.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)]
                        : WorkspaceContract.DefaultExcludes;

                    builder.Add(new ManagedWorkspaceRecord(
                        new WorkspaceId(guid),
                        item.Name.Trim(),
                        mounts.ToImmutable(),
                        localVars.ToImmutable(),
                        hints.ToImmutable(),
                        excludes,
                        item.LastOpenedUtc,
                        item.ArchivedAtUtc));
                }

                var records = builder.ToImmutable();
                if (activeId is { } targetId && !records.Any(r => r.Id == targetId && !r.IsArchived))
                    activeId = null;

                return new WorkspaceCatalogSnapshot(records, activeId);
            }
            catch (JsonException)
            {
                return new WorkspaceCatalogSnapshot([], null);
            }
        }, cancellationToken);

    public Task SaveAsync(
        ImmutableArray<ManagedWorkspaceRecord> workspaces,
        WorkspaceId? activeWorkspaceId,
        CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            var dto = new CatalogDto(
                WorkspaceContract.CurrentManifestVersion,
                activeWorkspaceId?.Value.ToString("D"),
                workspaces.Select(static w => new WorkspaceDto(
                    w.Id.Value.ToString("D"),
                    w.Name,
                    w.Mounts.Select(WorkspaceMountJsonDto.FromDefinition).ToList(),
                    w.LocalVariables.Count > 0
                        ? w.LocalVariables.OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(static kv => kv.Key, static kv => kv.Value)
                        : null,
                    w.VariableHints.Count > 0
                        ? w.VariableHints.OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(static kv => kv.Key, static kv => kv.Value)
                        : null,
                    w.Excludes.IsDefaultOrEmpty ? null : [.. w.Excludes],
                    w.LastOpenedUtc,
                    w.ArchivedAtUtc)).ToList());

            var json = JsonSerializer.Serialize(dto, CatalogJsonContext.Default.CatalogDto);
            await AppHome.WriteTextAtomicallyAsync(home.State, CatalogPath, json, ct).ConfigureAwait(false);
        }, cancellationToken);

    public void Dispose() => _queue.Dispose();
}
