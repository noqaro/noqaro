using System.Collections.Frozen;
using Avalonia.Input;
using Noqaro.Text;

namespace Noqaro.Controls.Editor;

public readonly record struct KeyChord(Key Key, KeyModifiers Modifiers = KeyModifiers.None);

public sealed record KeyIgnored
{
    public static KeyIgnored Instance { get; } = new();
}

public sealed record KeyExecuteCommand(EditorCommand Command);
public sealed record KeyOpenSearch(bool ExpandReplace = false);

public sealed record KeyCopy
{
    public static KeyCopy Instance { get; } = new();
}

public sealed record KeyCut
{
    public static KeyCut Instance { get; } = new();
}

public sealed record KeyPaste
{
    public static KeyPaste Instance { get; } = new();
}

public sealed record KeyEscape
{
    public static KeyEscape Instance { get; } = new();
}

public sealed record KeyToggleFold
{
    public static KeyToggleFold Instance { get; } = new();
}

public sealed record KeyFoldAll
{
    public static KeyFoldAll Instance { get; } = new();
}

public sealed record KeyUnfoldAll
{
    public static KeyUnfoldAll Instance { get; } = new();
}

public union KeyBindingResult(
    KeyIgnored,
    KeyExecuteCommand,
    KeyOpenSearch,
    KeyCopy,
    KeyCut,
    KeyPaste,
    KeyEscape,
    KeyToggleFold,
    KeyFoldAll,
    KeyUnfoldAll) : IEquatable<KeyBindingResult>
{
    public static KeyBindingResult Ignored => KeyIgnored.Instance;
    public bool Equals(KeyBindingResult other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is KeyBindingResult other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(KeyBindingResult left, KeyBindingResult right) => left.Equals(right);
    public static bool operator !=(KeyBindingResult left, KeyBindingResult right) => !left.Equals(right);
}

/// <summary>
/// Immutable keybinding map from keyboard chords to editor actions.
/// </summary>
public sealed class KeyMap
{
    private readonly FrozenDictionary<KeyChord, KeyBindingResult> _bindings;

    private KeyMap(FrozenDictionary<KeyChord, KeyBindingResult> bindings)
    {
        _bindings = bindings;
    }

    public static KeyMap Empty { get; } = new(FrozenDictionary<KeyChord, KeyBindingResult>.Empty);
    public static KeyMap Primitives { get; } = BuildPrimitives();
    public static KeyMap Default { get; } = BuildDefault();

    public KeyBindingResult Resolve(KeyChord chord) =>
        _bindings.TryGetValue(chord, out KeyBindingResult result) ? result : KeyBindingResult.Ignored;

    public KeyBindingResult Resolve(Key key, KeyModifiers modifiers)
    {
        KeyModifiers normalized = modifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta);
        return Resolve(new KeyChord(key, normalized));
    }

    public KeyMap WithBinding(KeyChord chord, KeyBindingResult action)
    {
        var copy = new Dictionary<KeyChord, KeyBindingResult>(_bindings)
        {
            [chord] = action
        };
        return new KeyMap(copy.ToFrozenDictionary());
    }

    public KeyMap WithoutBinding(KeyChord chord)
    {
        if (!_bindings.ContainsKey(chord))
            return this;

        var copy = new Dictionary<KeyChord, KeyBindingResult>(_bindings);
        copy.Remove(chord);
        return new KeyMap(copy.ToFrozenDictionary());
    }

    private static Dictionary<KeyChord, KeyBindingResult> CreatePrimitiveEntries()
    {
        static KeyBindingResult Cmd(EditorCommand command) => new KeyExecuteCommand(command);

        return new Dictionary<KeyChord, KeyBindingResult>(64)
        {
            [new(Key.Left)] = Cmd(new MoveCaret(TextMotion.GraphemeLeft)),
            [new(Key.Right)] = Cmd(new MoveCaret(TextMotion.GraphemeRight)),
            [new(Key.Left, KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.GraphemeLeft, SelectionMode.Extend)),
            [new(Key.Right, KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.GraphemeRight, SelectionMode.Extend)),
            [new(Key.Left, KeyModifiers.Control)] = Cmd(new MoveCaret(TextMotion.WordLeft)),
            [new(Key.Right, KeyModifiers.Control)] = Cmd(new MoveCaret(TextMotion.WordRight)),
            [new(Key.Left, KeyModifiers.Control | KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.WordLeft, SelectionMode.Extend)),
            [new(Key.Right, KeyModifiers.Control | KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.WordRight, SelectionMode.Extend)),

            [new(Key.Up)] = Cmd(new MoveCaret(TextMotion.LineUp)),
            [new(Key.Down)] = Cmd(new MoveCaret(TextMotion.LineDown)),
            [new(Key.Up, KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.LineUp, SelectionMode.Extend)),
            [new(Key.Down, KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.LineDown, SelectionMode.Extend)),
            [new(Key.PageUp)] = Cmd(new MoveCaret(TextMotion.PageUp())),
            [new(Key.PageDown)] = Cmd(new MoveCaret(TextMotion.PageDown())),
            [new(Key.PageUp, KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.PageUp(), SelectionMode.Extend)),
            [new(Key.PageDown, KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.PageDown(), SelectionMode.Extend)),

            [new(Key.Home)] = Cmd(new MoveCaret(TextMotion.LineStart)),
            [new(Key.End)] = Cmd(new MoveCaret(TextMotion.LineEnd)),
            [new(Key.Home, KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.LineStart, SelectionMode.Extend)),
            [new(Key.End, KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.LineEnd, SelectionMode.Extend)),
            [new(Key.Home, KeyModifiers.Control)] = Cmd(new MoveCaret(TextMotion.DocumentStart)),
            [new(Key.End, KeyModifiers.Control)] = Cmd(new MoveCaret(TextMotion.DocumentEnd)),
            [new(Key.Home, KeyModifiers.Control | KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.DocumentStart, SelectionMode.Extend)),
            [new(Key.End, KeyModifiers.Control | KeyModifiers.Shift)] = Cmd(new MoveCaret(TextMotion.DocumentEnd, SelectionMode.Extend)),

            [new(Key.Back)] = Cmd(new DeleteMotion(TextMotion.GraphemeLeft)),
            [new(Key.Back, KeyModifiers.Shift)] = Cmd(new DeleteMotion(TextMotion.GraphemeLeft)),
            [new(Key.Delete)] = Cmd(new DeleteMotion(TextMotion.GraphemeRight)),
            [new(Key.Back, KeyModifiers.Control)] = Cmd(new DeleteMotion(TextMotion.WordLeft)),
            [new(Key.Delete, KeyModifiers.Control)] = Cmd(new DeleteMotion(TextMotion.WordRight)),
            [new(Key.Return)] = Cmd(InsertNewline.Instance),
            [new(Key.Return, KeyModifiers.Shift)] = Cmd(InsertNewline.Instance),
            [new(Key.Tab)] = Cmd(new IndentSelection(StepDirection.Forward)),
            [new(Key.Tab, KeyModifiers.Shift)] = Cmd(new IndentSelection(StepDirection.Backward)),

            [new(Key.A, KeyModifiers.Control)] = Cmd(SelectAllText.Instance),
            [new(Key.Z, KeyModifiers.Control)] = Cmd(UndoEdit.Instance),
            [new(Key.Y, KeyModifiers.Control)] = Cmd(RedoEdit.Instance),
            [new(Key.Z, KeyModifiers.Control | KeyModifiers.Shift)] = Cmd(RedoEdit.Instance),
            [new(Key.C, KeyModifiers.Control)] = KeyCopy.Instance,
            [new(Key.Insert, KeyModifiers.Control)] = KeyCopy.Instance,
            [new(Key.X, KeyModifiers.Control)] = KeyCut.Instance,
            [new(Key.Delete, KeyModifiers.Shift)] = KeyCut.Instance,
            [new(Key.V, KeyModifiers.Control)] = KeyPaste.Instance,
            [new(Key.Insert, KeyModifiers.Shift)] = KeyPaste.Instance,
            [new(Key.Escape)] = KeyEscape.Instance
        };
    }

    private static KeyMap BuildPrimitives() =>
        new(CreatePrimitiveEntries().ToFrozenDictionary());

    private static KeyMap BuildDefault()
    {
        static KeyBindingResult Cmd(EditorCommand command) => new KeyExecuteCommand(command);

        Dictionary<KeyChord, KeyBindingResult> map = CreatePrimitiveEntries();

        map[new(Key.F, KeyModifiers.Control)] = new KeyOpenSearch(ExpandReplace: false);
        map[new(Key.H, KeyModifiers.Control)] = new KeyOpenSearch(ExpandReplace: true);

        map[new(Key.D, KeyModifiers.Control)] = Cmd(SelectNextOccurrence.Instance);
        map[new(Key.Up, KeyModifiers.Control | KeyModifiers.Alt)] = Cmd(new AddCaretVertical(VerticalDirection.Up));
        map[new(Key.Down, KeyModifiers.Control | KeyModifiers.Alt)] = Cmd(new AddCaretVertical(VerticalDirection.Down));
        map[new(Key.Up, KeyModifiers.Alt)] = Cmd(new MoveSelectedLines(VerticalDirection.Up));
        map[new(Key.Down, KeyModifiers.Alt)] = Cmd(new MoveSelectedLines(VerticalDirection.Down));
        map[new(Key.Up, KeyModifiers.Shift | KeyModifiers.Alt)] = Cmd(new DuplicateLines(VerticalDirection.Up));
        map[new(Key.Down, KeyModifiers.Shift | KeyModifiers.Alt)] = Cmd(new DuplicateLines(VerticalDirection.Down));
        map[new(Key.K, KeyModifiers.Control | KeyModifiers.Shift)] = Cmd(DeleteLines.Instance);
        map[new(Key.Return, KeyModifiers.Control)] = Cmd(new InsertLineBoundary(VerticalDirection.Down));
        map[new(Key.Return, KeyModifiers.Control | KeyModifiers.Shift)] = Cmd(new InsertLineBoundary(VerticalDirection.Up));
        map[new(Key.J, KeyModifiers.Control)] = Cmd(JoinLines.Instance);
        map[new(Key.OemQuestion, KeyModifiers.Control)] = Cmd(new ToggleLineComment());
        map[new(Key.Divide, KeyModifiers.Control)] = Cmd(new ToggleLineComment());

        map[new(Key.OemOpenBrackets, KeyModifiers.Control | KeyModifiers.Shift)] = KeyToggleFold.Instance;
        map[new(Key.OemCloseBrackets, KeyModifiers.Control | KeyModifiers.Shift)] = KeyToggleFold.Instance;

        return new KeyMap(map.ToFrozenDictionary());
    }
}
