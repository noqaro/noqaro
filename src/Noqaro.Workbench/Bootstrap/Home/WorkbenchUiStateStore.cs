using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Noqaro.Extensibility;
using Noqaro.Workbench.Runtime;
using R3;
using Zio;

namespace Noqaro.Workbench.Home;

public sealed record SavedDockPaneSlot(string? ActiveToolId, bool IsVisible);

public sealed record SavedDockLayoutState(
    SavedDockPaneSlot Left,
    SavedDockPaneSlot Right,
    SavedDockPaneSlot Bottom);

public sealed record WorkbenchUiState(
    ImmutableArray<ResourceUri> RecentDirectories,
    ImmutableDictionary<string, ImmutableArray<string>> ToolWindowOrder,
    ImmutableDictionary<string, double> ToolWindowSizes,
    SavedDockLayoutState? DockLayout,
    ImmutableArray<string> CommandPaletteHistory,
    ImmutableArray<string> CommandPalettePinned)
{
    public static WorkbenchUiState Empty { get; } = new(
        [],
        ImmutableDictionary<string, ImmutableArray<string>>.Empty,
        ImmutableDictionary<string, double>.Empty,
        null,
        [],
        []);
}

public sealed partial class WorkbenchUiStateStore : IDisposable
{
    private static readonly UPath StateFilePath = UPath.Root / "ui-state.json";

    private readonly AppHome? _home;
    private readonly SerialQueue _queue = new();
    private readonly SynchronizedReactiveProperty<ImmutableArray<ResourceUri>> _recentDirectories;
    private readonly SynchronizedReactiveProperty<ImmutableDictionary<string, ImmutableArray<string>>> _toolWindowOrder;
    private readonly SynchronizedReactiveProperty<ImmutableDictionary<string, double>> _toolWindowSizes;
    private readonly SynchronizedReactiveProperty<SavedDockLayoutState?> _dockLayout;
    private readonly SynchronizedReactiveProperty<ImmutableArray<string>> _commandPaletteHistory;
    private readonly SynchronizedReactiveProperty<ImmutableArray<string>> _commandPalettePinned;

    public WorkbenchUiStateStore(AppHome? home = null, WorkbenchUiState? initialState = null)
    {
        _home = home;
        var initial = initialState ?? WorkbenchUiState.Empty;
        _recentDirectories = new(initial.RecentDirectories.IsDefault ? [] : initial.RecentDirectories);
        _toolWindowOrder = new(initial.ToolWindowOrder);
        _toolWindowSizes = new(initial.ToolWindowSizes);
        _dockLayout = new(initial.DockLayout);
        _commandPaletteHistory = new(initial.CommandPaletteHistory.IsDefault ? [] : initial.CommandPaletteHistory);
        _commandPalettePinned = new(initial.CommandPalettePinned.IsDefault ? [] : initial.CommandPalettePinned);
    }

    public static async Task<WorkbenchUiStateStore> CreateAsync(
        AppHome? home,
        CancellationToken cancellationToken = default) =>
        new(home, await LoadAsync(home, cancellationToken).ConfigureAwait(false));

    public static async Task<WorkbenchUiState> LoadAsync(
        AppHome? home,
        CancellationToken cancellationToken = default)
    {
        if (home is null)
            return WorkbenchUiState.Empty;

        var json = await AppHome.ReadTextIfExistsAsync(home.State, StateFilePath, cancellationToken).ConfigureAwait(false);
        if (json is null)
            return WorkbenchUiState.Empty;

        try
        {
            var dto = JsonSerializer.Deserialize(json, UiStateJsonContext.Default.UiStateDto);
            if (dto is null)
                return WorkbenchUiState.Empty;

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

            return new WorkbenchUiState(
                recentDirectories,
                orderBuilder.ToImmutable(),
                sizeBuilder.ToImmutable(),
                dto.DockLayout,
                [.. (dto.CommandPaletteHistory ?? []).Where(static s => !string.IsNullOrWhiteSpace(s))],
                [.. (dto.CommandPalettePinned ?? []).Where(static s => !string.IsNullOrWhiteSpace(s))]);
        }
        catch (JsonException)
        {
            return WorkbenchUiState.Empty;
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

    public Task SetRecentDirectoriesAsync(ImmutableArray<ResourceUri> directories, CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            var normalized = directories.IsDefault ? [] : directories;
            if (_recentDirectories.Value.SequenceEqual(normalized))
                return;

            _recentDirectories.Value = normalized;
            await PersistLockedAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task SetToolWindowOrderAsync(
        ImmutableDictionary<string, ImmutableArray<string>> order,
        CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            if (OrderMapsEqual(_toolWindowOrder.Value, order))
                return;

            _toolWindowOrder.Value = order;
            await PersistLockedAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task SetToolWindowSizeAsync(
        string paneId,
        double size,
        CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            if (string.IsNullOrWhiteSpace(paneId) || !double.IsFinite(size) || size <= 0)
                return;

            var rounded = Math.Round(size);
            if (_toolWindowSizes.Value.TryGetValue(paneId, out var existing) && Math.Abs(existing - rounded) < 0.5)
                return;

            _toolWindowSizes.Value = _toolWindowSizes.Value.SetItem(paneId, rounded);
            await PersistLockedAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task SetDockLayoutAsync(
        SavedDockLayoutState layout,
        CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            ArgumentNullException.ThrowIfNull(layout);
            if (Equals(_dockLayout.Value, layout))
                return;

            _dockLayout.Value = layout;
            await PersistLockedAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task SetCommandPaletteHistoryAsync(ImmutableArray<string> history, CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            var normalized = history.IsDefault ? [] : history;
            if (_commandPaletteHistory.Value.SequenceEqual(normalized, StringComparer.Ordinal))
                return;

            _commandPaletteHistory.Value = normalized;
            await PersistLockedAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task SetCommandPalettePinnedAsync(ImmutableArray<string> pinned, CancellationToken cancellationToken = default) =>
        _queue.EnqueueAsync(async ct =>
        {
            var normalized = pinned.IsDefault ? [] : pinned;
            if (_commandPalettePinned.Value.SequenceEqual(normalized, StringComparer.Ordinal))
                return;

            _commandPalettePinned.Value = normalized;
            await PersistLockedAsync(ct).ConfigureAwait(false);
        }, cancellationToken);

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
        _queue.Dispose();
        _recentDirectories.Dispose();
        _toolWindowOrder.Dispose();
        _toolWindowSizes.Dispose();
        _dockLayout.Dispose();
        _commandPaletteHistory.Dispose();
        _commandPalettePinned.Dispose();
    }
}
