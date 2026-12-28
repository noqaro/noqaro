using System.Collections.Immutable;
using System.Globalization;

namespace Noqaro.Samples.WorkbenchViews;

internal sealed record ScratchpadState(string Text, int EntryCount, bool ShowTimestamps);

internal closed record ScratchpadIntent
{
    public sealed record AppendEntry(string EntryText, DateTimeOffset LocalNow, CultureInfo Culture) : ScratchpadIntent;
    public sealed record SetText(string Text) : ScratchpadIntent;
    public sealed record ToggleTimestamps : ScratchpadIntent;
    public sealed record SyncTimestamps(bool ShowTimestamps) : ScratchpadIntent;
    public sealed record Clear : ScratchpadIntent;
}

internal closed record ScratchpadEffect
{
    public sealed record PersistShowTimestamps(bool ShowTimestamps) : ScratchpadEffect;
}

internal static class ScratchpadDecider
{
    public static (ScratchpadState State, ImmutableArray<ScratchpadEffect> Effects) Decide(
        ScratchpadState state,
        ScratchpadIntent intent) => intent switch
    {
        ScratchpadIntent.AppendEntry(var entry, var localNow, var culture) =>
            (state with
            {
                Text = AppendLine(state.Text, state.ShowTimestamps ? $"[{localNow.ToString("T", culture)}] {entry}" : entry),
                EntryCount = state.EntryCount + 1
            }, []),

        ScratchpadIntent.SetText(var text) =>
            (state with { Text = text }, []),

        ScratchpadIntent.ToggleTimestamps =>
            (state with { ShowTimestamps = !state.ShowTimestamps },
            [new ScratchpadEffect.PersistShowTimestamps(!state.ShowTimestamps)]),

        ScratchpadIntent.SyncTimestamps(var show) =>
            (state with { ShowTimestamps = show }, []),

        ScratchpadIntent.Clear =>
            (state with { Text = string.Empty, EntryCount = 0 }, [])
    };

    private static string AppendLine(string existing, string line) =>
        string.IsNullOrEmpty(existing) ? line : $"{existing}{Environment.NewLine}{line}";
}
