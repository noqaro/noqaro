using Generator.Equals;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Shell.Chrome;

public readonly record struct EditorContextFlags(
    bool HasActiveDocument,
    bool CanReload);

public union RightDockTool(ToolWindowId, ContextualToolWindowId) : IEquatable<RightDockTool>
{
    public bool Equals(RightDockTool other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is RightDockTool other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(RightDockTool left, RightDockTool right) => left.Equals(right);
    public static bool operator !=(RightDockTool left, RightDockTool right) => !left.Equals(right);
}

public readonly record struct ToolPaneState(
    ToolWindowId? ActiveTool,
    bool IsVisible)
{
    public static ToolPaneState Hidden { get; } = new(null, false);
}

public readonly record struct RightToolPaneState(
    RightDockTool? ActiveTool,
    bool IsVisible,
    ToolWindowId? LastRegularTool = null)
{
    public static RightToolPaneState Hidden { get; } = new(null, false, null);

    public ToolWindowId? ActiveRegularTool => ActiveTool?.Value is ToolWindowId id ? id : null;
    public ContextualToolWindowId? ActiveContextualTool => ActiveTool?.Value is ContextualToolWindowId id ? id : null;
}

public enum CommandPaletteScope
{
    All,
    Commands,
    Files,
    Tools
}

public sealed record NoOverlay
{
    private NoOverlay() { }
    public static NoOverlay Instance { get; } = new();
}

public sealed record CommandPaletteOverlay(CommandPaletteScope Scope);

public sealed record EditorSwitcherOverlay
{
    private EditorSwitcherOverlay() { }
    public static EditorSwitcherOverlay Instance { get; } = new();
}

public union OverlayState(NoOverlay, CommandPaletteOverlay, EditorSwitcherOverlay);

[Equatable]
public sealed partial record WorkbenchState(
    ToolPaneState LeftPane,
    RightToolPaneState RightPane,
    ToolPaneState BottomPane,
    OverlayState Overlay,
    ContextualToolState ContextualTools)
{
    public static WorkbenchState Initial { get; } = new(
        LeftPane: ToolPaneState.Hidden,
        RightPane: RightToolPaneState.Hidden,
        BottomPane: ToolPaneState.Hidden,
        Overlay: NoOverlay.Instance,
        ContextualTools: ContextualToolState.Empty);
}
