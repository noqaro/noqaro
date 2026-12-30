using Noqaro.Extensibility;
using Noqaro.Workbench.Runtime;
using R3;

namespace Noqaro.Workbench.Extensibility;

public interface IExtensionLifecycleParticipant
{
    Task OnExtensionUninstalledAsync(ExtensionId extensionId, bool purgeData, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

public sealed class ExtensionStateStore : IDisposable
{
    private readonly StateStore<ExtensionSystemState> _store = new(ExtensionSystemState.Empty);

    public ExtensionSystemState Current => _store.Current;
    public ReadOnlyReactiveProperty<ExtensionSystemState> Property => _store.Property;
    public ReadOnlyReactiveProperty<ExtensionSystemState> State => _store.Property;

    public ExtensionRecord? TryGetRecord(ExtensionId id) =>
        Current.Records.GetValueOrDefault(id);

    internal ExtensionSystemState Update(Func<ExtensionSystemState, ExtensionSystemState> transform) =>
        _store.Update(transform);

    public ScopedLocalizationKey? TryGetDisplayNameKey(ExtensionId id)
    {
        if (id == HostContract.WorkbenchOwner)
            return new ScopedLocalizationKey(HostContract.WorkbenchOwner, L10n.ExtensionName);

        return Current.Records.TryGetValue(id, out var ext) && ext.DisplayName.IsInitialized
            ? ext.DisplayName
            : null;
    }

    public string ResolveDisplayName(ExtensionId id, ILocalization localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        return TryGetDisplayNameKey(id) is { } key
            ? localization[key]
            : (id.IsInitialized ? id.Value : string.Empty);
    }

    public (ExtensionId? ProviderId, bool IsInstalledDisabled) ResolveSchemeProvider(ResourceScheme scheme)
    {
        foreach (var ext in Current.OrderedRecords)
        {
            if (ext.FileSystemSchemes.Contains(scheme))
                return (ext.Id, !ext.IsRunning);
        }

        return (null, false);
    }

    public void Dispose() => _store.Dispose();
}
