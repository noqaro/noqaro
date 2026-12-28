using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.Runtime;
using R3;

namespace Noqaro.Workbench.Features.Logging;

public static class LoggingSettings
{
    private static ExtensionId Owner => HostContract.WorkbenchOwner;

    public static readonly Setting<LogLevel> MinimumLevel = new(
        Owner,
        "logging.minimum-level",
        LogLevel.Information);

    public static readonly Setting<int> MaxFileSizeMb = new(
        Owner,
        "logging.max-file-size-mb",
        10);

    public static readonly Setting<int> MaxRetainedFiles = new(
        Owner,
        "logging.max-retained-files",
        10);

    public static readonly Setting<bool> EnableRedaction = new(
        Owner,
        "logging.enable-redaction",
        true);
}

public static class NoqaroDataTaxonomy
{
    public const string TaxonomyName = "NoqaroDataTaxonomy";

    public static DataClassification Sensitive { get; } = new(TaxonomyName, nameof(Sensitive));
    public static DataClassification Private { get; } = new(TaxonomyName, nameof(Private));
}

[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Field)]
public sealed class SensitiveDataAttribute() : DataClassificationAttribute(NoqaroDataTaxonomy.Sensitive);

[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Field)]
public sealed class PrivateDataAttribute() : DataClassificationAttribute(NoqaroDataTaxonomy.Private);

public sealed class ReplacingRedactor(string replacement = "[REDACTED]") : Redactor
{
    private readonly string _replacement = replacement;

    public override int GetRedactedLength(ReadOnlySpan<char> input) =>
        input.IsEmpty ? 0 : _replacement.Length;

    public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
    {
        if (source.IsEmpty)
            return 0;

        _replacement.AsSpan().CopyTo(destination);
        return _replacement.Length;
    }
}

/// <summary>Host-wide <see cref="IRedactorProvider"/> shared with extensions; switches between active redaction and <see cref="NullRedactor.Instance"/> at runtime.</summary>
public sealed class WorkbenchRedactorProvider : IRedactorProvider
{
    private readonly Redactor _activeRedactor;
    private volatile bool _enabled = true;

    public WorkbenchRedactorProvider(Redactor? activeRedactor = null)
    {
        _activeRedactor = activeRedactor ?? new ReplacingRedactor();
    }

    public bool IsEnabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public Redactor GetRedactor(DataClassificationSet classifications) =>
        _enabled ? _activeRedactor : NullRedactor.Instance;
}

internal sealed class LoggingSettingsBridge : IDisposable
{
    private readonly CompositeDisposable _subscriptions = new();

    public LoggingSettingsBridge(
        WorkbenchLogService logService,
        WorkbenchRedactorProvider redactorProvider,
        ISettings settings)
    {
        void ApplyAll()
        {
            logService.Configure(
                settings.Get(LoggingSettings.MinimumLevel),
                settings.Get(LoggingSettings.MaxFileSizeMb),
                settings.Get(LoggingSettings.MaxRetainedFiles));
            redactorProvider.IsEnabled = settings.Get(LoggingSettings.EnableRedaction);
        }

        ApplyAll();

        _subscriptions.Add(settings.Observe(LoggingSettings.MinimumLevel).Skip(1).Subscribe(_ => ApplyAll()));
        _subscriptions.Add(settings.Observe(LoggingSettings.MaxFileSizeMb).Skip(1).Subscribe(_ => ApplyAll()));
        _subscriptions.Add(settings.Observe(LoggingSettings.MaxRetainedFiles).Skip(1).Subscribe(_ => ApplyAll()));
        _subscriptions.Add(settings.Observe(LoggingSettings.EnableRedaction).Skip(1).Subscribe(enabled => redactorProvider.IsEnabled = enabled));
    }

    public void Dispose() => _subscriptions.Dispose();
}
