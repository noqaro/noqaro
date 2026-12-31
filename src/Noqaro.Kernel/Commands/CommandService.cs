using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Kernel.Extensibility;
using Noqaro.Kernel.Settings;
using R3;

namespace Noqaro.Kernel.Commands;

public interface ICommandTargetProvider
{
    CommandScope ActiveScope { get; }
    Observable<Unit> ActiveTargetChanged { get; }
    bool TryGetActiveTarget(CommandScope scope, [NotNullWhen(true)] out object? target);
}

internal static partial class CommandLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Command {CommandId} CanExecute() failed; treating as disabled.")]
    public static partial void CanExecuteFailed(ILogger logger, CommandId commandId, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Command {CommandId} execution failed.")]
    public static partial void ExecutionFailed(ILogger logger, CommandId commandId, Exception ex);
}

public sealed class CommandService : IDisposable
{
    private const int MaxExecutionDepth = 16;
    private static readonly AsyncLocal<int> ExecutionDepth = new();

    private readonly ContributionRegistry _contributions;
    private readonly ILogger<CommandService> _logger;
    private readonly ICommandTargetProvider? _targetProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<CommandContributionItem, WatchedCommand> _globalCache = [];
    private readonly List<WatchedCommand> _activeTargetWatchers = [];
    private readonly Subject<CommandId> _canExecuteChanged = new();
    private readonly IDisposable _contributionSubscription;
    private readonly IDisposable? _targetSubscription;
    private object? _watchedTargetInstance;
    private CommandScope _watchedTargetScope = CommandScope.Workbench;
    private int _disposed;

    public CommandService(
        ContributionRegistry contributions,
        ILogger<CommandService> logger,
        ICommandTargetProvider? targetProvider = null)
    {
        _contributions = contributions;
        _logger = logger;
        _targetProvider = targetProvider;

        _contributionSubscription = _contributions.Subscribe(_ => PruneGlobalCache(), emitCurrent: false);
        _targetSubscription = _targetProvider?.ActiveTargetChanged.Subscribe(_ => RefreshActiveTargetSubscriptions());
    }

    public IReadOnlyList<CommandDescriptor> All => _contributions.Current.Commands;
    public CommandScope ActiveScope => _targetProvider?.ActiveScope ?? CommandScope.Workbench;
    public Observable<CommandId> CanExecuteChanged => _canExecuteChanged;

    public bool IsInActiveScopePath(CommandScope scope)
    {
        var normalized = scope.Value is null ? CommandScope.Workbench : scope;
        return normalized == CommandScope.Workbench || normalized == ActiveScope;
    }

    public bool CanExecute(CommandId id) =>
        _contributions.Current.TryGetCommand(id, out var item) && InvokeCanExecute(id, item);

    public async Task<CommandResult> ExecuteAsync(CommandId id, CancellationToken ct = default)
    {
        if (!_contributions.Current.TryGetCommand(id, out var item))
            return new CommandUnknown(id);

        if (ct.IsCancellationRequested)
            return new CommandCanceled(id);

        if (!TryResolveCommand(id, item, out var command) || !InvokeCanExecuteCore(id, command))
            return new CommandUnavailable(id);

        var depth = ExecutionDepth.Value;
        if (depth >= MaxExecutionDepth)
            return new CommandFailed(id, $"Command execution depth limit ({MaxExecutionDepth}) exceeded.");

        ExecutionDepth.Value = depth + 1;
        try
        {
            if (command is IAsyncRelayCommand asyncCommand)
            {
                var task = asyncCommand.ExecuteAsync(null);
                if (!task.IsCompleted && ct.CanBeCanceled)
                {
                    using var reg = ct.Register(static state => ((IAsyncRelayCommand)state!).Cancel(), asyncCommand);
                    await task.ConfigureAwait(false);
                }
                else
                {
                    await task.ConfigureAwait(false);
                }
            }
            else
            {
                command.Execute(null);
            }

            return ct.IsCancellationRequested
                ? new CommandCanceled(id)
                : CommandSucceeded.Instance;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new CommandCanceled(id);
        }
        catch (Exception error)
        {
            CommandLog.ExecutionFailed(_logger, id, error);
            return new CommandFailed(id, error.Message);
        }
        finally
        {
            ExecutionDepth.Value = depth;
        }
    }

    private bool InvokeCanExecute(CommandId id, CommandContributionItem item) =>
        TryResolveCommand(id, item, out var command) && InvokeCanExecuteCore(id, command);

    private bool InvokeCanExecuteCore(CommandId id, ICommand command)
    {
        try
        {
            return command.CanExecute(null);
        }
        catch (Exception ex)
        {
            CommandLog.CanExecuteFailed(_logger, id, ex);
            return false;
        }
    }

    private bool TryResolveCommand(
        CommandId id,
        CommandContributionItem item,
        [NotNullWhen(true)] out ICommand? command)
    {
        command = null;
        if (item.Accessor is not { } accessor)
            return false;

        try
        {
            switch (accessor)
            {
                case GlobalCommandAccessor(var factory):
                    command = ResolveOrCacheGlobalCommand(id, item, factory);
                    return true;

                case TargetCommandAccessor(var selector):
                    if (_targetProvider is null || !_targetProvider.TryGetActiveTarget(item.Descriptor.Scope, out var target))
                        return false;

                    EnsureTargetSubscriptions(item.Descriptor.Scope, target);
                    command = selector(target);
                    return true;

                default:
                    return false;
            }
        }
        catch (Exception ex)
        {
            CommandLog.CanExecuteFailed(_logger, id, ex);
            return false;
        }
    }

    private ICommand ResolveOrCacheGlobalCommand(
        CommandId id,
        CommandContributionItem item,
        Func<IServiceProvider, ICommand> factory)
    {
        lock (_gate)
        {
            if (_globalCache.TryGetValue(item, out var cached))
                return cached.Command;
        }

        var resolved = _contributions.Activate(sp =>
        {
            var effectiveSp = item.ServiceProviderSelector is { } select ? select(sp) : sp;
            return factory(effectiveSp);
        });

        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return resolved;

            if (_globalCache.TryGetValue(item, out var existing))
                return existing.Command;

            EventHandler handler = (_, _) => EmitCanExecuteChanged(id);
            resolved.CanExecuteChanged += handler;
            var watched = new WatchedCommand(id, resolved, handler);
            _globalCache[item] = watched;
        }

        return resolved;
    }

    private void EnsureTargetSubscriptions(CommandScope scope, object target)
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 ||
                (ReferenceEquals(_watchedTargetInstance, target) && _watchedTargetScope == scope))
            {
                return;
            }

            DetachActiveTargetWatchersLocked();
            _watchedTargetInstance = target;
            _watchedTargetScope = scope;

            foreach (var cmdItem in _contributions.Current.CommandsById.Values)
            {
                if (cmdItem.Descriptor.Scope != scope ||
                    cmdItem.Accessor?.Value is not TargetCommandAccessor(var selector))
                {
                    continue;
                }

                try
                {
                    var cmd = selector(target);
                    var cmdId = cmdItem.Descriptor.Id;
                    EventHandler handler = (_, _) => EmitCanExecuteChanged(cmdId);
                    cmd.CanExecuteChanged += handler;
                    _activeTargetWatchers.Add(new WatchedCommand(cmdId, cmd, handler));
                }
                catch (Exception ex)
                {
                    CommandLog.CanExecuteFailed(_logger, cmdItem.Descriptor.Id, ex);
                }
            }
        }
    }

    private void RefreshActiveTargetSubscriptions()
    {
        var notifiedIds = new List<CommandId>();
        lock (_gate)
        {
            foreach (var watcher in _activeTargetWatchers)
                notifiedIds.Add(watcher.Id);

            DetachActiveTargetWatchersLocked();
        }

        if (_targetProvider is { } provider)
        {
            var activeScope = provider.ActiveScope;
            if (activeScope != CommandScope.Workbench && provider.TryGetActiveTarget(activeScope, out var target))
            {
                EnsureTargetSubscriptions(activeScope, target);
                lock (_gate)
                {
                    foreach (var watcher in _activeTargetWatchers)
                        notifiedIds.Add(watcher.Id);
                }
            }
        }

        foreach (var id in notifiedIds.Distinct())
            EmitCanExecuteChanged(id);
    }

    private void PruneGlobalCache()
    {
        var activeItems = _contributions.Current.CommandsById.Values.ToHashSet();
        var removed = new List<WatchedCommand>();
        lock (_gate)
        {
            foreach (var (key, watched) in _globalCache)
            {
                if (!activeItems.Contains(key))
                    removed.Add(watched);
            }

            foreach (var stale in _globalCache.Keys.Where(k => !activeItems.Contains(k)).ToArray())
                _globalCache.Remove(stale);
        }

        foreach (var watched in removed)
            watched.Detach();
    }

    private void DetachActiveTargetWatchersLocked()
    {
        foreach (var watcher in _activeTargetWatchers)
            watcher.Detach();

        _activeTargetWatchers.Clear();
        _watchedTargetInstance = null;
        _watchedTargetScope = CommandScope.Workbench;
    }

    private void EmitCanExecuteChanged(CommandId id)
    {
        if (Volatile.Read(ref _disposed) == 0)
            _canExecuteChanged.OnNext(id);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _targetSubscription?.Dispose();
        _contributionSubscription.Dispose();

        lock (_gate)
        {
            DetachActiveTargetWatchersLocked();
            foreach (var watched in _globalCache.Values)
                watched.Detach();
            _globalCache.Clear();
        }

        _canExecuteChanged.OnCompleted();
        _canExecuteChanged.Dispose();
    }

    private sealed record WatchedCommand(CommandId Id, ICommand Command, EventHandler Handler)
    {
        public void Detach() => Command.CanExecuteChanged -= Handler;
    }
}

public sealed class KeyBindingService : IDisposable
{
    public static readonly FrozenSet<KeyChord> DefaultReservedChords = FrozenSet.ToFrozenSet(
    [
        new KeyChord(InputModifiers.Control, InputKey.Tab),
        new KeyChord(InputModifiers.Control | InputModifiers.Shift, InputKey.Tab)
    ]);

    private readonly SettingsService _settings;
    private readonly ContributionRegistry _contributions;
    private readonly Setting<ImmutableDictionary<CommandId, KeySequence?>> _bindingsSetting;
    private readonly IReadOnlySet<KeyChord> _reservedChords;
    private readonly AsyncLock _mutationLock = new();
    private readonly SynchronizedReactiveProperty<KeyMap> _current;
    private readonly IDisposable _subscription;
    private readonly IDisposable _contributionSubscription;
    private long _version;
    private string? _overrideError;

    public KeyBindingService(
        SettingsService settings,
        ContributionRegistry contributions,
        Setting<ImmutableDictionary<CommandId, KeySequence?>>? bindingsSetting = null,
        IReadOnlySet<KeyChord>? reservedChords = null)
    {
        _settings = settings;
        _contributions = contributions;
        _bindingsSetting = bindingsSetting ?? KernelSettings.KeyboardBindings;
        _reservedChords = reservedChords ?? DefaultReservedChords;

        _ = BuildMap(0, ImmutableDictionary<CommandId, KeySequence?>.Empty);
        var initial = BuildSafe(Interlocked.Increment(ref _version), settings.Get(_bindingsSetting));
        _current = new SynchronizedReactiveProperty<KeyMap>(initial);
        _subscription = settings.Observe(_bindingsSetting).Skip(1).Subscribe(OnBindingsChanged);
        _contributionSubscription = contributions.Subscribe(
            _ => OnBindingsChanged(_settings.Get(_bindingsSetting)),
            emitCurrent: false);
    }

    public KeyMap Current => _current.CurrentValue;
    public ReadOnlyReactiveProperty<KeyMap> Map => _current;
    public FrozenDictionary<CommandId, KeySequence> Defaults => _contributions.Current.DefaultKeyBindings;
    public string? OverrideError => Volatile.Read(ref _overrideError);
    public bool HasOverrides => !_settings.Get(_bindingsSetting).IsEmpty;

    public IDisposable Subscribe(Action<KeyMap> onChanged, bool emitCurrent = false) =>
        (emitCurrent ? _current.AsObservable() : _current.Skip(1)).Subscribe(onChanged);

    public string? GetGestureText(CommandId id) =>
        Current.ByCommand.TryGetValue(id, out var sequence) ? sequence.Format() : null;

    public string? GetDefaultText(CommandId id) =>
        Defaults.TryGetValue(id, out var sequence) ? sequence.Format() : null;

    public void RequireCommand(CommandId id)
    {
        if (!_contributions.Current.CommandsById.ContainsKey(id))
            throw new ArgumentException($"'{id}' is not a registered command.", nameof(id));
    }

    public KeyMap BuildMap(long version, ImmutableDictionary<CommandId, KeySequence?> overrides)
    {
        var snapshot = _contributions.Current;
        var effective = new Dictionary<CommandId, KeySequence>(snapshot.DefaultKeyBindings);
        foreach (var (id, sequence) in overrides)
        {
            if (!snapshot.CommandsById.ContainsKey(id))
                continue;

            if (sequence is { } value)
            {
                if (!value.IsValid)
                    throw new InvalidDataException($"Invalid shortcut for '{id}'.");
                effective[id] = value;
            }
            else
            {
                effective.Remove(id);
            }
        }

        return KeyMap.Build(
            version,
            effective.ToImmutableDictionary(),
            _reservedChords,
            id => snapshot.CommandsById.TryGetValue(id, out var item)
                ? item.Descriptor.Scope
                : CommandScope.Workbench) switch
        {
            KeyMap map => map,
            KeyMapReservedChord reserved => throw new InvalidDataException(reserved.Message),
            KeyMapConflict conflict => throw new InvalidDataException(conflict.Message)
        };
    }

    public async Task ResetAllAsync(CancellationToken cancellationToken = default)
    {
        using (await _mutationLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!_settings.Get(_bindingsSetting).IsEmpty)
                await _settings.ResetAsync(_bindingsSetting, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SetOverrideAsync(CommandId id, KeySequence? sequence, CancellationToken cancellationToken = default)
    {
        RequireCommand(id);
        using (await _mutationLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var next = _settings.Get(_bindingsSetting).SetItem(id, sequence);
            BuildMap(0, next);
            await _settings.SetAsync(_bindingsSetting, next, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task ResetAsync(CommandId id, CancellationToken cancellationToken = default)
    {
        RequireCommand(id);
        using (await _mutationLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var current = _settings.Get(_bindingsSetting);
            var updated = current.Remove(id);
            if (ReferenceEquals(current, updated))
                return;

            if (updated.IsEmpty)
                await _settings.ResetAsync(_bindingsSetting, cancellationToken).ConfigureAwait(false);
            else
                await _settings.SetAsync(_bindingsSetting, updated, cancellationToken).ConfigureAwait(false);
        }
    }

    private void OnBindingsChanged(ImmutableDictionary<CommandId, KeySequence?> overrides) =>
        _current.Value = BuildSafe(Interlocked.Increment(ref _version), overrides);

    private KeyMap BuildSafe(long version, ImmutableDictionary<CommandId, KeySequence?> overrides)
    {
        try
        {
            var map = BuildMap(version, overrides);
            Volatile.Write(ref _overrideError, null);
            return map;
        }
        catch (InvalidDataException ex)
        {
            Volatile.Write(ref _overrideError, ex.Message);
            try
            {
                return BuildMap(version, ImmutableDictionary<CommandId, KeySequence?>.Empty);
            }
            catch (InvalidDataException fallbackEx)
            {
                Volatile.Write(ref _overrideError, fallbackEx.Message);
                return (KeyMap)KeyMap.Build(version, ImmutableDictionary<CommandId, KeySequence>.Empty, new HashSet<KeyChord>()).Value!;
            }
        }
    }

    public void Dispose()
    {
        _contributionSubscription.Dispose();
        _subscription.Dispose();
        _mutationLock.Dispose();
        _current.Dispose();
    }
}

public sealed class ShortcutRouter(CommandService commands)
{
    private static readonly TimeSpan ChordTimeout = TimeSpan.FromSeconds(2);
    private readonly Lock _gate = new();
    private PendingChord? _pending;

    public bool HasPendingChord
    {
        get
        {
            lock (_gate)
                return _pending is { } active && Stopwatch.GetElapsedTime(active.StartedAt) < ChordTimeout;
        }
    }

    public void Reset()
    {
        lock (_gate)
            _pending = null;
    }

    public (bool Handled, Task<CommandResult>? Execution) ProcessKeyDown(
        KeyMap map,
        KeyChord chord,
        CommandScope focusedScope = default)
    {
        if (!chord.IsValid)
            return (false, null);

        var leafScope = focusedScope.Value is null ? CommandScope.Workbench : focusedScope;
        var hasLeaf = leafScope != CommandScope.Workbench;

        PendingChord? pending;
        lock (_gate)
        {
            pending = _pending;
            _pending = null;
        }

        if (pending is { } active && active.IsValidFor(map))
        {
            var twoChordSequence = new KeySequence(active.First, chord);
            if (hasLeaf && TryStart(map.GetScope(leafScope), twoChordSequence) is { } leafTwoChord)
                return (true, leafTwoChord);

            if (TryStart(map.Workbench, twoChordSequence) is { } rootTwoChord)
                return (true, rootTwoChord);
        }

        var singleSequence = new KeySequence(chord);
        if (hasLeaf)
        {
            var leafMap = map.GetScope(leafScope);
            if (TryStart(leafMap, singleSequence) is { } leafSingle)
                return (true, leafSingle);

            if (HasExecutablePrefix(leafMap, chord))
            {
                SetPending(chord, map.Version);
                return (true, null);
            }
        }

        var rootMap = map.Workbench;
        if (TryStart(rootMap, singleSequence) is { } rootSingle)
            return (true, rootSingle);

        if (HasExecutablePrefix(rootMap, chord))
        {
            SetPending(chord, map.Version);
            return (true, null);
        }

        return (false, null);
    }

    private void SetPending(KeyChord chord, long mapVersion)
    {
        lock (_gate)
            _pending = new PendingChord(chord, mapVersion, Stopwatch.GetTimestamp());
    }

    private bool HasExecutablePrefix(ScopeKeyMap scopeMap, KeyChord chord) =>
        scopeMap.Prefixes.TryGetValue(chord, out var candidates) &&
        candidates.Any(commands.CanExecute);

    private Task<CommandResult>? TryStart(ScopeKeyMap scopeMap, KeySequence sequence) =>
        scopeMap.BySequence.TryGetValue(sequence, out var id) && commands.CanExecute(id)
            ? commands.ExecuteAsync(id)
            : null;

    private readonly record struct PendingChord(KeyChord First, long MapVersion, long StartedAt)
    {
        public bool IsValidFor(KeyMap currentMap) =>
            MapVersion == currentMap.Version && Stopwatch.GetElapsedTime(StartedAt) < ChordTimeout;
    }
}
