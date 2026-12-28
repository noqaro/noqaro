using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Workbench.Runtime;
using R3;

namespace Noqaro.Workbench.Chrome;

public sealed class WorkbenchStore : IDisposable
{
    private readonly StateStore<WorkbenchState> _store = new(WorkbenchState.Initial);

    public WorkbenchState Current => _store.Current;
    public ReadOnlyReactiveProperty<WorkbenchState> State => _store.Property;

    public WorkbenchState OpenCommandPalette(CommandPaletteScope scope) =>
        _store.Update(s => s with { Overlay = new CommandPaletteOverlay(scope) });

    public WorkbenchState OpenEditorSwitcher() =>
        _store.Update(s => s with { Overlay = EditorSwitcherOverlay.Instance });

    public WorkbenchState CloseOverlay() =>
        _store.Update(s => s with { Overlay = NoOverlay.Instance });

    public WorkbenchState ShowToolWindow(ToolWindowLocation location, ToolWindowId toolId) =>
        _store.Update(s => location switch
        {
            ToolWindowLocation.Left => s with { LeftPane = new ToolPaneState(toolId, IsVisible: true) },
            ToolWindowLocation.Bottom => s with { BottomPane = new ToolPaneState(toolId, IsVisible: true) },
            ToolWindowLocation.Right => ContextualToolReducer.ClearAutoCollapse(s with
            {
                RightPane = new RightToolPaneState(new RightDockTool(toolId), IsVisible: true, LastRegularTool: toolId)
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(location))
        });

    public WorkbenchState HideToolWindow(ToolWindowLocation location, ToolWindowId toolId) =>
        _store.Update(s => location switch
        {
            ToolWindowLocation.Left => s.LeftPane.ActiveTool == toolId && s.LeftPane.IsVisible
                ? s with { LeftPane = s.LeftPane with { IsVisible = false } }
                : s,
            ToolWindowLocation.Bottom => s.BottomPane.ActiveTool == toolId && s.BottomPane.IsVisible
                ? s with { BottomPane = s.BottomPane with { IsVisible = false } }
                : s,
            ToolWindowLocation.Right => s.RightPane.ActiveRegularTool == toolId && s.RightPane.IsVisible
                ? s with { RightPane = s.RightPane with { IsVisible = false } }
                : s,
            _ => throw new ArgumentOutOfRangeException(nameof(location))
        });

    public WorkbenchState ShowContextualToolWindow(ContextualToolWindowId toolId, ImmutableArray<ContextualToolWindowId> available) =>
        _store.Update(s => ContextualToolReducer.Show(s, toolId, available));

    public WorkbenchState HideContextualToolWindow(ContextualToolWindowId? toolId = null) =>
        _store.Update(s => ContextualToolReducer.Hide(s, toolId));

    public WorkbenchState ReconcileContextualToolWindows(ImmutableArray<ContextualToolWindowId> available) =>
        _store.Update(s => ContextualToolReducer.Reconcile(s, available));

    public WorkbenchState RemoveToolWindow(ToolWindowLocation location, ToolWindowId toolId) =>
        _store.Update(s => location switch
        {
            ToolWindowLocation.Left => s.LeftPane.ActiveTool == toolId
                ? s with { LeftPane = ToolPaneState.Hidden }
                : s,
            ToolWindowLocation.Bottom => s.BottomPane.ActiveTool == toolId
                ? s with { BottomPane = ToolPaneState.Hidden }
                : s,
            ToolWindowLocation.Right => s with
            {
                RightPane = new RightToolPaneState(
                    s.RightPane.ActiveRegularTool == toolId ? null : s.RightPane.ActiveTool,
                    s.RightPane.ActiveRegularTool == toolId ? false : s.RightPane.IsVisible,
                    s.RightPane.LastRegularTool == toolId ? null : s.RightPane.LastRegularTool)
            },
            _ => throw new ArgumentOutOfRangeException(nameof(location))
        });

    public WorkbenchState RemoveContextualToolWindow(ContextualToolWindowId toolId) =>
        _store.Update(s => ContextualToolReducer.Remove(s, toolId));

    public WorkbenchState RememberToolWindow(ToolWindowLocation location, ToolWindowId toolId) =>
        _store.Update(s => location switch
        {
            ToolWindowLocation.Left => s.LeftPane.ActiveTool is null
                ? s with { LeftPane = new ToolPaneState(toolId, IsVisible: false) }
                : s,
            ToolWindowLocation.Bottom => s.BottomPane.ActiveTool is null
                ? s with { BottomPane = new ToolPaneState(toolId, IsVisible: false) }
                : s,
            ToolWindowLocation.Right => s.RightPane.ActiveTool is null
                ? s with { RightPane = new RightToolPaneState(new RightDockTool(toolId), IsVisible: false, LastRegularTool: toolId) }
                : s,
            _ => throw new ArgumentOutOfRangeException(nameof(location))
        });

    public WorkbenchState ClosePane(ToolWindowLocation location) =>
        _store.Update(s => location switch
        {
            ToolWindowLocation.Left => s.LeftPane.IsVisible ? s with { LeftPane = s.LeftPane with { IsVisible = false } } : s,
            ToolWindowLocation.Bottom => s.BottomPane.IsVisible ? s with { BottomPane = s.BottomPane with { IsVisible = false } } : s,
            ToolWindowLocation.Right => s.RightPane.IsVisible ? s with { RightPane = s.RightPane with { IsVisible = false } } : s,
            _ => throw new ArgumentOutOfRangeException(nameof(location))
        });

    public void Dispose() => _store.Dispose();
}
