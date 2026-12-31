using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Chrome;
using Xunit;

namespace Noqaro.Tests;

public sealed class ContextualToolReducerTests
{
    private static readonly ContextualToolWindowId MdProps = new("ext.md/props");
    private static readonly ContextualToolWindowId MdOutline = new("ext.md/outline");
    private static readonly ContextualToolWindowId CsSymbols = new("ext.cs/symbols");
    private static readonly ContextualToolWindowId CsActions = new("ext.cs/actions");
    private static readonly ContextualToolWindowId GlobalGit = new("ext.git/panel");
    private static readonly ToolWindowId Regular = new("ext.reg/panel");

    private static readonly ImmutableArray<ContextualToolWindowId> Md = [MdProps, MdOutline, GlobalGit];
    private static readonly ImmutableArray<ContextualToolWindowId> Cs = [CsSymbols, CsActions, GlobalGit];

    private static WorkbenchStore NewStore() => new();

    private static bool IsOpen(WorkbenchState s) => s.RightPane is { IsVisible: true, ActiveContextualTool: not null };

    [Fact]
    public void StaysOnSelectedToolWhileItRemainsAvailable()
    {
        using var store = NewStore();
        store.ShowContextualToolWindow(MdOutline, Md);

        Assert.Equal(MdOutline, store.ReconcileContextualToolWindows(Md).RightPane.ActiveContextualTool);

        store.ShowContextualToolWindow(GlobalGit, Md);
        var state = store.ReconcileContextualToolWindows(Cs);
        Assert.True(IsOpen(state));
        Assert.Equal(GlobalGit, state.RightPane.ActiveContextualTool);
    }

    [Fact]
    public void RemembersPickPerContextAndAutoCollapsesWithoutFit()
    {
        using var store = NewStore();
        store.ShowContextualToolWindow(MdOutline, Md);

        var state = store.ReconcileContextualToolWindows(Cs);
        Assert.Equal(CsSymbols, state.RightPane.ActiveContextualTool);

        store.ShowContextualToolWindow(CsActions, Cs);
        Assert.Equal(MdOutline, store.ReconcileContextualToolWindows(Md).RightPane.ActiveContextualTool);

        state = store.ReconcileContextualToolWindows([GlobalGit]);
        Assert.False(IsOpen(state));
        Assert.True(state.ContextualTools.IsAutoCollapsed);

        state = store.ReconcileContextualToolWindows(Cs);
        Assert.True(IsOpen(state));
        Assert.False(state.ContextualTools.IsAutoCollapsed);
        Assert.Equal(CsActions, state.RightPane.ActiveContextualTool);
    }

    [Fact]
    public void ManualCloseIsRespectedAcrossContextSwitches()
    {
        using var store = NewStore();
        store.ShowContextualToolWindow(MdProps, Md);
        store.HideContextualToolWindow(MdProps);

        var state = store.ReconcileContextualToolWindows(Cs);
        Assert.False(IsOpen(state));
        Assert.False(state.ContextualTools.IsAutoCollapsed);
    }

    [Fact]
    public void RegularRightToolIsNeverHijacked()
    {
        using var store = NewStore();
        store.ShowContextualToolWindow(MdProps, Md);
        store.ShowToolWindow(ToolWindowLocation.Right, Regular);

        var state = store.ReconcileContextualToolWindows(Cs);
        Assert.Equal(Regular, state.RightPane.ActiveRegularTool);
        Assert.Null(state.ContextualTools.LastSelected);
    }
}
