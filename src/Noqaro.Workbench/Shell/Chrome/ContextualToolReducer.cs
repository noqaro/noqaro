using System.Collections.Immutable;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Shell.Chrome;

public sealed record ContextualToolState(
    ContextualToolWindowId? LastSelected,
    bool IsAutoCollapsed,
    ImmutableArray<ContextualToolWindowId> PreviousAvailable,
    ImmutableDictionary<string, ContextualToolWindowId> PreferredByContext)
{
    public static ContextualToolState Empty { get; } = new(
        LastSelected: null,
        IsAutoCollapsed: false,
        PreviousAvailable: [],
        PreferredByContext: ImmutableDictionary<string, ContextualToolWindowId>.Empty.WithComparers(StringComparer.Ordinal));
}

internal static class ContextualToolReducer
{
    public static WorkbenchState Show(
        WorkbenchState state,
        ContextualToolWindowId toolId,
        ImmutableArray<ContextualToolWindowId> available)
    {
        var current = state.ContextualTools;
        var preferred = available.IsEmpty
            ? current.PreferredByContext
            : current.PreferredByContext.SetItem(FormatContextKey(available), toolId);

        return state with
        {
            RightPane = state.RightPane with { ActiveTool = new RightDockTool(toolId), IsVisible = true },
            ContextualTools = current with
            {
                LastSelected = toolId,
                IsAutoCollapsed = false,
                PreviousAvailable = ReuseIfEqual(current.PreviousAvailable, available),
                PreferredByContext = preferred
            }
        };
    }

    public static WorkbenchState Hide(WorkbenchState state, ContextualToolWindowId? toolId)
    {
        var right = state.RightPane;
        if (!right.IsVisible || right.ActiveContextualTool is not { } active || (toolId is { } target && active != target))
            return state;

        return state with
        {
            RightPane = right with { IsVisible = false },
            ContextualTools = state.ContextualTools with { IsAutoCollapsed = false }
        };
    }

    public static WorkbenchState ClearAutoCollapse(WorkbenchState state) =>
        state.ContextualTools.IsAutoCollapsed
            ? state with { ContextualTools = state.ContextualTools with { IsAutoCollapsed = false } }
            : state;

    public static WorkbenchState Remove(WorkbenchState state, ContextualToolWindowId toolId)
    {
        var right = state.RightPane;
        if (right.ActiveContextualTool == toolId)
        {
            state = state with
            {
                RightPane = new RightToolPaneState(
                    right.LastRegularTool is { } last ? new RightDockTool(last) : null,
                    IsVisible: false,
                    LastRegularTool: right.LastRegularTool)
            };
        }

        return state.ContextualTools.LastSelected == toolId
            ? state with { ContextualTools = state.ContextualTools with { LastSelected = null, IsAutoCollapsed = false } }
            : state;
    }

    public static WorkbenchState Reconcile(WorkbenchState state, ImmutableArray<ContextualToolWindowId> available)
    {
        var current = state.ContextualTools;
        var right = state.RightPane;
        var nextAvailable = ReuseIfEqual(current.PreviousAvailable, available);
        var isContextualOpen = right is { IsVisible: true, ActiveContextualTool: not null };

        if (right is { IsVisible: true, ActiveRegularTool: not null })
        {
            var keptLast = current.LastSelected is { } last && available.Contains(last) ? last : (ContextualToolWindowId?)null;
            return state with
            {
                ContextualTools = current with
                {
                    LastSelected = keptLast,
                    IsAutoCollapsed = false,
                    PreviousAvailable = nextAvailable
                }
            };
        }

        if (isContextualOpen && current.LastSelected is { } active && available.Contains(active))
        {
            return nextAvailable == current.PreviousAvailable
                ? state
                : state with { ContextualTools = current with { PreviousAvailable = nextAvailable } };
        }

        if (!isContextualOpen && !current.IsAutoCollapsed)
        {
            var keptLast = current.LastSelected is { } last && available.Contains(last) ? last : (ContextualToolWindowId?)null;
            return state with
            {
                ContextualTools = current with
                {
                    LastSelected = keptLast,
                    PreviousAvailable = nextAvailable
                }
            };
        }

        if (TryPickNewlyAvailable(current, available, out var picked))
        {
            return state with
            {
                RightPane = right with { ActiveTool = new RightDockTool(picked), IsVisible = true },
                ContextualTools = current with
                {
                    LastSelected = picked,
                    IsAutoCollapsed = false,
                    PreviousAvailable = nextAvailable
                }
            };
        }

        if (isContextualOpen)
        {
            return state with
            {
                RightPane = right with { IsVisible = false },
                ContextualTools = current with
                {
                    LastSelected = null,
                    IsAutoCollapsed = true,
                    PreviousAvailable = nextAvailable
                }
            };
        }

        return nextAvailable == current.PreviousAvailable
            ? state
            : state with { ContextualTools = current with { PreviousAvailable = nextAvailable } };
    }

    private static bool TryPickNewlyAvailable(
        ContextualToolState state,
        ImmutableArray<ContextualToolWindowId> available,
        out ContextualToolWindowId picked)
    {
        ContextualToolWindowId? firstNew = null;
        ContextualToolWindowId preferred = default;
        var hasPreferred = !available.IsEmpty &&
            state.PreferredByContext.TryGetValue(FormatContextKey(available), out preferred);

        foreach (var id in available)
        {
            if (state.PreviousAvailable.Contains(id))
                continue;

            if (hasPreferred && id == preferred)
            {
                picked = id;
                return true;
            }

            firstNew ??= id;
        }

        if (firstNew is { } fallback)
        {
            picked = fallback;
            return true;
        }

        picked = default;
        return false;
    }

    private static ImmutableArray<ContextualToolWindowId> ReuseIfEqual(
        ImmutableArray<ContextualToolWindowId> previous,
        ImmutableArray<ContextualToolWindowId> next) =>
        previous.SequenceEqual(next) ? previous : next;

    private static string FormatContextKey(ImmutableArray<ContextualToolWindowId> available)
    {
        if (available.Length == 1)
            return available[0].Value;

        var names = new string[available.Length];
        for (var i = 0; i < available.Length; i++)
            names[i] = available[i].Value;

        Array.Sort(names, StringComparer.Ordinal);
        return string.Join('|', names);
    }
}
