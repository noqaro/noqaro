using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Noqaro.Workbench.Shell.Docking;

internal sealed class DockPointerDragSession(Control owner, Action onCancel)
{
    private IPointer? _pointer;
    private TopLevel? _topLevel;

    public bool IsActive => _pointer is not null;

    public bool IsCapturing(IPointer pointer) => _pointer is not null && ReferenceEquals(_pointer, pointer);

    public void Begin(IPointer pointer)
    {
        End();
        _pointer = pointer;
        pointer.Capture(owner);
        _topLevel = TopLevel.GetTopLevel(owner);
        _topLevel?.AddHandler(InputElement.KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
    }

    public void End()
    {
        var pointer = _pointer;
        _pointer = null;
        if (pointer is not null && ReferenceEquals(pointer.Captured, owner))
            pointer.Capture(null);

        if (_topLevel is not null)
        {
            _topLevel.RemoveHandler(InputElement.KeyDownEvent, OnTopLevelKeyDown);
            _topLevel = null;
        }
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !IsActive)
            return;

        onCancel();
        e.Handled = true;
    }
}
