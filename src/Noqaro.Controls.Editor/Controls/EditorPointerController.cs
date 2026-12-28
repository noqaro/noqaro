using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Noqaro.Controls.Editor.Display;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

public readonly record struct EditorContextMenuContext(
    EditorView Editor,
    EditorSession Session,
    EditorHitResult Hit);

internal sealed class EditorPointerController
{
    private enum DragKind : byte
    {
        None = 0,
        Character = 1,
        Word = 2,
        Line = 3,
        Column = 4
    }

    private static readonly Cursor IBeamCursor = new(StandardCursorType.Ibeam);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    private readonly EditorSurface _surface;
    private readonly DispatcherTimer _autoScrollTimer;

    private DragKind _dragKind;
    private ByteOffset _dragAnchorOffset;
    private Interval<ByteOffset> _dragAnchorUnitSpan;
    private int _columnAnchorRow;
    private int _columnAnchorVisualCol;
    private SelectionSet _baseMultiSelections = SelectionSet.Origin;
    private bool _preserveBaseSelections;
    private Point _lastPointerPos;

    public EditorPointerController(EditorSurface surface)
    {
        _surface = surface;
        _autoScrollTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Input, OnAutoScrollTick);
    }

    public void OnPointerPressed(PointerPressedEventArgs e)
    {
        PointerPoint point = e.GetCurrentPoint(_surface);
        _lastPointerPos = point.Position;
        EditorHitResult hit = _surface.HitTest(point.Position);

        if (_surface.OwnerView is { } ownerView)
        {
            var pointerCtx = new EditorPointerContext(ownerView, _surface.Session, e, point.Position, hit);
            if (ownerView.Inputs.DispatchPointerPressed(in pointerCtx))
            {
                e.Handled = true;
                return;
            }
        }

        if (point.Properties.IsRightButtonPressed)
        {
            EnsureCaretInsideContextMenuClick(hit);
            _surface.Focus();
            ShowContextMenu(hit);
            e.Handled = true;
            return;
        }

        if (point.Properties.IsMiddleButtonPressed)
        {
            if (ResolveTextHitOrNearest(point.Position, hit, out TextHit colHit))
            {
                _surface.Focus();
                BeginColumnDrag(e.Pointer, colHit.DisplayRow, colHit.VisualColumn);
                e.Handled = true;
            }
            return;
        }

        if (!point.Properties.IsLeftButtonPressed)
            return;

        _surface.Focus();

        switch (hit.Value)
        {
            case CodeLensHit(var lens):
                _surface.OwnerView?.RaiseCodeLensInvoked(lens);
                e.Handled = true;
                return;

            case FoldBadgeHit(var docLine, _):
                _surface.Session.ToggleFoldAtLine(docLine);
                e.Handled = true;
                return;

            case InlayHintHit(var inlay) when e.ClickCount >= 2 || (e.KeyModifiers & KeyModifiers.Control) != 0:
                _surface.OwnerView?.RaiseInlayHintInvoked(inlay);
                e.Handled = true;
                return;
        }

        if (!ResolveTextHitOrNearest(point.Position, hit, out TextHit textHit))
            return;

        EditorSession session = _surface.Session;
        EditorSessionState state = session.Current;
        Rope text = state.Text;
        KeyModifiers mods = e.KeyModifiers;
        bool shift = (mods & KeyModifiers.Shift) != 0;
        bool alt = (mods & KeyModifiers.Alt) != 0;
        bool ctrl = (mods & KeyModifiers.Control) != 0;

        if (shift && alt && !ctrl && _surface.CurrentFrame is { } colFrame)
        {
            SelectionRange primary = state.Selections.Primary;
            int anchorRow = colFrame.Map.GetRowIndexForByteOffset(primary.Anchor);
            int anchorCol = colFrame.Map.MeasureVisualColumnOnRow(colFrame.Map.GetRow(anchorRow), primary.Anchor);
            _columnAnchorRow = anchorRow;
            _columnAnchorVisualCol = anchorCol;
            _dragKind = DragKind.Column;

            SelectionSet colSels = colFrame.Map.BuildColumnSelections(anchorRow, anchorCol, textHit.DisplayRow, textHit.VisualColumn);
            session.Execute(new SetSelections(colSels), _surface.DisplayNavigator);
            CaptureDrag(e.Pointer);
            e.Handled = true;
            return;
        }

        if (alt && !shift && !ctrl)
        {
            var ranges = state.Selections.Ranges.ToList();
            int existingIdx = ranges.FindIndex(r => r.IsCaret && r.Head == textHit.Offset);
            if (existingIdx >= 0 && ranges.Count > 1)
            {
                ranges.RemoveAt(existingIdx);
                session.Execute(
                    new SetSelections(SelectionSet.Canonicalize([.. ranges], Math.Min(state.Selections.PrimaryIndex, ranges.Count - 1))),
                    _surface.DisplayNavigator);
                e.Handled = true;
                return;
            }

            _preserveBaseSelections = true;
            _baseMultiSelections = state.Selections;
            _dragAnchorOffset = textHit.Offset;
            _dragKind = DragKind.Character;

            ranges.Add(SelectionRange.Caret(textHit.Offset, headAffinity: textHit.Affinity));
            session.Execute(new SetSelections(SelectionSet.Canonicalize([.. ranges], ranges.Count - 1)), _surface.DisplayNavigator);
            CaptureDrag(e.Pointer);
            e.Handled = true;
            return;
        }

        _preserveBaseSelections = false;

        if (e.ClickCount >= 3)
        {
            int line = text.ToPosition(textHit.Offset).Line;
            ByteOffset lineStart = text.GetLineSpan(line).Start;
            ByteOffset lineEnd = line + 1 < text.LineCount ? text.GetLineSpan(line + 1).Start : text.ByteLength;
            _dragAnchorUnitSpan = new Interval<ByteOffset>(lineStart, lineEnd);
            _dragKind = DragKind.Line;
            session.Execute(new SetSelections(SelectionSet.Single(new SelectionRange(lineStart, lineEnd))), _surface.DisplayNavigator);
            CaptureDrag(e.Pointer);
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2)
        {
            Interval<ByteOffset> wordSpan = SelectWordAt(text, textHit.Offset);
            _dragAnchorUnitSpan = wordSpan;
            _dragKind = DragKind.Word;
            session.Execute(new SetSelections(SelectionSet.Single(new SelectionRange(wordSpan.Start, wordSpan.End))), _surface.DisplayNavigator);
            CaptureDrag(e.Pointer);
            e.Handled = true;
            return;
        }

        if (shift)
        {
            SelectionRange primary = state.Selections.Primary;
            _dragAnchorOffset = primary.Anchor;
            _dragKind = DragKind.Character;
            session.Execute(
                new SetSelections(SelectionSet.Single(new SelectionRange(primary.Anchor, textHit.Offset, HeadAffinity: textHit.Affinity))),
                _surface.DisplayNavigator);
        }
        else
        {
            _dragAnchorOffset = textHit.Offset;
            _dragKind = DragKind.Character;
            session.Execute(
                new SetSelections(SelectionSet.Single(SelectionRange.Caret(textHit.Offset, headAffinity: textHit.Affinity))),
                _surface.DisplayNavigator);
        }

        CaptureDrag(e.Pointer);
        e.Handled = true;
    }

    public void OnPointerMoved(PointerEventArgs e)
    {
        Point pos = e.GetPosition(_surface);
        _lastPointerPos = pos;
        EditorHitResult hit = _surface.HitTest(pos);

        if (_dragKind == DragKind.None)
        {
            if (_surface.OwnerView is { } ownerView)
            {
                var pointerCtx = new EditorPointerContext(ownerView, _surface.Session, e, pos, hit);
                ownerView.Inputs.DispatchPointerMoved(in pointerCtx);
            }

            UpdateHoverStateAndCursor(hit);
            return;
        }

        UpdateDragSelection(pos, hit);

        bool outsideViewport = pos.Y < 0 || pos.Y > _surface.Bounds.Height || pos.X < 0 || pos.X > _surface.Bounds.Width;
        if (outsideViewport && !_autoScrollTimer.IsEnabled)
            _autoScrollTimer.Start();
        else if (!outsideViewport && _autoScrollTimer.IsEnabled)
            _autoScrollTimer.Stop();

        e.Handled = true;
    }

    public void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_dragKind != DragKind.None)
        {
            _dragKind = DragKind.None;
            _preserveBaseSelections = false;
            _autoScrollTimer.Stop();
            if (ReferenceEquals(e.Pointer.Captured, _surface))
                e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    public void CancelDrag()
    {
        _dragKind = DragKind.None;
        _preserveBaseSelections = false;
        _autoScrollTimer.Stop();
    }

    private void BeginColumnDrag(IPointer pointer, int row, int visualCol)
    {
        _columnAnchorRow = row;
        _columnAnchorVisualCol = visualCol;
        _dragKind = DragKind.Column;

        if (_surface.CurrentFrame is { } frame)
        {
            SelectionSet sels = frame.Map.BuildColumnSelections(row, visualCol, row, visualCol);
            _surface.Session.Execute(new SetSelections(sels), _surface.DisplayNavigator);
        }

        CaptureDrag(pointer);
    }

    private void UpdateDragSelection(Point pos, EditorHitResult hit)
    {
        if (!ResolveTextHitOrNearest(pos, hit, out TextHit textHit))
            return;

        EditorSession session = _surface.Session;
        Rope text = session.Current.Text;

        switch (_dragKind)
        {
            case DragKind.Character:
            {
                var activeRange = new SelectionRange(_dragAnchorOffset, textHit.Offset, HeadAffinity: textHit.Affinity);
                if (_preserveBaseSelections)
                {
                    var list = _baseMultiSelections.Ranges.ToList();
                    list.Add(activeRange);
                    session.Execute(new SetSelections(SelectionSet.Canonicalize([.. list], list.Count - 1)), _surface.DisplayNavigator);
                }
                else
                {
                    session.Execute(new SetSelections(SelectionSet.Single(activeRange)), _surface.DisplayNavigator);
                }
                break;
            }

            case DragKind.Word:
            {
                Interval<ByteOffset> targetWord = SelectWordAt(text, textHit.Offset);
                SelectionRange next = targetWord.Start >= _dragAnchorUnitSpan.Start
                    ? new SelectionRange(_dragAnchorUnitSpan.Start, targetWord.End)
                    : new SelectionRange(_dragAnchorUnitSpan.End, targetWord.Start);
                session.Execute(new SetSelections(SelectionSet.Single(next)), _surface.DisplayNavigator);
                break;
            }

            case DragKind.Line:
            {
                int targetLine = text.ToPosition(textHit.Offset).Line;
                ByteOffset lineStart = text.GetLineSpan(targetLine).Start;
                ByteOffset lineEnd = targetLine + 1 < text.LineCount ? text.GetLineSpan(targetLine + 1).Start : text.ByteLength;
                SelectionRange next = lineStart >= _dragAnchorUnitSpan.Start
                    ? new SelectionRange(_dragAnchorUnitSpan.Start, lineEnd)
                    : new SelectionRange(_dragAnchorUnitSpan.End, lineStart);
                session.Execute(new SetSelections(SelectionSet.Single(next)), _surface.DisplayNavigator);
                break;
            }

            case DragKind.Column:
            {
                if (_surface.CurrentFrame is { } frame)
                {
                    SelectionSet colSels = frame.Map.BuildColumnSelections(
                        _columnAnchorRow,
                        _columnAnchorVisualCol,
                        textHit.DisplayRow,
                        textHit.VisualColumn);
                    session.Execute(new SetSelections(colSels), _surface.DisplayNavigator);
                }
                break;
            }
        }
    }

    private void OnAutoScrollTick(object? sender, EventArgs e)
    {
        if (_dragKind == DragKind.None)
        {
            _autoScrollTimer.Stop();
            return;
        }

        double dx = 0;
        double dy = 0;
        if (_lastPointerPos.Y < 0)
            dy = Math.Max(-48.0, _lastPointerPos.Y * 0.6);
        else if (_lastPointerPos.Y > _surface.Bounds.Height)
            dy = Math.Min(48.0, (_lastPointerPos.Y - _surface.Bounds.Height) * 0.6);

        if (_lastPointerPos.X < 0)
            dx = Math.Max(-36.0, _lastPointerPos.X * 0.5);
        else if (_lastPointerPos.X > _surface.Bounds.Width)
            dx = Math.Min(36.0, (_lastPointerPos.X - _surface.Bounds.Width) * 0.5);

        if (dx != 0 || dy != 0)
        {
            _surface.Offset = new Vector(
                Math.Max(0, _surface.Offset.X + dx),
                Math.Max(0, _surface.Offset.Y + dy));
            EditorHitResult hit = _surface.HitTest(_lastPointerPos);
            UpdateDragSelection(_lastPointerPos, hit);
        }
    }

    private void UpdateHoverStateAndCursor(EditorHitResult hit)
    {
        CodeLens? nextHoveredLens = hit.Value is CodeLensHit(var lens) ? lens : null;
        _surface.SetHoveredCodeLens(nextHoveredLens);

        bool hasActiveLink = _surface.Session.Current.ActiveLink.Value is ActiveLinkSpan(var linkSpan) &&
                             hit.Value is TextHit th &&
                             linkSpan.Contains(th.Offset);

        _surface.Cursor = hit.Value is CodeLensHit or FoldBadgeHit || hasActiveLink
            ? HandCursor
            : IBeamCursor;
    }

    private void EnsureCaretInsideContextMenuClick(EditorHitResult hit)
    {
        if (hit.Value is not TextHit textHit)
            return;

        SelectionSet current = _surface.Session.Current.Selections;
        foreach (SelectionRange range in current.Ranges)
        {
            if (!range.IsCaret && range.Span.Contains(textHit.Offset))
                return;
        }

        _surface.Session.Execute(
            new SetSelections(SelectionSet.Caret(textHit.Offset, headAffinity: textHit.Affinity)),
            _surface.DisplayNavigator);
    }

    private void ShowContextMenu(EditorHitResult hit)
    {
        EditorSessionState state = _surface.Session.Current;
        bool hasSelection = state.Selections.Ranges.Any(static r => !r.IsCaret);
        bool canWrite = !state.IsReadOnly;

        var menu = new ContextMenu();
        var items = new List<object>(8);

        if (canWrite)
        {
            var cutItem = new MenuItem { Header = EditorLocalization.ContextMenuCut, InputGesture = new KeyGesture(Key.X, KeyModifiers.Control) };
            cutItem.Click += (_, _) => _ = _surface.TextInputController.CutToClipboardAsync();
            items.Add(cutItem);
        }

        var copyItem = new MenuItem { Header = EditorLocalization.ContextMenuCopy, InputGesture = new KeyGesture(Key.C, KeyModifiers.Control), IsEnabled = hasSelection || !state.Text.IsEmpty };
        copyItem.Click += (_, _) => _ = _surface.TextInputController.CopyToClipboardAsync();
        items.Add(copyItem);

        if (canWrite)
        {
            var pasteItem = new MenuItem { Header = EditorLocalization.ContextMenuPaste, InputGesture = new KeyGesture(Key.V, KeyModifiers.Control) };
            pasteItem.Click += (_, _) => _ = _surface.TextInputController.PasteFromClipboardAsync();
            items.Add(pasteItem);
        }

        items.Add(new Separator());

        var selectAllItem = new MenuItem { Header = EditorLocalization.ContextMenuSelectAll, InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) };
        selectAllItem.Click += (_, _) => _surface.Session.Execute(SelectAllText.Instance, _surface.DisplayNavigator);
        items.Add(selectAllItem);

        if (_surface.OwnerView is { ContextMenuCustomizer: { } customizer } ownerView)
        {
            IReadOnlyList<Control> extra = customizer(new EditorContextMenuContext(ownerView, _surface.Session, hit));
            if (extra.Count > 0)
            {
                items.Add(new Separator());
                foreach (Control extraItem in extra)
                    items.Add(extraItem);
            }
        }

        menu.ItemsSource = items;
        _surface.ContextMenu = menu;
        menu.Open(_surface);
    }

    private bool ResolveTextHitOrNearest(Point pos, EditorHitResult hit, out TextHit resolved)
    {
        if (hit.Value is TextHit direct)
        {
            resolved = direct;
            return true;
        }

        return _surface.TryProjectPointToText(pos, out resolved);
    }

    private void CaptureDrag(IPointer pointer)
    {
        pointer.Capture(_surface);
    }

    private static Interval<ByteOffset> SelectWordAt(Rope text, ByteOffset offset)
    {
        if (text.IsEmpty)
            return new Interval<ByteOffset>(ByteOffset.Zero, ByteOffset.Zero);

        ByteOffset clamped = new(Math.Clamp(offset.Value, 0, text.ByteLength.Value));
        ByteOffset probe = clamped < text.ByteLength ? clamped : text.PreviousGraphemeBoundary(clamped);
        ByteOffset start = TextSegmentation.Step(text, text.NextGraphemeBoundary(probe), StepDirection.Backward, TextUnit.Word);
        ByteOffset end = TextSegmentation.Step(text, start, StepDirection.Forward, TextUnit.Word);
        if (end < clamped)
        {
            start = clamped;
            end = TextSegmentation.Step(text, clamped, StepDirection.Forward, TextUnit.Word);
        }

        return new Interval<ByteOffset>(start, end);
    }
}
