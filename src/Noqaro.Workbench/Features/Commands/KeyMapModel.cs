using System.Collections.Frozen;
using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;

namespace Noqaro.Workbench.Commands;

public sealed record KeyMapReservedChord(string CommandIds)
{
    public string Message => $"Shortcut uses a reserved chord ({CommandIds}).";
}

public sealed record KeyMapConflict(CommandScope Scope, KeyChord Chord, string CommandIds)
{
    public string Message => $"Conflicting shortcut {Chord.Format()} on commands {CommandIds}.";
}

public union KeyMapBuildResult(KeyMap, KeyMapReservedChord, KeyMapConflict);

public sealed record ScopeKeyMap(
    FrozenDictionary<KeySequence, CommandId> BySequence,
    FrozenDictionary<KeyChord, ImmutableArray<CommandId>> Prefixes)
{
    public static ScopeKeyMap Empty { get; } = new(
        FrozenDictionary<KeySequence, CommandId>.Empty,
        FrozenDictionary<KeyChord, ImmutableArray<CommandId>>.Empty);
}

public sealed record KeyMap(
    long Version,
    ImmutableDictionary<CommandId, KeySequence> ByCommand,
    FrozenDictionary<CommandScope, ScopeKeyMap> Scopes)
{
    public ScopeKeyMap Workbench => GetScope(CommandScope.Workbench);
    public FrozenDictionary<KeySequence, CommandId> BySequence => Workbench.BySequence;
    public FrozenDictionary<KeyChord, ImmutableArray<CommandId>> Prefixes => Workbench.Prefixes;

    public ScopeKeyMap GetScope(CommandScope scope)
    {
        var normalized = scope.Value is null ? CommandScope.Workbench : scope;
        return Scopes.TryGetValue(normalized, out var found) ? found : ScopeKeyMap.Empty;
    }

    public static KeyMapBuildResult Build(
        long version,
        ImmutableDictionary<CommandId, KeySequence> commands,
        IReadOnlySet<KeyChord> reservedChords,
        Func<CommandId, CommandScope>? scopeResolver = null)
    {
        var scopesBuilder = new Dictionary<CommandScope, ScopeKeyMap>();

        foreach (var scopeGroup in commands.GroupBy(pair => NormalizeScope(scopeResolver?.Invoke(pair.Key) ?? default)))
        {
            var scope = scopeGroup.Key;
            foreach (var chordGroup in scopeGroup.GroupBy(pair => pair.Value.First))
            {
                var ids = string.Join(", ", chordGroup.Select(pair => pair.Key.Value).Order(StringComparer.Ordinal));
                if (reservedChords.Contains(chordGroup.Key) ||
                    chordGroup.Any(pair => pair.Value.Second is { } second && reservedChords.Contains(second)))
                {
                    return new KeyMapReservedChord(ids);
                }

                if (chordGroup.Count() > 1 &&
                    (chordGroup.Any(pair => !pair.Value.Second.HasValue) ||
                     chordGroup.GroupBy(pair => pair.Value.Second).Any(second => second.Count() > 1)))
                {
                    return new KeyMapConflict(scope, chordGroup.Key, ids);
                }
            }

            var bySequence = scopeGroup.ToFrozenDictionary(pair => pair.Value, pair => pair.Key);
            var prefixes = scopeGroup
                .Where(pair => pair.Value.Second.HasValue)
                .GroupBy(pair => pair.Value.First, pair => pair.Key)
                .ToFrozenDictionary(g => g.Key, g => g.ToImmutableArray());

            scopesBuilder[scope] = new ScopeKeyMap(bySequence, prefixes);
        }

        return new KeyMap(version, commands, scopesBuilder.ToFrozenDictionary());
    }

    private static CommandScope NormalizeScope(CommandScope scope) =>
        scope.Value is null ? CommandScope.Workbench : scope;
}
