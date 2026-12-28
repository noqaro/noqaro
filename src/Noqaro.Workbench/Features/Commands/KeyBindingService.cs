using System.Collections.Immutable;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Noqaro.Extensibility;
using R3;

namespace Noqaro.Workbench.Commands;

public sealed class KeyBindingService : IDisposable
{
    private readonly SettingsService _settings;
    private readonly KeyBindingCatalog _catalog;
    private readonly Setting<ImmutableDictionary<CommandId, KeySequence?>> _bindingsSetting;
    private readonly SerialQueue _mutationQueue = new();
    private readonly SynchronizedReactiveProperty<KeyMap> _current;
    private readonly IDisposable _subscription;
    private readonly IDisposable _catalogSubscription;
    private long _version;
    private string? _overrideError;

    public KeyBindingService(
        SettingsService settings,
        KeyBindingCatalog catalog,
        Setting<ImmutableDictionary<CommandId, KeySequence?>> bindingsSetting)
    {
        _settings = settings;
        _catalog = catalog;
        _bindingsSetting = bindingsSetting;
        var initial = BuildSafe(Interlocked.Increment(ref _version), settings.Get(bindingsSetting));
        _current = new SynchronizedReactiveProperty<KeyMap>(initial);
        _subscription = settings.Observe(bindingsSetting).Skip(1).Subscribe(OnBindingsChanged);
        _catalogSubscription = catalog.Contributions.Subscribe(
            _ => OnBindingsChanged(_settings.Get(_bindingsSetting)),
            emitCurrent: false);
    }

    public KeyMap Current => _current.CurrentValue;
    public ReadOnlyReactiveProperty<KeyMap> Map => _current;
    public string? OverrideError => Volatile.Read(ref _overrideError);

    public IDisposable Subscribe(Action<KeyMap> onChanged, bool emitCurrent = false) =>
        (emitCurrent ? _current.AsObservable() : _current.Skip(1)).Subscribe(onChanged);

    public string? GetGestureText(CommandId id) =>
        Current.ByCommand.TryGetValue(id, out var sequence) ? sequence.Format() : null;

    public string? GetDefaultText(CommandId id) =>
        _catalog.Defaults.TryGetValue(id, out var sequence) ? sequence.Format() : null;

    public bool HasOverrides => !_settings.Get(_bindingsSetting).IsEmpty;

    public Task ResetAllAsync(CancellationToken cancellationToken = default) =>
        _mutationQueue.EnqueueAsync(async ct =>
        {
            if (!_settings.Get(_bindingsSetting).IsEmpty)
                await _settings.ResetAsync(_bindingsSetting, ct).ConfigureAwait(false);
        }, cancellationToken);

    public Task SetOverrideAsync(CommandId id, KeySequence? sequence, CancellationToken cancellationToken = default)
    {
        _catalog.RequireCommand(id);
        return (_mutationQueue.EnqueueAsync(async ct =>
        {
            var next = _settings.Get(_bindingsSetting).SetItem(id, sequence);
            _catalog.Build(0, next);
            await _settings.SetAsync(_bindingsSetting, next, ct).ConfigureAwait(false);
        }, cancellationToken));
    }

    public Task ResetAsync(CommandId id, CancellationToken cancellationToken = default)
    {
        _catalog.RequireCommand(id);
        return (_mutationQueue.EnqueueAsync(async ct =>
        {
            var current = _settings.Get(_bindingsSetting);
            var updated = current.Remove(id);
            if (ReferenceEquals(current, updated))
                return;

            if (updated.IsEmpty)
                await _settings.ResetAsync(_bindingsSetting, ct).ConfigureAwait(false);
            else
                await _settings.SetAsync(_bindingsSetting, updated, ct).ConfigureAwait(false);
        }, cancellationToken));
    }

    private void OnBindingsChanged(ImmutableDictionary<CommandId, KeySequence?> overrides) =>
        _current.Value = BuildSafe(Interlocked.Increment(ref _version), overrides);

    private KeyMap BuildSafe(long version, ImmutableDictionary<CommandId, KeySequence?> overrides)
    {
        try
        {
            var map = _catalog.Build(version, overrides);
            Volatile.Write(ref _overrideError, null);
            return map;
        }
        catch (InvalidDataException ex)
        {
            Volatile.Write(ref _overrideError, ex.Message);
            try
            {
                return _catalog.Build(version, ImmutableDictionary<CommandId, KeySequence?>.Empty);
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
        _catalogSubscription.Dispose();
        _subscription.Dispose();
        _mutationQueue.Dispose();
        _current.Dispose();
    }
}
