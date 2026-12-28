using System.Collections.Immutable;

namespace Noqaro.Workbench;

public readonly record struct Transition<TState, TResult, TEffect>(
    TState State,
    TResult Result,
    ImmutableArray<TEffect> Effects)
{
    public ImmutableArray<TEffect> Effects { get; init; } = Effects.IsDefault ? [] : Effects;

    public static Transition<TState, TResult, TEffect> Stay(TState state, TResult result) =>
        new(state, result, []);

    public static Transition<TState, TResult, TEffect> Next(
        TState state,
        TResult result,
        params ReadOnlySpan<TEffect> effects) =>
        new(state, result, [.. effects]);
}

public readonly record struct Transition<TState, TEffect>(
    TState State,
    ImmutableArray<TEffect> Effects)
{
    public ImmutableArray<TEffect> Effects { get; init; } = Effects.IsDefault ? [] : Effects;

    public static Transition<TState, TEffect> Stay(TState state) => new(state, []);

    public static Transition<TState, TEffect> Next(
        TState state,
        params ReadOnlySpan<TEffect> effects) =>
        new(state, [.. effects]);
}
