using System.Collections.Immutable;
using Generator.Equals;
using Noqaro.Workbench.Shell.Chrome;
using ZLinq;

namespace Noqaro.Workbench.Features.CommandPalette;

[Equatable]
public sealed partial record CommandPaletteState(
    bool IsOpen,
    CommandPaletteScope Scope,
    CommandPaletteScope? PrefixLock,
    string Query,
    bool ShowDisabledCommands,
    [property: OrderedEquality] ImmutableArray<string> RecentQueries,
    [property: OrderedEquality] ImmutableArray<string> PinnedKeys)
{
    public const int MaxHistoryCount = 10;
    public const int MaxPinnedCount = 24;

    public static CommandPaletteState Initial { get; } = new(
        IsOpen: false,
        Scope: CommandPaletteScope.All,
        PrefixLock: null,
        Query: string.Empty,
        ShowDisabledCommands: false,
        RecentQueries: [],
        PinnedKeys: []);

    public CommandPaletteScope EffectiveScope => PrefixLock ?? Scope;
    public bool HasPrefixLock => PrefixLock.HasValue;
    public bool CanToggleDisabled => EffectiveScope is CommandPaletteScope.All or CommandPaletteScope.Commands;
    public bool HasActiveFilters => !string.IsNullOrWhiteSpace(Query) || PrefixLock.HasValue || ShowDisabledCommands;

    public string FormatHistoryEntry()
    {
        var trimmed = Query.Trim();
        if (trimmed.Length == 0)
            return string.Empty;

        return PrefixSymbol(PrefixLock) is { Length: > 0 } sym
            ? $"{sym} {trimmed}"
            : trimmed;
    }

    public static string PrefixSymbol(CommandPaletteScope? lockScope) => lockScope switch
    {
        CommandPaletteScope.Commands => ">",
        CommandPaletteScope.Files => "@",
        CommandPaletteScope.Tools => ":",
        _ => string.Empty
    };

    public static (CommandPaletteScope? PrefixLock, string Query) ParsePrefixedText(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return (null, string.Empty);

        return raw[0] switch
        {
            '>' => (CommandPaletteScope.Commands, raw[1..].TrimStart()),
            '@' => (CommandPaletteScope.Files, raw[1..].TrimStart()),
            ':' => (CommandPaletteScope.Tools, raw[1..].TrimStart()),
            _ => (null, raw)
        };
    }
}

public closed record CommandPaletteIntent
{
    public sealed record Open(CommandPaletteScope Scope) : CommandPaletteIntent;
    public sealed record Close : CommandPaletteIntent;
    public sealed record UpdateInput(string RawText) : CommandPaletteIntent;
    public sealed record ClearPrefixLock : CommandPaletteIntent;
    public sealed record SelectScope(CommandPaletteScope Scope) : CommandPaletteIntent;
    public sealed record CycleScope(int Direction) : CommandPaletteIntent;
    public sealed record SetShowDisabled(bool Show) : CommandPaletteIntent;
    public sealed record ResetFilters : CommandPaletteIntent;
    public sealed record ApplyHistory(string RawEntry) : CommandPaletteIntent;
    public sealed record ClearHistory : CommandPaletteIntent;
    public sealed record CommitExecution : CommandPaletteIntent;
    public sealed record TogglePin(string EntryKey) : CommandPaletteIntent;
    public sealed record SyncPersisted(
        ImmutableArray<string> RecentQueries,
        ImmutableArray<string> PinnedKeys) : CommandPaletteIntent;
}

public closed partial record CommandPaletteEffect
{
    [Equatable]
    public sealed partial record PersistHistory(
        [property: OrderedEquality] ImmutableArray<string> RecentQueries) : CommandPaletteEffect;

    [Equatable]
    public sealed partial record PersistPinned(
        [property: OrderedEquality] ImmutableArray<string> PinnedKeys) : CommandPaletteEffect;
}

public static class CommandPaletteReducer
{
    private static readonly CommandPaletteScope[] ScopeOrder =
    [
        CommandPaletteScope.All,
        CommandPaletteScope.Commands,
        CommandPaletteScope.Files,
        CommandPaletteScope.Tools
    ];

    public static (CommandPaletteState State, CommandPaletteEffect? Effect) Reduce(
        CommandPaletteState state,
        CommandPaletteIntent intent) => intent switch
    {
        CommandPaletteIntent.Open open => (
            state with
            {
                IsOpen = true,
                Scope = open.Scope,
                PrefixLock = null,
                Query = string.Empty
            },
            null),

        CommandPaletteIntent.Close => (
            state with
            {
                IsOpen = false,
                PrefixLock = null,
                Query = string.Empty
            },
            null),

        CommandPaletteIntent.UpdateInput input => UpdateInput(state, input.RawText),

        CommandPaletteIntent.ClearPrefixLock => (
            state with { PrefixLock = null },
            null),

        CommandPaletteIntent.SelectScope select => (
            state with { Scope = select.Scope, PrefixLock = null },
            null),

        CommandPaletteIntent.CycleScope cycle => CycleScope(state, cycle.Direction),

        CommandPaletteIntent.SetShowDisabled toggle => (
            state with { ShowDisabledCommands = toggle.Show },
            null),

        CommandPaletteIntent.ResetFilters => (
            state with
            {
                Query = string.Empty,
                PrefixLock = null,
                ShowDisabledCommands = false
            },
            null),

        CommandPaletteIntent.ApplyHistory apply => ApplyHistory(state, apply.RawEntry),

        CommandPaletteIntent.ClearHistory => state.RecentQueries.IsEmpty
            ? (state, null)
            : (state with { RecentQueries = [] }, new CommandPaletteEffect.PersistHistory([])),

        CommandPaletteIntent.CommitExecution => CommitExecution(state),

        CommandPaletteIntent.TogglePin toggle => TogglePin(state, toggle.EntryKey),

        CommandPaletteIntent.SyncPersisted sync => (
            state with
            {
                RecentQueries = NormalizeList(sync.RecentQueries, CommandPaletteState.MaxHistoryCount, StringComparer.OrdinalIgnoreCase),
                PinnedKeys = NormalizeList(sync.PinnedKeys, CommandPaletteState.MaxPinnedCount, StringComparer.Ordinal)
            },
            null)
    };

    private static (CommandPaletteState State, CommandPaletteEffect? Effect) UpdateInput(
        CommandPaletteState state,
        string rawText)
    {
        var text = rawText;
        if (state.PrefixLock is null)
        {
            var (prefixLock, stripped) = CommandPaletteState.ParsePrefixedText(text);
            if (prefixLock is not null)
                return (state with { PrefixLock = prefixLock, Query = stripped }, null);
        }

        return (state with { Query = text }, null);
    }

    private static (CommandPaletteState State, CommandPaletteEffect? Effect) CycleScope(
        CommandPaletteState state,
        int direction)
    {
        var currentIndex = Array.IndexOf(ScopeOrder, state.EffectiveScope);
        if (currentIndex < 0)
            currentIndex = 0;

        var step = direction >= 0 ? 1 : -1;
        var nextIndex = ((currentIndex + step) % ScopeOrder.Length + ScopeOrder.Length) % ScopeOrder.Length;
        return (state with { Scope = ScopeOrder[nextIndex], PrefixLock = null }, null);
    }

    private static (CommandPaletteState State, CommandPaletteEffect? Effect) ApplyHistory(
        CommandPaletteState state,
        string rawEntry)
    {
        var (prefixLock, query) = CommandPaletteState.ParsePrefixedText(rawEntry.Trim());
        return (state with { PrefixLock = prefixLock, Query = query }, null);
    }

    private static (CommandPaletteState State, CommandPaletteEffect? Effect) CommitExecution(CommandPaletteState state)
    {
        var entry = state.FormatHistoryEntry();
        var closed = state with
        {
            IsOpen = false,
            PrefixLock = null,
            Query = string.Empty
        };

        if (entry.Length == 0)
            return (closed, null);

        var nextHistory = PrependUnique(
            state.RecentQueries,
            entry,
            CommandPaletteState.MaxHistoryCount,
            StringComparer.OrdinalIgnoreCase);

        if (nextHistory.SequenceEqual(state.RecentQueries, StringComparer.Ordinal))
            return (closed, null);

        return (
            closed with { RecentQueries = nextHistory },
            new CommandPaletteEffect.PersistHistory(nextHistory));
    }

    private static (CommandPaletteState State, CommandPaletteEffect? Effect) TogglePin(
        CommandPaletteState state,
        string entryKey)
    {
        if (string.IsNullOrWhiteSpace(entryKey))
            return (state, null);

        var existingIdx = state.PinnedKeys.IndexOf(entryKey);
        var nextPinned = existingIdx >= 0
            ? state.PinnedKeys.RemoveAt(existingIdx)
            : PrependUnique(state.PinnedKeys, entryKey, CommandPaletteState.MaxPinnedCount, StringComparer.Ordinal);

        return (
            state with { PinnedKeys = nextPinned },
            new CommandPaletteEffect.PersistPinned(nextPinned));
    }

    private static ImmutableArray<string> PrependUnique(
        ImmutableArray<string> source,
        string value,
        int maxCount,
        StringComparer comparer)
    {
        var builder = ImmutableArray.CreateBuilder<string>(Math.Min(source.Length + 1, maxCount));
        builder.Add(value);
        foreach (var existing in source)
        {
            if (builder.Count >= maxCount)
                break;

            if (!comparer.Equals(existing, value))
                builder.Add(existing);
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<string> NormalizeList(
        ImmutableArray<string> source,
        int maxCount,
        StringComparer comparer)
    {
        if (source.IsDefaultOrEmpty)
            return [];

        var seen = new HashSet<string>(comparer);
        var builder = ImmutableArray.CreateBuilder<string>(Math.Min(source.Length, maxCount));
        foreach (var raw in source)
        {
            if (builder.Count >= maxCount)
                break;

            var trimmed = raw.Trim();
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
                builder.Add(trimmed);
        }

        return builder.ToImmutable();
    }
}

public static class PaletteSearch
{
    public static int? Score(string candidate, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return 0;

        var trimmed = query.Trim();
        var exactIndex = candidate.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase);
        if (exactIndex >= 0)
        {
            var boundaryBonus = exactIndex == 0 || !char.IsLetterOrDigit(candidate[exactIndex - 1]) ? 120 : 0;
            return 1000 + boundaryBonus - exactIndex - (candidate.Length - trimmed.Length);
        }

        var qIndex = 0;
        var score = 0;
        var lastMatch = -2;
        for (var i = 0; i < candidate.Length && qIndex < trimmed.Length; i++)
        {
            var c = char.ToUpperInvariant(candidate[i]);
            var q = char.ToUpperInvariant(trimmed[qIndex]);
            if (c != q)
                continue;

            var isBoundary = i == 0 || !char.IsLetterOrDigit(candidate[i - 1]) || (char.IsUpper(candidate[i]) && char.IsLower(candidate[i - 1]));
            score += i == lastMatch + 1 ? 18 : 5;
            if (isBoundary)
                score += 24;
            lastMatch = i;
            qIndex++;
        }

        return qIndex == trimmed.Length ? score - candidate.Length : null;
    }

    public static int? ScoreFields(string primary, string? secondary, string query, string? extra = null)
    {
        if (string.IsNullOrWhiteSpace(query))
            return 0;

        var trimmed = query.Trim();
        if (!trimmed.Contains(' '))
            return ScoreSingleToken(primary, secondary, extra, trimmed);

        var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var total = 0;
        foreach (var token in tokens)
        {
            if (ScoreSingleToken(primary, secondary, extra, token) is not { } tokenScore)
                return null;
            total += tokenScore;
        }

        return total;
    }

    private static int? ScoreSingleToken(string primary, string? secondary, string? extra, string token)
    {
        int? best = null;
        if (Score(primary, token) is { } p)
            best = p + 50;

        if (secondary is not null && Score(secondary, token) is { } s)
            best = best.HasValue ? Math.Max(best.Value, s) : s;

        if (extra is not null && Score(extra, token) is { } x)
            best = best.HasValue ? Math.Max(best.Value, x + 15) : x + 15;

        return best;
    }

    public static ImmutableArray<T> RankEntries<T>(
        IEnumerable<T> items,
        string query,
        Func<T, string> primarySelector,
        Func<T, string?> secondarySelector,
        Func<T, string> keySelector,
        ImmutableArray<string> pinnedKeys,
        int limit = 80,
        Func<T, string?>? extraSelector = null,
        Func<T, int>? emptyQueryPrioritySelector = null)
    {
        var pinnedOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!pinnedKeys.IsDefaultOrEmpty)
        {
            for (var i = 0; i < pinnedKeys.Length; i++)
                pinnedOrder.TryAdd(pinnedKeys[i], i);
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            if (pinnedOrder.Count == 0 && emptyQueryPrioritySelector is null)
                return items.AsValueEnumerable().Take(limit).ToImmutableArray();

            return items.AsValueEnumerable()
                .Select((item, index) => (
                    Item: item,
                    PinRank: pinnedOrder.TryGetValue(keySelector(item), out var rank) ? rank : int.MaxValue,
                    Priority: emptyQueryPrioritySelector?.Invoke(item) ?? 0,
                    Index: index))
                .OrderBy(static x => x.PinRank)
                .ThenByDescending(static x => x.Priority)
                .ThenBy(static x => x.Index)
                .Take(limit)
                .Select(static x => x.Item)
                .ToImmutableArray();
        }

        return items.AsValueEnumerable()
            .Select(item =>
            {
                var baseScore = ScoreFields(
                    primarySelector(item),
                    secondarySelector(item),
                    query,
                    extraSelector?.Invoke(item));
                if (baseScore is not { } s)
                    return (Item: item, Score: (int?)null);

                var boosted = pinnedOrder.ContainsKey(keySelector(item)) ? s + 35 : s;
                return (Item: item, Score: (int?)boosted);
            })
            .Where(static pair => pair.Score.HasValue)
            .OrderByDescending(static pair => pair.Score!.Value)
            .ThenBy(pair => primarySelector(pair.Item), StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(static pair => pair.Item)
            .ToImmutableArray();
    }
}
