using Avalonia;
using Avalonia.Input;
using Noqaro.Controls.Editor.Display;

namespace Noqaro.Controls.Editor;

public readonly record struct EditorKeyContext(
    EditorView Editor,
    EditorSession Session,
    KeyEventArgs Event);

public readonly record struct EditorTextContext(
    EditorView Editor,
    EditorSession Session,
    TextInputEventArgs Event);

public readonly record struct EditorPointerContext(
    EditorView Editor,
    EditorSession Session,
    PointerEventArgs Event,
    Point SurfacePoint,
    EditorHitResult Hit);

public readonly record struct EditorHoverContext(
    EditorView Editor,
    EditorSession Session,
    Point SurfacePoint,
    EditorHitResult Hit);

/// <summary>
/// Priority-ordered input interceptor invoked before default editor key and pointer bindings.
/// </summary>
public interface IEditorInputHandler
{
    int Priority => 0;

    bool OnKeyDown(in EditorKeyContext context) => false;
    bool OnTextInput(in EditorTextContext context) => false;
    bool OnPointerPressed(in EditorPointerContext context) => false;
    bool OnPointerMoved(in EditorPointerContext context) => false;
    void OnHover(in EditorHoverContext context) { }
    void OnFocusLost() { }
}

public sealed class EditorInputPipeline
{
    private readonly List<IEditorInputHandler> _handlers = [];

    public IDisposable Register(IEditorInputHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        int insertAt = 0;
        while (insertAt < _handlers.Count && _handlers[insertAt].Priority >= handler.Priority)
            insertAt++;

        _handlers.Insert(insertAt, handler);
        return new Registration(this, handler);
    }

    internal bool DispatchKeyDown(in EditorKeyContext context)
    {
        if (_handlers.Count == 0)
            return false;

        IEditorInputHandler[] snapshot = [.. _handlers];
        foreach (IEditorInputHandler handler in snapshot)
        {
            if (handler.OnKeyDown(in context))
                return true;
        }

        return false;
    }

    internal bool DispatchTextInput(in EditorTextContext context)
    {
        if (_handlers.Count == 0)
            return false;

        IEditorInputHandler[] snapshot = [.. _handlers];
        foreach (IEditorInputHandler handler in snapshot)
        {
            if (handler.OnTextInput(in context))
                return true;
        }

        return false;
    }

    internal bool DispatchPointerPressed(in EditorPointerContext context)
    {
        if (_handlers.Count == 0)
            return false;

        IEditorInputHandler[] snapshot = [.. _handlers];
        foreach (IEditorInputHandler handler in snapshot)
        {
            if (handler.OnPointerPressed(in context))
                return true;
        }

        return false;
    }

    internal bool DispatchPointerMoved(in EditorPointerContext context)
    {
        if (_handlers.Count == 0)
            return false;

        IEditorInputHandler[] snapshot = [.. _handlers];
        foreach (IEditorInputHandler handler in snapshot)
        {
            if (handler.OnPointerMoved(in context))
                return true;
        }

        return false;
    }

    internal void DispatchHover(in EditorHoverContext context)
    {
        if (_handlers.Count == 0)
            return;

        IEditorInputHandler[] snapshot = [.. _handlers];
        foreach (IEditorInputHandler handler in snapshot)
            handler.OnHover(in context);
    }

    internal void NotifyFocusLost()
    {
        if (_handlers.Count == 0)
            return;

        IEditorInputHandler[] snapshot = [.. _handlers];
        foreach (IEditorInputHandler handler in snapshot)
            handler.OnFocusLost();
    }

    private sealed class Registration(EditorInputPipeline owner, IEditorInputHandler handler) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            owner._handlers.Remove(handler);
        }
    }
}
