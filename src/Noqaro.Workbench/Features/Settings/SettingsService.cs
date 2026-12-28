using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Ports;
using Noqaro.Workbench.Runtime;
using Noqaro.Extensibility;
using Noqaro.Workbench.Configuration;
using R3;

namespace Noqaro.Workbench.Settings;

public static class SettingsJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.General)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
}

public sealed class SettingsService : ISettings, IExtensionLifecycleParticipant, IDisposable
{
    private readonly SettingsCatalog _catalog;
    private readonly FileConfigurationStorage _storage;
    private readonly ILogger<SettingsService> _logger;
    private readonly ISettingsWriteGuard? _writeGuard;
    private readonly Lock _stateLock = new();
    private readonly SerialQueue _writeQueue = new();
    private readonly Subject<SettingDefinition> _settingChanges = new();
    private readonly Subject<SettingsStoreState> _documentChanges = new();
    private readonly FifoPublisher<(SettingsStoreState Previous, SettingsStoreState Next, bool IsFailureOnly)> _publisher;
    private readonly AsyncDebouncer _reloadDebouncer;
    private readonly IDisposable _fileChangedSubscription;
    private readonly IDisposable _catalogSubscription;
    private SettingsStoreState _state = SettingsStoreState.Initial;
    private int _disposed;

    public SettingsService(
        SettingsCatalog catalog,
        FileConfigurationStorage storage,
        ILogger<SettingsService> logger,
        ISettingsWriteGuard? writeGuard = null,
        TimeProvider? timeProvider = null)
    {
        _catalog = catalog;
        _storage = storage;
        _logger = logger;
        _writeGuard = writeGuard;
        _observed = new ObservedSettingRegistry(this);
        _publisher = new FifoPublisher<(SettingsStoreState Previous, SettingsStoreState Next, bool IsFailureOnly)>(
            _stateLock,
            PublishEntry);
        _reloadDebouncer = new AsyncDebouncer(
            TimeSpan.FromMilliseconds(150),
            ct => ReloadAsync(ct),
            onError: ex => _logger.LogWarning(ex, "Settings reload failed."),
            timeProvider: timeProvider);

        _fileChangedSubscription = _storage.FileChanged.Subscribe(_ => OnFileChanged());
        _catalogSubscription = _catalog.Subscribe(OnCatalogChanged);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _storage.StartWatchingAsync(cancellationToken).ConfigureAwait(false);
        await ReloadAsync(cancellationToken).ConfigureAwait(false);
    }

    public SettingsStoreState CurrentState => Volatile.Read(ref _state);
    public string? LoadError => CurrentState.DocumentLoadError;
    public ResourceUri Resource => _storage.Resource;

    public T Get<T>(Setting<T> setting) where T : notnull => (T)Read(setting).Value;

    private SettingEntry Read(SettingDefinition definition)
    {
        _catalog.RequireRegistered(definition);
        return CurrentState.Snapshot.Entries.GetValueOrDefault(definition.Id)
            ?? new SettingEntry(definition.UntypedDefaultValue, Error: null);
    }

    private readonly ObservedSettingRegistry _observed;

    public ISettings CreateScoped(ExtensionId owner) => new ScopedSettings(this, owner);

    public ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(setting);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _observed.Observe(setting);
    }

    public Observable<SettingsStoreState> DocumentChanges => _documentChanges;

    public IDisposable SubscribeDocument(Action<SettingsStoreState> onChanged) =>
        _documentChanges.Subscribe(onChanged);

    public Task SetAsync<T>(Setting<T> setting, T value, CancellationToken cancellationToken = default) where T : notnull =>
        SetValueAsync(setting, value, cancellationToken);

    private Task SetValueAsync(SettingDefinition definition, object value, CancellationToken cancellationToken = default) =>
        MutateOverridesAsync(
            state =>
            {
                VerifyWrite(definition);
                var encoded = definition.WriteJson(value, SettingsJson.Options);
                var overrides = state.Snapshot.Overrides;
                return overrides.TryGetValue(definition.Id.Value, out var previous) && JsonElement.DeepEquals(previous, encoded)
                    ? null
                    : overrides.SetItem(definition.Id.Value, encoded);
            },
            maxAttempts: 1,
            cancellationToken,
            snapshot => ValidateDefinitionSnapshot(snapshot, definition));

    public Task ResetAsync<T>(Setting<T> setting, CancellationToken cancellationToken = default) where T : notnull =>
        ResetValueAsync(setting, cancellationToken);

    private Task ResetValueAsync(SettingDefinition definition, CancellationToken cancellationToken = default) =>
        MutateOverridesAsync(
            state =>
            {
                VerifyWrite(definition);
                var overrides = state.Snapshot.Overrides.Remove(definition.Id.Value);
                return ReferenceEquals(overrides, state.Snapshot.Overrides) ? null : overrides;
            },
            maxAttempts: 1,
            cancellationToken,
            snapshot => ValidateDefinitionSnapshot(snapshot, definition));

    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        bool shouldDrain = await _writeQueue.EnqueueAsync(ReadDiskAsync, cancellationToken).ConfigureAwait(false);
        if (shouldDrain)
            DrainPublications();
    }

    public Task OnExtensionDeactivatedAsync(
        ExtensionId extensionId,
        CancellationToken cancellationToken = default)
    {
        _observed.RemoveOwner(extensionId);
        return Task.CompletedTask;
    }

    public Task OnExtensionUninstalledAsync(
        ExtensionId extensionId,
        bool purgeData,
        CancellationToken cancellationToken = default) =>
        purgeData ? PurgeExtensionSettingsAsync(extensionId, cancellationToken) : Task.CompletedTask;

    public Task PurgeExtensionSettingsAsync(ExtensionId extensionId, CancellationToken cancellationToken = default)
    {
        var prefix = $"{extensionId.Value}/";
        return MutateOverridesAsync(
            state =>
            {
                if (state.DocumentLoadError is not null)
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
        Func<SettingsStoreState, ImmutableDictionary<string, JsonElement>?> buildNextOverrides,
        int maxAttempts,
        CancellationToken cancellationToken,
        Action<SettingsSnapshot>? validateSnapshot = null)
    {
        try
        {
            await _writeQueue.EnqueueAsync(async ct =>
            {
                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    SettingsStoreState baseline;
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
                        await CommitOverridesAsync(baseline, nextSnapshot, text, ct).ConfigureAwait(false);
                        return;
                    }
                    catch (IOException) when (attempt + 1 < maxAttempts)
                    {
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DrainPublications();
        }
    }

    private static void ValidateDefinitionSnapshot(SettingsSnapshot snapshot, SettingDefinition definition)
    {
        if (snapshot.Entries.GetValueOrDefault(definition.Id)?.Error is { } error)
            throw new InvalidDataException(error);
    }

    private void OnCatalogChanged()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        bool shouldDrain = false;
        lock (_stateLock)
        {
            if (!_state.HasLoaded || _state.DocumentLoadError is not null)
                return;

            var rebuilt = BuildSnapshot(_state.Snapshot.Overrides, _state.Snapshot);
            EnqueueStateChange(_state with { Snapshot = rebuilt });
            shouldDrain = true;
        }

        if (shouldDrain)
            DrainPublications();
    }

    private void VerifyWrite(SettingDefinition definition)
    {
        _catalog.RequireRegistered(definition);
        if (_writeGuard?.HasUnsavedSettingsDocument() == true)
            throw new InvalidDataException("Save or discard changes in the open settings document first.");
        if (_state.DocumentLoadError is not null)
            throw new InvalidDataException(_state.DocumentLoadError);
    }

    private async Task<bool> CommitOverridesAsync(
        SettingsStoreState baseline,
        SettingsSnapshot next,
        string text,
        CancellationToken cancellationToken)
    {
        try
        {
            await _storage.WriteAsync(text, baseline.CurrentText, cancellationToken).ConfigureAwait(false);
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
                DocumentLoadError = null,
                HasLoaded = true
            });
        }

        return true;
    }

    private async Task<bool> ReadDiskAsync(CancellationToken cancellationToken)
    {
        string? text;
        try
        {
            text = await _storage.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return RecordLoadFailure(error);
        }

        lock (_stateLock)
        {
            if (_state.HasLoaded && _state.DocumentLoadError is null && StringComparer.Ordinal.Equals(text, _state.CurrentText))
                return false;

            try
            {
                var next = Parse(text, _state.Snapshot);
                EnqueueStateChange(new SettingsStoreState(next, text, DocumentLoadError: null, HasLoaded: true));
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
            var failedState = _state with { DocumentLoadError = message, HasLoaded = true };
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
        foreach (var definition in _catalog.Definitions)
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

    private void EnqueueStateChange(SettingsStoreState nextState)
    {
        var previous = Interlocked.Exchange(ref _state, nextState);
        _publisher.EnqueueUnderLock((previous, nextState, IsFailureOnly: false));
    }

    private void DrainPublications() => _publisher.Drain();

    private void PublishEntry((SettingsStoreState Previous, SettingsStoreState Next, bool IsFailureOnly) entry)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        if (!entry.IsFailureOnly)
        {
            foreach (var definition in _catalog.Definitions)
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

    private void OnFileChanged()
    {
        if (Volatile.Read(ref _disposed) == 0)
            _reloadDebouncer.Trigger();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _catalogSubscription.Dispose();
        _fileChangedSubscription.Dispose();
        _reloadDebouncer.Dispose();
        _publisher.Dispose();
        _observed.Dispose();
        _settingChanges.OnCompleted();
        _settingChanges.Dispose();
        _documentChanges.OnCompleted();
        _documentChanges.Dispose();
        _writeQueue.Dispose();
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
                    if (id.Owner != owner)
                        continue;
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
