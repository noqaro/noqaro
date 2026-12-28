using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Options;
using R3;

namespace Noqaro.Extensibility;

public interface IWritableOptions<TOptions> : IOptionsMonitor<TOptions>
    where TOptions : class, new()
{
    ReadOnlyReactiveProperty<TOptions> Current { get; }
    Task UpdateAsync(Action<TOptions> configure, CancellationToken cancellationToken = default);
    Task SetAsync(TOptions value, CancellationToken cancellationToken = default);
    Task ResetAsync(CancellationToken cancellationToken = default);
}

internal sealed class SettingsOptionsMonitor<TOptions>
    : IWritableOptions<TOptions>, IOptions<TOptions>, IDisposable
    where TOptions : class, new()
{
    private static readonly JsonSerializerOptions CloneJsonOptions = new(JsonSerializerDefaults.General)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ISettings _settings;
    private readonly Setting<TOptions> _setting;
    private readonly IEnumerable<IValidateOptions<TOptions>> _validators;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private readonly List<Action<TOptions, string?>> _listeners = [];
    private readonly IDisposable _subscription;
    private readonly ReactiveProperty<TOptions> _current;

    public SettingsOptionsMonitor(
        ISettings settings,
        Setting<TOptions> setting,
        IEnumerable<IValidateOptions<TOptions>>? validators = null)
    {
        _settings = settings;
        _setting = setting;
        _validators = validators ?? [];
        var prop = settings.Observe(setting);
        var initial = IsValid(prop.CurrentValue) ? prop.CurrentValue : new TOptions();
        _current = new ReactiveProperty<TOptions>(initial);
        _subscription = prop.Skip(1).Subscribe(OnValueChanged);
    }

    public ReadOnlyReactiveProperty<TOptions> Current => _current;
    public TOptions CurrentValue => _current.CurrentValue;
    public TOptions Value => CurrentValue;
    public TOptions Get(string? name) => CurrentValue;

    public IDisposable OnChange(Action<TOptions, string?> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_gate)
            _listeners.Add(listener);

        return Disposable.Create(() =>
        {
            lock (_gate)
                _listeners.Remove(listener);
        });
    }

    public async Task UpdateAsync(Action<TOptions> configure, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configure);
        await _updateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _settings.Get(_setting);
            var json = _setting.WriteJson(current, CloneJsonOptions);
            var copy = _setting.ReadJson(json, CloneJsonOptions) as TOptions
                ?? new TOptions();
            configure(copy);
            Validate(copy);
            await _settings.SetAsync(_setting, copy, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _updateLock.Release();
        }
    }

    public Task SetAsync(TOptions value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        cancellationToken.ThrowIfCancellationRequested();
        Validate(value);
        return _settings.SetAsync(_setting, value, cancellationToken);
    }

    public Task ResetAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _settings.ResetAsync(_setting, cancellationToken);
    }

    private bool IsValid(TOptions value)
    {
        foreach (var validator in _validators)
        {
            if (validator.Validate(Options.DefaultName, value) is { Failed: true })
                return false;
        }

        return true;
    }

    private void Validate(TOptions value)
    {
        List<string>? failures = null;
        foreach (var validator in _validators)
        {
            var result = validator.Validate(Options.DefaultName, value);
            if (result is { Failed: true })
            {
                failures ??= [];
                if (result.Failures is not null)
                    failures.AddRange(result.Failures);
                else if (!string.IsNullOrWhiteSpace(result.FailureMessage))
                    failures.Add(result.FailureMessage);
            }
        }

        if (failures is { Count: > 0 })
            throw new OptionsValidationException(Options.DefaultName, typeof(TOptions), failures);
    }

    private void OnValueChanged(TOptions next)
    {
        if (!IsValid(next))
            return;

        _current.Value = next;
        Action<TOptions, string?>[] snapshot;
        lock (_gate)
            snapshot = _listeners.Count > 0 ? [.. _listeners] : [];

        foreach (var listener in snapshot)
            listener(next, Options.DefaultName);
    }

    public void Dispose()
    {
        _subscription.Dispose();
        _current.Dispose();
        _updateLock.Dispose();
        lock (_gate)
            _listeners.Clear();
    }
}
