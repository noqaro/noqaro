using System.Collections.Immutable;
using Noqaro.Workbench.Extensibility;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Settings;

public sealed class SettingsCatalog(ContributionRegistry contributions)
{
    private readonly ContributionRegistry _contributions = contributions;

    public ImmutableArray<SettingDefinition> Definitions => _contributions.Current.SettingDefinitions;
    public ImmutableArray<SettingsPageEntry> Pages => _contributions.Current.SettingsPages;

    public IDisposable Subscribe(Action onChanged)
    {
        ArgumentNullException.ThrowIfNull(onChanged);
        return _contributions.Subscribe(_ => onChanged(), emitCurrent: false);
    }

    public void RequireRegistered(SettingDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!_contributions.Current.TryGetSetting(definition.Id, out var registered) ||
            !ReferenceEquals(registered.Definition, definition))
        {
            throw new ArgumentException($"Setting '{definition.Id}' does not identify a registered definition.", nameof(definition));
        }
    }
}
