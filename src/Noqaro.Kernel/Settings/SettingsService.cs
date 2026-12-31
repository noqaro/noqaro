using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Generator.Equals;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using R3;
using Zio;

namespace Noqaro.Kernel.Settings;

public static class SettingsJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.General)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
}

public sealed record SettingEntry(object Value, string? Error);

[Equatable]
public sealed partial record SettingsSnapshot(
    [property: UnorderedEquality] ImmutableDictionary<string, JsonElement> Overrides,
    [property: UnorderedEquality] ImmutableDictionary<SettingId, SettingEntry> Entries)
{
    public static SettingsSnapshot Empty { get; } = new(
        ImmutableDictionary<string, JsonElement>.Empty,
        ImmutableDictionary<SettingId, SettingEntry>.Empty);
}

public sealed record SettingsState(
    SettingsSnapshot Snapshot,
    string? CurrentText,
    string? LoadError,
    bool HasLoaded)
{
    public static SettingsState Initial { get; } = new(
        SettingsSnapshot.Empty,
        CurrentText: null,
        LoadError: null,
        HasLoaded: false);
}

public sealed class SettingsFileStore : IDisposable
{
    private const string FileName = AppHomeLayout.SettingsFileName;
    private static readonly UPath SettingsPath = UPath.Root / FileName;

    private readonly IFileSystemAsync _directory;
    private readonly AsyncLock _lock = new();
    private readonly SignalStream<Unit> _fileChanged = new();
    private readonly bool _watch;
    private IFileSystemWatcherAsync? _watcher;
    private bool _watchStarted;
    private int _disposed;

    public SettingsFileStore(AppHome home, bool watch = true)
        : this(
            home.Config,
            home.GetZoneResourceUri(AppHomeLayout.ConfigZone, SettingsPath),
            watch)
    {
    }

    public SettingsFileStore(
        IFileSystemAsync directory,
        ResourceUri resource,
        bool watch = true)
    {
        ArgumentNullException.ThrowIfNull(directory);
        _directory = directory;
        Resource = resource;
        _watch = watch;
    }

    public ResourceUri Resource { get; }
    public Observable<Unit> FileChanged => _fileChanged.AsObservable();

    public async Task StartWatchingAsync(CancellationToken cancellationToken = default)
    {
        using (await _lock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            if (_watchStarted || !_watch)
                return;

            _watchStarted = true;
            try
            {
                if (!await _directory.CanWatchAsync(UPath.Root, cancellationToken).ConfigureAwait(false))
                    return;

                var watcher = await _directory.WatchAsync(UPath.Root, cancellationToken).ConfigureAwait(false);
                _watcher = watcher;
                watcher.IncludeSubdirectories = false;
                watcher.Filter = FileName;
                watcher.NotifyFilter = Zio.NotifyFilters.FileName | Zio.NotifyFilters.LastWrite | Zio.NotifyFilters.Size;
                watcher.Created += (_, _) => EmitChanged();
                watcher.Changed += (_, _) => EmitChanged();
                watcher.Deleted += (_, _) => EmitChanged();
                watcher.Renamed += (_, _) => EmitChanged();
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _watcher?.Dispose();
                _watcher = null;
            }
        }
    }

    public async Task<string?> ReadAsync(CancellationToken cancellationToken = default)
    {
        using (await _lock.AcquireAsync(cancellationToken).ConfigureAwait(false))
            return await AppHome.ReadTextIfExistsAsync(_directory, SettingsPath, cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteAsync(string text, string? expectedText, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        using (await _lock.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            var current = await AppHome.ReadTextIfExistsAsync(_directory, SettingsPath, cancellationToken).ConfigureAwait(false);
            if (!StringComparer.Ordinal.Equals(current, expectedText))
                throw new IOException("The settings file changed on disk. Reload it before saving.");

            await AppHome.WriteTextAtomicallyAsync(_directory, SettingsPath, text, cancellationToken).ConfigureAwait(false);
        }
    }

    private void EmitChanged() => _fileChanged.Emit(Unit.Default);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _watcher?.Dispose();
        _fileChanged.Dispose();
        _lock.Dispose();
    }
}

public sealed class SettingsService : ISettings, IDisposable
{
    private readonly SettingsFileStore _fileStore;
    private readonly ILogger<SettingsService> _logger;
    private readonly Func<bool>? _hasUnsavedSettingsDocument;
    private readonly Lock _stateLock = new();
    private readonly AsyncLock _writeLock = new();
    private readonly Dictionary<SettingId, SettingDefinition> _definitions = [];
    private FrozenDictionary<SettingId, SettingDefinition> _frozenDefinitions = FrozenDictionary<SettingId, SettingDefinition>.Empty;
    private readonly Subject<SettingDefinition> _settingChanges = new();
    private readonly Subject<SettingsState> _documentChanges = new();
    private readonly FifoPublisher<(SettingsState Previous, SettingsState Next, bool IsFailureOnly)> _publisher;
    private readonly AsyncDebouncer _reloadDebouncer;
    private readonly IDisposable _fileChangedSubscription;
    private readonly ObservedSettingRegistry _observed;
    private SettingsState _state = SettingsState.Initial;
    private int _disposed;

    public SettingsService(
        SettingsFileStore fileStore,
        ILogger<SettingsService> logger,
        IEnumerable<SettingDefinition>? initialDefinitions = null,
        Func<bool>? hasUnsavedSettingsDocument = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(logger);

        _fileStore = fileStore;
        _logger = logger;
        _hasUnsavedSettingsDocument = hasUnsavedSettingsDocument;

        if (initialDefinitions is not null)
        {
            foreach (var def in initialDefinitions)
                _definitions[def.Id] = def;
            _frozenDefinitions = _definitions.ToFrozenDictionary();
        }

        _observed = new ObservedSettingRegistry(this);
        _publisher = new FifoPublisher<(SettingsState Previous, SettingsState Next, bool IsFailureOnly)>(
            _stateLock,
            PublishEntry);
        _reloadDebouncer = new AsyncDebouncer(
            TimeSpan.FromMilliseconds(150),
            ct => ReloadAsync(ct),
            onError: ex => _logger.LogWarning(ex, "Settings reload failed."),
            timeProvider: timeProvider);

        _fileChangedSubscription = _fileStore.FileChanged.Subscribe(_ =>
        {
            if (Volatile.Read(ref _disposed) == 0)
                _reloadDebouncer.Trigger();
        });
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _fileStore.StartWatchingAsync(cancellationToken).ConfigureAwait(false);
        await ReloadAsync(cancellationToken).ConfigureAwait(false);
    }

    public SettingsState CurrentState => Volatile.Read(ref _state);
    public string? LoadError => CurrentState.LoadError;
    public ResourceUri Resource => _fileStore.Resource;
    public Observable<SettingsState> DocumentChanges => _documentChanges;

    public ImmutableArray<SettingDefinition> Definitions => [.. _frozenDefinitions.Values];

    public void RegisterDefinitions(IEnumerable<SettingDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var shouldDrain = false;
        lock (_stateLock)
        {
            var added = false;
            foreach (var def in definitions)
            {
                if (!_definitions.TryGetValue(def.Id, out var existing) || !ReferenceEquals(existing, def))
                {
                    _definitions[def.Id] = def;
                    added = true;
                }
            }

            if (!added)
                return;

            _frozenDefinitions = _definitions.ToFrozenDictionary();
            if (_state.HasLoaded && _state.LoadError is null)
            {
                var rebuilt = BuildSnapshot(_state.Snapshot.Overrides, _state.Snapshot);
                EnqueueStateChange(_state with { Snapshot = rebuilt });
                shouldDrain = true;
            }
        }

        if (shouldDrain)
            _publisher.Drain();
    }

    public void UnregisterOwner(ExtensionId owner)
    {
        _observed.RemoveOwner(owner);
        var shouldDrain = false;
        lock (_stateLock)
        {
            var keysToRemove = _definitions.Keys.Where(id => id.Owner == owner).ToArray();
            if (keysToRemove.Length == 0)
                return;

            foreach (var key in keysToRemove)
                _definitions.Remove(key);

            _frozenDefinitions = _definitions.ToFrozenDictionary();
            if (_state.HasLoaded && _state.LoadError is null)
            {
                var rebuilt = BuildSnapshot(_state.Snapshot.Overrides, _state.Snapshot);
                EnqueueStateChange(_state with { Snapshot = rebuilt });
                shouldDrain = true;
            }
        }

        if (shouldDrain)
            _publisher.Drain();
    }

    public void RequireRegistered(SettingDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!_frozenDefinitions.TryGetValue(definition.Id, out var registered) ||
            !ReferenceEquals(registered, definition))
        {
            throw new ArgumentException($"Setting '{definition.Id}' does not identify a registered definition.", nameof(definition));
        }
    }

    public T Get<T>(Setting<T> setting) where T : notnull => (T)Read(setting).Value;

    private SettingEntry Read(SettingDefinition definition)
    {
        RequireRegistered(definition);
        return CurrentState.Snapshot.Entries.GetValueOrDefault(definition.Id)
            ?? new SettingEntry(definition.UntypedDefaultValue, Error: null);
    }

    public ISettings CreateScoped(ExtensionId owner) => new ScopedSettings(this, owner);

    public ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(setting);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _observed.Observe(setting);
    }

    public Task SetAsync<T>(Setting<T> setting, T value, CancellationToken cancellationToken = default) where T : notnull =>
        MutateOverridesAsync(
            state =>
            {
                VerifyWrite(setting);
                var encoded = setting.WriteJson(value, SettingsJson.Options);
                var overrides = state.Snapshot.Overrides;
                return overrides.TryGetValue(setting.Id.Value, out var previous) && JsonElement.DeepEquals(previous, encoded)
                    ? null
                    : overrides.SetItem(setting.Id.Value, encoded);
            },
            maxAttempts: 1,
            cancellationToken,
            snapshot => ValidateDefinitionSnapshot(snapshot, setting));

    public Task ResetAsync<T>(Setting<T> setting, CancellationToken cancellationToken = default) where T : notnull =>
        MutateOverridesAsync(
            state =>
            {
                VerifyWrite(setting);
                var overrides = state.Snapshot.Overrides.Remove(setting.Id.Value);
                return ReferenceEquals(overrides, state.Snapshot.Overrides) ? null : overrides;
            },
            maxAttempts: 1,
            cancellationToken,
            snapshot => ValidateDefinitionSnapshot(snapshot, setting));

    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        bool shouldDrain;
        using (await _writeLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
            shouldDrain = await ReadDiskAsync(cancellationToken).ConfigureAwait(false);

        if (shouldDrain)
            _publisher.Drain();
    }

    public Task PurgeExtensionAsync(ExtensionId extensionId, CancellationToken cancellationToken = default)
    {
        var prefix = $"{extensionId.Value}/";
        return MutateOverridesAsync(
            state =>
            {
                if (state.LoadError is not null)
                    return null;

                var overrides = state.Snapshot.Overrides;
                var keysToRemove = overrides.Keys
                    .Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                    .ToArray();
                return keysToRemove.Length == 0 ? null : overrides.RemoveRange(keysToRemove);
            },
            maxAttempts: 2,
            cancellationToken);
    }

    private async Task MutateOverridesAsync(
        Func<SettingsState, ImmutableDictionary<string, JsonElement>?> buildNextOverrides,
        int maxAttempts,
        CancellationToken cancellationToken,
        Action<SettingsSnapshot>? validateSnapshot = null)
    {
        try
        {
            using (await _writeLock.AcquireAsync(cancellationToken).ConfigureAwait(false))
            {
                for (var attempt = 0; attempt < maxAttempts; attempt++)
                {
                    SettingsState baseline;
                    SettingsSnapshot nextSnapshot;
                    string text;
                    lock (_stateLock)
                    {
                        if (buildNextOverrides(_state) is not { } nextOverrides)
                            return;

                        baseline = _state;
                        nextSnapshot = BuildSnapshot(nextOverrides, baseline.Snapshot);
                        validateSnapshot?.Invoke(nextSnapshot);
                        var ordered = new SortedDictionary<string, JsonElement>(nextOverrides, StringComparer.Ordinal);
                        text = JsonSerializer.Serialize(ordered, SettingsJson.Options) + Environment.NewLine;
                    }

                    try
                    {
                        await CommitOverridesAsync(baseline, nextSnapshot, text, cancellationToken).ConfigureAwait(false);
                        return;
                    }
                    catch (IOException) when (attempt + 1 < maxAttempts)
                    {
                    }
                }
            }
        }
        finally
        {
            _publisher.Drain();
        }
    }

    private static void ValidateDefinitionSnapshot(SettingsSnapshot snapshot, SettingDefinition definition)
    {
        if (snapshot.Entries.GetValueOrDefault(definition.Id)?.Error is { } error)
            throw new InvalidDataException(error);
    }

    private void VerifyWrite(SettingDefinition definition)
    {
        RequireRegistered(definition);
        if (_hasUnsavedSettingsDocument?.Invoke() == true)
            throw new InvalidDataException("Save or discard changes in the open settings document first.");
        if (_state.LoadError is not null)
            throw new InvalidDataException(_state.LoadError);
    }

    private async Task CommitOverridesAsync(
        SettingsState baseline,
        SettingsSnapshot next,
        string text,
        CancellationToken cancellationToken)
    {
        try
        {
            await _fileStore.WriteAsync(text, baseline.CurrentText, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            await ReadDiskAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }

        lock (_stateLock)
        {
            EnqueueStateChange(_state with
            {
                Snapshot = next,
                CurrentText = text,
                LoadError = null,
                HasLoaded = true
            });
        }
    }

    private async Task<bool> ReadDiskAsync(CancellationToken cancellationToken)
    {
        string? text;
        try
        {
            text = await _fileStore.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return RecordLoadFailure(error);
        }

        lock (_stateLock)
        {
            if (_state.HasLoaded && _state.LoadError is null && StringComparer.Ordinal.Equals(text, _state.CurrentText))
                return false;

            try
            {
                var next = Parse(text, _state.Snapshot);
                EnqueueStateChange(new SettingsState(next, text, LoadError: null, HasLoaded: true));
                return true;
            }
            catch (Exception error) when (error is InvalidDataException or JsonException)
            {
                return RecordLoadFailure(error);
            }
        }
    }

    private bool RecordLoadFailure(Exception error)
    {
        var message = error is JsonException json
            ? $"Invalid settings JSON at line {(json.LineNumber ?? 0) + 1}, byte {(json.BytePositionInLine ?? 0) + 1}. {json.Message}"
            : $"Could not read settings. {error.Message}";

        _logger.LogWarning(error, "Could not load user settings.");
        lock (_stateLock)
        {
            var failedState = _state with { LoadError = message, HasLoaded = true };
            Volatile.Write(ref _state, failedState);
            _publisher.EnqueueUnderLock((failedState, failedState, IsFailureOnly: true));
        }

        return true;
    }

    private SettingsSnapshot Parse(string? text, SettingsSnapshot previous)
    {
        if (text is null)
            return BuildSnapshot(ImmutableDictionary<string, JsonElement>.Empty, previous);

        using var document = JsonDocument.Parse(text);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Settings JSON must be an object.");

        var overrides = ImmutableDictionary.CreateBuilder<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!overrides.TryAdd(property.Name, property.Value.Clone()))
                throw new InvalidDataException($"Setting '{property.Name}' occurs more than once.");
        }

        return BuildSnapshot(overrides.ToImmutable(), previous);
    }

    private SettingsSnapshot BuildSnapshot(ImmutableDictionary<string, JsonElement> overrides, SettingsSnapshot previous)
    {
        var entries = ImmutableDictionary.CreateBuilder<SettingId, SettingEntry>();
        foreach (var definition in _frozenDefinitions.Values)
        {
            if (!overrides.TryGetValue(definition.Id.Value, out var raw))
                continue;

            var prior = previous.Entries.GetValueOrDefault(definition.Id);
            if (prior is not null &&
                prior.Value.GetType() == definition.UntypedDefaultValue.GetType() &&
                previous.Overrides.TryGetValue(definition.Id.Value, out var old) &&
                JsonElement.DeepEquals(old, raw))
            {
                entries.Add(definition.Id, prior);
                continue;
            }

            string error;
            try
            {
                entries.Add(definition.Id, new SettingEntry(definition.ReadJson(raw, SettingsJson.Options)!, Error: null));
                continue;
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException or FormatException or InvalidOperationException or ArgumentException)
            {
                error = exception.Message;
            }

            entries.Add(definition.Id, new SettingEntry(prior?.Value ?? definition.UntypedDefaultValue, error));
        }

        return new SettingsSnapshot(overrides, entries.ToImmutable());
    }

    private void EnqueueStateChange(SettingsState nextState)
    {
        var previous = Interlocked.Exchange(ref _state, nextState);
        _publisher.EnqueueUnderLock((previous, nextState, IsFailureOnly: false));
    }

    private void PublishEntry((SettingsState Previous, SettingsState Next, bool IsFailureOnly) entry)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        if (!entry.IsFailureOnly)
        {
            foreach (var definition in _frozenDefinitions.Values)
            {
                if (entry.Previous.Snapshot.Entries.GetValueOrDefault(definition.Id) ==
                    entry.Next.Snapshot.Entries.GetValueOrDefault(definition.Id))
                {
                    continue;
                }

                _settingChanges.OnNext(definition);
            }
        }

        _documentChanges.OnNext(entry.Next);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _fileChangedSubscription.Dispose();
        _reloadDebouncer.Dispose();
        _publisher.Dispose();
        _observed.Dispose();
        _settingChanges.OnCompleted();
        _settingChanges.Dispose();
        _documentChanges.OnCompleted();
        _documentChanges.Dispose();
        _writeLock.Dispose();
    }

    private sealed class ObservedSettingRegistry(SettingsService service) : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<SettingId, (object Property, IDisposable Subscription, IDisposable PropertyDisposable)> _entries = [];
        private int _disposed;

        public ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                if (_entries.TryGetValue(setting.Id, out var existing) &&
                    existing.Property is ReadOnlyReactiveProperty<T> typed)
                {
                    return typed;
                }

                var property = new SynchronizedReactiveProperty<T>(service.Get(setting));
                var sub = service._settingChanges.Subscribe(definition =>
                {
                    if (definition.Id != setting.Id || Volatile.Read(ref _disposed) != 0)
                        return;

                    var next = service.Get(setting);
                    if (!EqualityComparer<T>.Default.Equals(property.CurrentValue, next))
                        property.Value = next;
                });

                _entries[setting.Id] = (property, sub, property);
                return property;
            }
        }

        public void RemoveOwner(ExtensionId owner)
        {
            List<(IDisposable Sub, IDisposable Prop)>? toDispose = null;
            lock (_gate)
            {
                foreach (var (id, entry) in _entries)
                {
                    if (id.Owner == owner)
                        (toDispose ??= []).Add((entry.Subscription, entry.PropertyDisposable));
                }

                if (toDispose is not null)
                {
                    foreach (var id in _entries.Keys.Where(k => k.Owner == owner).ToArray())
                        _entries.Remove(id);
                }
            }

            if (toDispose is not null)
            {
                foreach (var (sub, prop) in toDispose)
                {
                    sub.Dispose();
                    prop.Dispose();
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            List<(IDisposable Sub, IDisposable Prop)> items;
            lock (_gate)
            {
                items = _entries.Values.Select(static x => (x.Subscription, x.PropertyDisposable)).ToList();
                _entries.Clear();
            }

            foreach (var (sub, prop) in items)
            {
                sub.Dispose();
                prop.Dispose();
            }
        }
    }

    private sealed class ScopedSettings(SettingsService inner, ExtensionId owner) : ISettings, IDisposable
    {
        private readonly ObservedSettingRegistry _observed = new(inner);
        private int _disposed;

        public T Get<T>(Setting<T> setting) where T : notnull
        {
            RequireOwned(setting);
            return inner.Get(setting);
        }

        public Task SetAsync<T>(Setting<T> setting, T value, CancellationToken cancellationToken = default) where T : notnull
        {
            RequireOwned(setting);
            return inner.SetAsync(setting, value, cancellationToken);
        }

        public Task ResetAsync<T>(Setting<T> setting, CancellationToken cancellationToken = default) where T : notnull
        {
            RequireOwned(setting);
            return inner.ResetAsync(setting, cancellationToken);
        }

        public ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull
        {
            RequireOwned(setting);
            return _observed.Observe(setting);
        }

        private void RequireOwned(SettingDefinition setting)
        {
            ArgumentNullException.ThrowIfNull(setting);
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (setting.Id.Owner != owner)
            {
                throw new UnauthorizedAccessException(
                    $"Extension '{owner.Value}' cannot access setting '{setting.Id.Value}' owned by '{setting.Id.Owner.Value}'.");
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _observed.Dispose();
        }
    }
}
