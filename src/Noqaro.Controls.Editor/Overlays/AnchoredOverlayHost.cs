using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

public enum OverlayPlacement : byte
{
    BelowOrAbove = 0,
    AboveOrBelow = 1
}

public sealed record PrimaryCaretOverlayAnchor
{
    public static PrimaryCaretOverlayAnchor Instance { get; } = new();
}

public sealed record OffsetOverlayAnchor(ByteOffset Offset);
public sealed record CrdtOverlayAnchor(Anchor Anchor);
public sealed record AttachedOverlayAnchor(OverlayHandle Target);

public union OverlayAnchor(
    PrimaryCaretOverlayAnchor,
    OffsetOverlayAnchor,
    CrdtOverlayAnchor,
    AttachedOverlayAnchor) : IEquatable<OverlayAnchor>
{
    public static OverlayAnchor PrimaryCaret => PrimaryCaretOverlayAnchor.Instance;
    public bool Equals(OverlayAnchor other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is OverlayAnchor other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(OverlayAnchor left, OverlayAnchor right) => left.Equals(right);
    public static bool operator !=(OverlayAnchor left, OverlayAnchor right) => !left.Equals(right);
}

public sealed record OverlayOptions(
    OverlayPlacement Placement = OverlayPlacement.BelowOrAbove,
    double Gap = 4.0,
    bool HideWhenAnchorOffscreen = true,
    bool DismissOnOutsidePointerPress = true)
{
    public static OverlayOptions Default { get; } = new();
}

public sealed class OverlayHandle : IDisposable
{
    private readonly AnchoredOverlayHost _host;
    internal Popup Popup { get; }
    internal OverlayAnchor Anchor { get; private set; }
    internal OverlayOptions Options { get; }
    internal Rect LastAnchorRect { get; set; }
    private bool _closed;

    internal OverlayHandle(
        AnchoredOverlayHost host,
        Popup popup,
        OverlayAnchor anchor,
        OverlayOptions options)
    {
        _host = host;
        Popup = popup;
        Anchor = anchor;
        Options = options;
    }

    public bool IsOpen => !_closed;

    public void UpdateAnchor(OverlayAnchor anchor)
    {
        if (_closed)
            return;
        Anchor = anchor;
        _host.Reposition(this);
    }

    public void Reposition()
    {
        if (!_closed)
            _host.Reposition(this);
    }

    public void Close()
    {
        if (_closed)
            return;
        _closed = true;
        _host.Remove(this);
    }

    public void Dispose() => Close();
}

/// <summary>
/// Hosts anchored popups that track editor scrolling and document edits.
/// </summary>
public sealed class AnchoredOverlayHost
{
    private readonly EditorView _editor;
    private readonly List<OverlayHandle> _active = [];
    private TopLevel? _hookedTopLevel;

    internal AnchoredOverlayHost(EditorView editor)
    {
        _editor = editor;
    }

    public int ActiveCount => _active.Count;

    public OverlayHandle Show(Control content, OverlayAnchor anchor, OverlayOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        OverlayOptions effectiveOptions = options ?? OverlayOptions.Default;

        var popup = new Popup
        {
            PlacementTarget = _editor,
            Placement = PlacementMode.AnchorAndGravity,
            IsLightDismissEnabled = false,
            Focusable = false,
            Child = content
        };

        var handle = new OverlayHandle(this, popup, anchor, effectiveOptions);
        _active.Add(handle);
        ((ISetLogicalParent)popup).SetParent(_editor);
        EnsureOutsidePointerHook();
        Reposition(handle);
        return handle;
    }

    public void RepositionAll()
    {
        if (_active.Count == 0)
            return;

        OverlayHandle[] snapshot = [.. _active];
        foreach (OverlayHandle handle in snapshot)
            Reposition(handle);
    }

    public void CloseAll()
    {
        if (_active.Count == 0)
            return;

        OverlayHandle[] snapshot = [.. _active];
        foreach (OverlayHandle handle in snapshot)
            handle.Close();
    }

    internal void Reposition(OverlayHandle handle)
    {
        if (!handle.IsOpen || _editor.Surface is not { } surface || TopLevel.GetTopLevel(_editor) is null)
        {
            handle.Popup.IsOpen = false;
            return;
        }

        if (handle.Anchor.Value is AttachedOverlayAnchor(var parentHandle))
        {
            if (!parentHandle.IsOpen || !parentHandle.Popup.IsOpen)
            {
                handle.Popup.IsOpen = false;
                return;
            }

            double parentWidth = parentHandle.Popup.Child?.Bounds.Width is > 0 and var pw ? pw : 320.0;
            Rect parentRect = parentHandle.LastAnchorRect;
            var sideAnchor = new Rect(parentRect.X + parentWidth + handle.Options.Gap, parentRect.Y, 1.0, parentRect.Height);
            handle.LastAnchorRect = sideAnchor;
            handle.Popup.PlacementTarget = _editor;
            handle.Popup.PlacementRect = sideAnchor;
            handle.Popup.PlacementAnchor = PopupAnchor.TopRight;
            handle.Popup.PlacementGravity = PopupGravity.BottomRight;
            handle.Popup.PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipX | PopupPositionerConstraintAdjustment.SlideY;
            handle.Popup.VerticalOffset = 0;
            handle.Popup.IsOpen = true;
            return;
        }

        EditorSessionState state = _editor.Session.Current;
        ByteOffset targetOffset = handle.Anchor.Value switch
        {
            PrimaryCaretOverlayAnchor => state.Selections.Primary.Head,
            OffsetOverlayAnchor(var off) => new ByteOffset(Math.Clamp(off.Value, 0, state.Text.ByteLength.Value)),
            CrdtOverlayAnchor(var crdt) => state.Document.Buffer.ResolveAnchor(crdt),
            _ => state.Selections.Primary.Head
        };

        if (!surface.TryGetViewportRectForOffset(targetOffset, out Rect surfaceRect))
        {
            if (handle.Options.HideWhenAnchorOffscreen)
                handle.Popup.IsOpen = false;
            return;
        }

        Rect viewportBounds = new(surface.Bounds.Size);
        if (handle.Options.HideWhenAnchorOffscreen && !viewportBounds.Intersects(surfaceRect.Inflate(2.0)))
        {
            handle.Popup.IsOpen = false;
            return;
        }

        Point? topLeftInEditor = surface.TranslatePoint(surfaceRect.TopLeft, _editor);
        if (topLeftInEditor is null)
        {
            handle.Popup.IsOpen = false;
            return;
        }

        var editorAnchorRect = new Rect(topLeftInEditor.Value, surfaceRect.Size);
        handle.LastAnchorRect = editorAnchorRect;

        bool preferAbove = handle.Options.Placement == OverlayPlacement.AboveOrBelow;
        handle.Popup.PlacementTarget = _editor;
        handle.Popup.PlacementRect = editorAnchorRect;
        handle.Popup.PlacementAnchor = preferAbove ? PopupAnchor.TopLeft : PopupAnchor.BottomLeft;
        handle.Popup.PlacementGravity = preferAbove ? PopupGravity.TopRight : PopupGravity.BottomRight;
        handle.Popup.PlacementConstraintAdjustment =
            PopupPositionerConstraintAdjustment.FlipY |
            PopupPositionerConstraintAdjustment.SlideX |
            PopupPositionerConstraintAdjustment.ResizeY;
        handle.Popup.VerticalOffset = preferAbove ? -handle.Options.Gap : handle.Options.Gap;
        handle.Popup.IsOpen = true;
    }

    internal void Remove(OverlayHandle handle)
    {
        _active.Remove(handle);
        handle.Popup.IsOpen = false;
        handle.Popup.Child = null;
        ((ISetLogicalParent)handle.Popup).SetParent(null);
        if (_active.Count == 0)
            UnhookOutsidePointer();
    }

    private void EnsureOutsidePointerHook()
    {
        TopLevel? top = TopLevel.GetTopLevel(_editor);
        if (ReferenceEquals(_hookedTopLevel, top))
            return;

        UnhookOutsidePointer();
        if (top is not null)
        {
            _hookedTopLevel = top;
            _hookedTopLevel.AddHandler(InputElement.PointerPressedEvent, OnTopLevelPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
    }

    private void UnhookOutsidePointer()
    {
        if (_hookedTopLevel is not null)
        {
            _hookedTopLevel.RemoveHandler(InputElement.PointerPressedEvent, OnTopLevelPointerPressed);
            _hookedTopLevel = null;
        }
    }

    private void OnTopLevelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_active.Count == 0)
            return;

        if (e.Source is Visual sourceVisual)
        {
            foreach (OverlayHandle handle in _active)
            {
                if (handle.Popup.Child is { } child && (ReferenceEquals(child, sourceVisual) || child.IsVisualAncestorOf(sourceVisual)))
                    return;
            }
        }

        OverlayHandle[] snapshot = [.. _active];
        foreach (OverlayHandle handle in snapshot)
        {
            if (handle.Options.DismissOnOutsidePointerPress)
                handle.Close();
        }
    }
}
