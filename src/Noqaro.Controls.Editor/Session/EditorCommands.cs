using System.Collections.Immutable;
using Generator.Equals;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

public sealed record NoComposition
{
    public static NoComposition Instance { get; } = new();
}

[Equatable]
public sealed partial record ActiveComposition(
    Rope PreeditText,
    int CaretByteOffset);

public union CompositionOverlay(NoComposition, ActiveComposition) : IEquatable<CompositionOverlay>
{
    public static CompositionOverlay None => NoComposition.Instance;
    public bool IsActive => Value is ActiveComposition { PreeditText.IsEmpty: false };
    public bool Equals(CompositionOverlay other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is CompositionOverlay other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(CompositionOverlay left, CompositionOverlay right) => left.Equals(right);
    public static bool operator !=(CompositionOverlay left, CompositionOverlay right) => !left.Equals(right);
}

public sealed record NoActiveLink
{
    public static NoActiveLink Instance { get; } = new();
}

public sealed record ActiveLinkSpan(Interval<ByteOffset> Span);

public union ActiveLinkState(NoActiveLink, ActiveLinkSpan) : IEquatable<ActiveLinkState>
{
    public static ActiveLinkState None => NoActiveLink.Instance;
    public bool Equals(ActiveLinkState other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is ActiveLinkState other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(ActiveLinkState left, ActiveLinkState right) => left.Equals(right);
    public static bool operator !=(ActiveLinkState left, ActiveLinkState right) => !left.Equals(right);
}

public sealed record TextEditingOptions(
    int TabSize = 4,
    bool InsertSpaces = true,
    bool AutoClosePairs = true,
    bool AutoSurroundSelection = true,
    bool SmartEnter = true,
    string LineCommentPrefix = "//",
    string AutoClosingPairs = "()[]{}\"\"''``",
    string IndentBlockPairs = "{}[]()")
{
    public static TextEditingOptions Default { get; } = new();
    public static TextEditingOptions PlainText { get; } = new(AutoClosePairs: false, SmartEnter: false, LineCommentPrefix: string.Empty);
}

public readonly record struct VisualCaret(
    ByteOffset Offset,
    int GoalColumn = SelectionRange.NoGoalColumn,
    Affinity HeadAffinity = Affinity.Forward);

public interface IDisplayNavigator
{
    VisualCaret StepVertical(Rope text, SelectionRange range, int visualLineDelta);
    VisualCaret StepLineBoundary(Rope text, ByteOffset head, Affinity headAffinity, StepDirection direction);
}

public sealed class LogicalDisplayNavigator : IDisplayNavigator
{
    public static LogicalDisplayNavigator Instance { get; } = new();

    private LogicalDisplayNavigator() { }

    public VisualCaret StepVertical(Rope text, SelectionRange range, int visualLineDelta)
    {
        TextPosition headPos = text.ToPosition(range.Head);
        int goalCol = range.HasGoalColumn ? range.GoalColumn : headPos.Column;
        int rawTargetLine = headPos.Line + visualLineDelta;

        if (visualLineDelta < 0 && rawTargetLine < 0)
            return new VisualCaret(ByteOffset.Zero, goalCol);
        if (visualLineDelta > 0 && rawTargetLine >= text.LineCount)
            return new VisualCaret(text.ByteLength, goalCol);

        int clampedLine = Math.Clamp(rawTargetLine, 0, text.LineCount - 1);
        ByteOffset targetOffset = text.ToByteOffset(new TextPosition(clampedLine, goalCol));
        return new VisualCaret(targetOffset, goalCol);
    }

    public VisualCaret StepLineBoundary(Rope text, ByteOffset head, Affinity headAffinity, StepDirection direction) =>
        new(TextSegmentation.Step(text, head, direction, TextUnit.LineBoundary));
}

public sealed record MoveCaret(TextMotion Motion, SelectionMode Mode = SelectionMode.Collapse);
public sealed record DeleteMotion(TextMotion Motion);
public sealed record CutLineOrSelection
{
    public static CutLineOrSelection Instance { get; } = new();
}
public sealed record InsertText(Rope Text);
public sealed record PasteText(Rope Text, bool IsWholeLine = false);
public sealed record ApplyChangeSet(ChangeSet Changes, SelectionSet? AfterSelections = null);
public sealed record ReplaceAnchored(AnchoredInterval Target, Rope Replacement, SelectionSet? AfterSelections = null);
public sealed record InsertNewline
{
    public static InsertNewline Instance { get; } = new();
}
public sealed record IndentSelection(StepDirection Direction);
public sealed record SetSelections(SelectionSet Selections);
public sealed record SelectAllText
{
    public static SelectAllText Instance { get; } = new();
}
public sealed record AddCaretVertical(VerticalDirection Direction);
public sealed record SelectNextOccurrence
{
    public static SelectNextOccurrence Instance { get; } = new();
}
public sealed record ToggleLineComment(string LinePrefix = "");
public sealed record MoveSelectedLines(VerticalDirection Direction);
public sealed record DuplicateLines(VerticalDirection Direction);
public sealed record DeleteLines
{
    public static DeleteLines Instance { get; } = new();
}
public sealed record InsertLineBoundary(VerticalDirection Direction);
public sealed record JoinLines
{
    public static JoinLines Instance { get; } = new();
}
public sealed record SetComposition(CompositionOverlay Composition);
public sealed record CommitComposition(Rope CommittedText);
public sealed record UndoEdit
{
    public static UndoEdit Instance { get; } = new();
}
public sealed record RedoEdit
{
    public static RedoEdit Instance { get; } = new();
}

public union EditorCommand(
    MoveCaret,
    DeleteMotion,
    CutLineOrSelection,
    InsertText,
    PasteText,
    ApplyChangeSet,
    ReplaceAnchored,
    InsertNewline,
    IndentSelection,
    SetSelections,
    SelectAllText,
    AddCaretVertical,
    SelectNextOccurrence,
    ToggleLineComment,
    MoveSelectedLines,
    DuplicateLines,
    DeleteLines,
    InsertLineBoundary,
    JoinLines,
    SetComposition,
    CommitComposition,
    UndoEdit,
    RedoEdit) : IEquatable<EditorCommand>
{
    public bool Equals(EditorCommand other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is EditorCommand other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(EditorCommand left, EditorCommand right) => left.Equals(right);
    public static bool operator !=(EditorCommand left, EditorCommand right) => !left.Equals(right);
}

public sealed record DispatchNoOp
{
    public static DispatchNoOp Instance { get; } = new();
}
public sealed record DispatchApplied
{
    public static DispatchApplied Instance { get; } = new();
}
public sealed record DispatchReplaced(int Count);
public sealed record DispatchRejectedReadOnly
{
    public static DispatchRejectedReadOnly Instance { get; } = new();
}

public union EditorDispatchResult(
    DispatchNoOp,
    DispatchApplied,
    DispatchReplaced,
    DispatchRejectedReadOnly) : IEquatable<EditorDispatchResult>
{
    public bool Equals(EditorDispatchResult other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is EditorDispatchResult other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(EditorDispatchResult left, EditorDispatchResult right) => left.Equals(right);
    public static bool operator !=(EditorDispatchResult left, EditorDispatchResult right) => !left.Equals(right);
}

public sealed record RevealPrimaryCaretEffect
{
    public static RevealPrimaryCaretEffect Instance { get; } = new();
}
public sealed record RevealByteSpanEffect(Interval<ByteOffset> Span);
public sealed record FocusSearchInputEffect
{
    public static FocusSearchInputEffect Instance { get; } = new();
}
public sealed record FocusEditorSurfaceEffect
{
    public static FocusEditorSurfaceEffect Instance { get; } = new();
}

public union EditorUiEffect(
    RevealPrimaryCaretEffect,
    RevealByteSpanEffect,
    FocusSearchInputEffect,
    FocusEditorSurfaceEffect) : IEquatable<EditorUiEffect>
{
    public bool Equals(EditorUiEffect other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is EditorUiEffect other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(EditorUiEffect left, EditorUiEffect right) => left.Equals(right);
    public static bool operator !=(EditorUiEffect left, EditorUiEffect right) => !left.Equals(right);
}
