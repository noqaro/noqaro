using System.Collections.Frozen;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Runtime;

namespace Noqaro.Workbench.Features.Terminal;

internal static class TerminalShortcutPolicy
{
    private static readonly FrozenSet<CommandId> AlwaysReservedCommands = FrozenSet.ToFrozenSet(
    [
        new CommandId($"{HostContract.WorkbenchOwnerId}/command-palette"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/view.focus-next-pane"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/view.focus-previous-pane"),
    ]);

    private static readonly FrozenSet<CommandId> WorkbenchReservedCommands = FrozenSet.ToFrozenSet(
    [
        new CommandId($"{HostContract.WorkbenchOwnerId}/command-palette"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/view.focus-next-pane"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/view.focus-previous-pane"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/open-tool-windows"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/view.toggle-bottom-panel"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/view.toggle-right-sidebar"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/settings.open"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/terminal.toggle"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/terminal.new"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/terminal.new-in-editor"),
        new CommandId($"{HostContract.WorkbenchOwnerId}/terminal.close"),
    ]);

    public static bool IsSingleCtrlLetter(KeyChord chord) =>
        chord.Modifiers == InputModifiers.Control &&
        chord.Key is >= InputKey.A and <= InputKey.Z;

    public static bool ShouldInterceptWorkbenchCommand(
        KeyMap map,
        KeyChord chord,
        bool interceptWorkbenchShortcuts)
    {
        if (!chord.IsValid || IsSingleCtrlLetter(chord))
            return false;

        if (!map.BySequence.TryGetValue(new KeySequence(chord), out var commandId))
            return false;

        var allowed = interceptWorkbenchShortcuts
            ? WorkbenchReservedCommands
            : AlwaysReservedCommands;

        return allowed.Contains(commandId);
    }
}
