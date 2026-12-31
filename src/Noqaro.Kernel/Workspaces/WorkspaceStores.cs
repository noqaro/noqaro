using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Noqaro.Extensibility;
using R3;
using Zio;

namespace Noqaro.Kernel.Workspaces;

public sealed record WorkspaceCatalogSnapshot(
    ImmutableArray<ManagedWorkspaceRecord> Workspaces,
    WorkspaceId? ActiveWorkspaceId);

public sealed partial class WorkspaceCatalogStore(AppHome home) : IDisposable
{
    private static readonly UPath CatalogPath = UPath.Root / "workspaces" / "catalog.json";
    private readonly AsyncLock _ioLock = new();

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

    public async Task<WorkspaceCatalogSnapshot> LoadAsync(CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var json = await AppHome.ReadTextIfExistsAsync(home.State, CatalogPath, cancellationToken).ConfigureAwait(false);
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
        }
    }

    public async Task SaveAsync(
        ImmutableArray<ManagedWorkspaceRecord> workspaces,
        WorkspaceId? activeWorkspaceId,
        CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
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
            await AppHome.WriteTextAtomicallyAsync(home.State, CatalogPath, json, cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose() => _ioLock.Dispose();
}

public sealed partial class WorkspaceSessionStore(AppHome home) : IDisposable
{
    private static readonly UPath SessionsDir = UPath.Root / "sessions";
    private readonly AsyncLock _ioLock = new();

    [JsonSourceGenerationOptions(
        WriteIndented = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(SessionDto))]
    private sealed partial class WorkspaceSessionJsonContext : JsonSerializerContext;

    private sealed record OpenTabDto(string Resource, string EditorId);

    private sealed record SessionDto(
        string Id,
        List<string>? ExpandedPaths,
        List<OpenTabDto>? OpenTabs,
        OpenTabDto? ActiveTab);

    public async Task<WorkspaceSessionRecord?> LoadSessionAsync(WorkspaceId workspaceId, CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
            return await ReadSessionLockedAsync(workspaceId, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveSessionAsync(WorkspaceSessionRecord session, CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
            await WriteSessionLockedAsync(session, cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateExpandedPathsAsync(
        WorkspaceId workspaceId,
        ImmutableArray<string> expandedPaths,
        CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var existing = await ReadSessionLockedAsync(workspaceId, cancellationToken).ConfigureAwait(false);
            await WriteSessionLockedAsync(
                new WorkspaceSessionRecord(
                    workspaceId,
                    expandedPaths,
                    existing?.OpenTabs ?? [],
                    existing?.ActiveTab),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task UpdateOpenTabsAsync(
        WorkspaceId workspaceId,
        ImmutableArray<WorkspaceOpenTabRecord> openTabs,
        WorkspaceOpenTabRecord? activeTab,
        CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var existing = await ReadSessionLockedAsync(workspaceId, cancellationToken).ConfigureAwait(false);
            await WriteSessionLockedAsync(
                new WorkspaceSessionRecord(
                    workspaceId,
                    existing?.ExpandedPaths ?? [],
                    openTabs,
                    activeTab),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task DeleteSessionAsync(WorkspaceId workspaceId, CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var path = SessionsDir / $"{workspaceId}.json";
            await AppHome.DeleteIfExistsAsync(home.State, path, recursive: false, cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose() => _ioLock.Dispose();

    private async Task<WorkspaceSessionRecord?> ReadSessionLockedAsync(WorkspaceId workspaceId, CancellationToken ct)
    {
        var path = SessionsDir / $"{workspaceId}.json";
        var json = await AppHome.ReadTextIfExistsAsync(home.State, path, ct).ConfigureAwait(false);
        if (json is null)
            return null;

        try
        {
            var dto = JsonSerializer.Deserialize(json, WorkspaceSessionJsonContext.Default.SessionDto);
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
            JsonSerializer.Serialize(dto, WorkspaceSessionJsonContext.Default.SessionDto),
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

public sealed record SavedDockPaneSlot(string? ActiveToolId, bool IsVisible);

public sealed record SavedDockLayoutState(
    SavedDockPaneSlot Left,
    SavedDockPaneSlot Right,
    SavedDockPaneSlot Bottom);

public sealed record UiState(
    ImmutableArray<ResourceUri> RecentDirectories,
    ImmutableDictionary<string, ImmutableArray<string>> ToolWindowOrder,
    ImmutableDictionary<string, double> ToolWindowSizes,
    SavedDockLayoutState? DockLayout,
    ImmutableArray<string> CommandPaletteHistory,
    ImmutableArray<string> CommandPalettePinned)
{
    public static UiState Empty { get; } = new(
        [],
        ImmutableDictionary<string, ImmutableArray<string>>.Empty,
        ImmutableDictionary<string, double>.Empty,
        null,
        [],
        []);
}

public sealed partial class UiStateStore : IDisposable
{
    private static readonly UPath StateFilePath = UPath.Root / "ui-state.json";

    private readonly AppHome? _home;
    private readonly AsyncLock _ioLock = new();
    private readonly SynchronizedReactiveProperty<ImmutableArray<ResourceUri>> _recentDirectories;
    private readonly SynchronizedReactiveProperty<ImmutableDictionary<string, ImmutableArray<string>>> _toolWindowOrder;
    private readonly SynchronizedReactiveProperty<ImmutableDictionary<string, double>> _toolWindowSizes;
    private readonly SynchronizedReactiveProperty<SavedDockLayoutState?> _dockLayout;
    private readonly SynchronizedReactiveProperty<ImmutableArray<string>> _commandPaletteHistory;
    private readonly SynchronizedReactiveProperty<ImmutableArray<string>> _commandPalettePinned;

    public UiStateStore(AppHome? home = null, UiState? initialState = null)
    {
        _home = home;
        var initial = initialState ?? UiState.Empty;
        _recentDirectories = new(initial.RecentDirectories.IsDefault ? [] : initial.RecentDirectories);
        _toolWindowOrder = new(initial.ToolWindowOrder);
        _toolWindowSizes = new(initial.ToolWindowSizes);
        _dockLayout = new(initial.DockLayout);
        _commandPaletteHistory = new(initial.CommandPaletteHistory.IsDefault ? [] : initial.CommandPaletteHistory);
        _commandPalettePinned = new(initial.CommandPalettePinned.IsDefault ? [] : initial.CommandPalettePinned);
    }

    public static async Task<UiStateStore> CreateAsync(
        AppHome? home,
        CancellationToken cancellationToken = default) =>
        new(home, await LoadAsync(home, cancellationToken).ConfigureAwait(false));

    public static async Task<UiState> LoadAsync(
        AppHome? home,
        CancellationToken cancellationToken = default)
    {
        if (home is null)
            return UiState.Empty;

        var json = await AppHome.ReadTextIfExistsAsync(home.State, StateFilePath, cancellationToken).ConfigureAwait(false);
        if (json is null)
            return UiState.Empty;

        try
        {
            var dto = JsonSerializer.Deserialize(json, UiStateJsonContext.Default.UiStateDto);
            if (dto is null)
                return UiState.Empty;

            ImmutableArray<ResourceUri> recentDirectories = [.. (dto.RecentDirectories ?? [])
                .Select(static s => ResourceUri.TryParse(s, out var uri) ? (ResourceUri?)uri : null)
                .Where(static u => u is not null)
                .Select(static u => u!.Value)];

            var orderBuilder = ImmutableDictionary.CreateBuilder<string, ImmutableArray<string>>(StringComparer.Ordinal);
            if (dto.ToolWindowOrder is not null)
            {
                foreach (var (key, list) in dto.ToolWindowOrder)
                {
                    if (!string.IsNullOrWhiteSpace(key) && list is not null)
                        orderBuilder[key] = [.. list.Where(static id => !string.IsNullOrWhiteSpace(id))];
                }
            }

            var sizeBuilder = ImmutableDictionary.CreateBuilder<string, double>(StringComparer.Ordinal);
            if (dto.ToolWindowSizes is not null)
            {
                foreach (var (key, value) in dto.ToolWindowSizes)
                {
                    if (!string.IsNullOrWhiteSpace(key) && double.IsFinite(value) && value > 0)
                        sizeBuilder[key] = Math.Round(value);
                }
            }

            return new UiState(
                recentDirectories,
                orderBuilder.ToImmutable(),
                sizeBuilder.ToImmutable(),
                dto.DockLayout,
                [.. (dto.CommandPaletteHistory ?? []).Where(static s => !string.IsNullOrWhiteSpace(s))],
                [.. (dto.CommandPalettePinned ?? []).Where(static s => !string.IsNullOrWhiteSpace(s))]);
        }
        catch (JsonException)
        {
            return UiState.Empty;
        }
    }

    [JsonSourceGenerationOptions(
        WriteIndented = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(UiStateDto))]
    private sealed partial class UiStateJsonContext : JsonSerializerContext;

    private sealed record UiStateDto(
        List<string>? RecentDirectories,
        Dictionary<string, List<string>>? ToolWindowOrder,
        List<string>? CommandPaletteHistory,
        List<string>? CommandPalettePinned,
        Dictionary<string, double>? ToolWindowSizes = null,
        SavedDockLayoutState? DockLayout = null);

    public ReadOnlyReactiveProperty<ImmutableArray<ResourceUri>> RecentDirectories => _recentDirectories;
    public ReadOnlyReactiveProperty<ImmutableDictionary<string, ImmutableArray<string>>> ToolWindowOrder => _toolWindowOrder;
    public ReadOnlyReactiveProperty<ImmutableDictionary<string, double>> ToolWindowSizes => _toolWindowSizes;
    public ReadOnlyReactiveProperty<SavedDockLayoutState?> DockLayout => _dockLayout;
    public ReadOnlyReactiveProperty<ImmutableArray<string>> CommandPaletteHistory => _commandPaletteHistory;
    public ReadOnlyReactiveProperty<ImmutableArray<string>> CommandPalettePinned => _commandPalettePinned;

    public async Task SetRecentDirectoriesAsync(ImmutableArray<ResourceUri> directories, CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var normalized = directories.IsDefault ? [] : directories;
            if (_recentDirectories.Value.SequenceEqual(normalized))
                return;

            _recentDirectories.Value = normalized;
            await PersistLockedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SetToolWindowOrderAsync(
        ImmutableDictionary<string, ImmutableArray<string>> order,
        CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            if (OrderMapsEqual(_toolWindowOrder.Value, order))
                return;

            _toolWindowOrder.Value = order;
            await PersistLockedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SetToolWindowSizeAsync(
        string paneId,
        double size,
        CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(paneId) || !double.IsFinite(size) || size <= 0)
                return;

            var rounded = Math.Round(size);
            if (_toolWindowSizes.Value.TryGetValue(paneId, out var existing) && Math.Abs(existing - rounded) < 0.5)
                return;

            _toolWindowSizes.Value = _toolWindowSizes.Value.SetItem(paneId, rounded);
            await PersistLockedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SetDockLayoutAsync(
        SavedDockLayoutState layout,
        CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            ArgumentNullException.ThrowIfNull(layout);
            if (Equals(_dockLayout.Value, layout))
                return;

            _dockLayout.Value = layout;
            await PersistLockedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SetCommandPaletteHistoryAsync(ImmutableArray<string> history, CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var normalized = history.IsDefault ? [] : history;
            if (_commandPaletteHistory.Value.SequenceEqual(normalized, StringComparer.Ordinal))
                return;

            _commandPaletteHistory.Value = normalized;
            await PersistLockedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SetCommandPalettePinnedAsync(ImmutableArray<string> pinned, CancellationToken cancellationToken = default)
    {
        using (await _ioLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var normalized = pinned.IsDefault ? [] : pinned;
            if (_commandPalettePinned.Value.SequenceEqual(normalized, StringComparer.Ordinal))
                return;

            _commandPalettePinned.Value = normalized;
            await PersistLockedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private Task PersistLockedAsync(CancellationToken ct)
    {
        if (_home is null)
            return Task.CompletedTask;

        var recents = _recentDirectories.Value;
        var order = _toolWindowOrder.Value;
        var sizes = _toolWindowSizes.Value;
        var layout = _dockLayout.Value;
        var history = _commandPaletteHistory.Value;
        var pinned = _commandPalettePinned.Value;

        var dto = new UiStateDto(
            recents.IsEmpty ? null : [.. recents.Select(static r => r.ToString())],
            order.IsEmpty ? null : order.ToDictionary(static kv => kv.Key, static kv => kv.Value.ToList(), StringComparer.Ordinal),
            history.IsEmpty ? null : [.. history],
            pinned.IsEmpty ? null : [.. pinned],
            sizes.IsEmpty ? null : sizes.ToDictionary(static kv => kv.Key, static kv => kv.Value, StringComparer.Ordinal),
            layout);

        var json = JsonSerializer.Serialize(dto, UiStateJsonContext.Default.UiStateDto);
        return AppHome.WriteTextAtomicallyAsync(_home.State, StateFilePath, json, ct);
    }

    private static bool OrderMapsEqual(
        ImmutableDictionary<string, ImmutableArray<string>> left,
        ImmutableDictionary<string, ImmutableArray<string>> right)
    {
        if (left.Count != right.Count)
            return false;

        foreach (var (key, leftArr) in left)
        {
            if (!right.TryGetValue(key, out var rightArr) || !leftArr.SequenceEqual(rightArr, StringComparer.Ordinal))
                return false;
        }

        return true;
    }

    public void Dispose()
    {
        _ioLock.Dispose();
        _recentDirectories.Dispose();
        _toolWindowOrder.Dispose();
        _toolWindowSizes.Dispose();
        _dockLayout.Dispose();
        _commandPaletteHistory.Dispose();
        _commandPalettePinned.Dispose();
    }
}
