using System.Collections.Immutable;
using System.Text.Json;
using Generator.Equals;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Settings;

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

public sealed record SettingsStoreState(
    SettingsSnapshot Snapshot,
    string? CurrentText,
    string? DocumentLoadError,
    bool HasLoaded)
{
    public static SettingsStoreState Initial { get; } = new(
        SettingsSnapshot.Empty,
        CurrentText: null,
        DocumentLoadError: null,
        HasLoaded: false);
}
