using Avalonia.Input;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Features.Keyboard;

internal static class AvaloniaKeyMapper
{
    internal static bool TryToChord(KeyEventArgs e, out KeyChord chord)
    {
        var modifiers = ToInputModifiers(e.KeyModifiers);
        var key = e.Key;
        if (key == Key.None && e.PhysicalKey != PhysicalKey.None)
            key = e.PhysicalKey.ToQwertyKey();

        if (!TryToInputKey(key, out var inputKey))
        {
            chord = default;
            return false;
        }

        chord = new KeyChord(modifiers, inputKey);
        return chord.IsValid;
    }

    internal static InputModifiers ToInputModifiers(KeyModifiers modifiers)
    {
        var result = InputModifiers.None;
        if (modifiers.HasFlag(KeyModifiers.Control)) result |= InputModifiers.Control;
        if (modifiers.HasFlag(KeyModifiers.Alt)) result |= InputModifiers.Alt;
        if (modifiers.HasFlag(KeyModifiers.Shift)) result |= InputModifiers.Shift;
        if (modifiers.HasFlag(KeyModifiers.Meta)) result |= InputModifiers.Meta;
        return result;
    }

    internal static KeyModifiers ToAvaloniaModifiers(InputModifiers modifiers)
    {
        var result = KeyModifiers.None;
        if (modifiers.HasFlag(InputModifiers.Control)) result |= KeyModifiers.Control;
        if (modifiers.HasFlag(InputModifiers.Alt)) result |= KeyModifiers.Alt;
        if (modifiers.HasFlag(InputModifiers.Shift)) result |= KeyModifiers.Shift;
        if (modifiers.HasFlag(InputModifiers.Meta)) result |= KeyModifiers.Meta;
        return result;
    }

    internal static bool TryToInputKey(Key key, out InputKey inputKey)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            inputKey = (InputKey)((int)InputKey.A + (key - Key.A));
            return true;
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            inputKey = (InputKey)((int)InputKey.D0 + (key - Key.D0));
            return true;
        }

        if (key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            inputKey = (InputKey)((int)InputKey.D0 + (key - Key.NumPad0));
            return true;
        }

        if (key is >= Key.F1 and <= Key.F12)
        {
            inputKey = (InputKey)((int)InputKey.F1 + (key - Key.F1));
            return true;
        }

        inputKey = key switch
        {
            Key.Tab => InputKey.Tab,
            Key.Enter => InputKey.Enter,
            Key.Space => InputKey.Space,
            Key.Back => InputKey.Backspace,
            Key.Delete => InputKey.Delete,
            Key.Escape => InputKey.Escape,
            Key.Left => InputKey.Left,
            Key.Right => InputKey.Right,
            Key.Up => InputKey.Up,
            Key.Down => InputKey.Down,
            Key.Home => InputKey.Home,
            Key.End => InputKey.End,
            Key.PageUp => InputKey.PageUp,
            Key.PageDown => InputKey.PageDown,
            Key.Insert => InputKey.Insert,
            Key.OemComma => InputKey.Comma,
            Key.OemPeriod => InputKey.Period,
            Key.OemQuestion or Key.Divide => InputKey.Slash,
            Key.OemPipe or Key.OemBackslash => InputKey.Backslash,
            Key.OemSemicolon => InputKey.Semicolon,
            Key.OemQuotes => InputKey.Quote,
            Key.OemMinus or Key.Subtract => InputKey.Minus,
            Key.OemPlus or Key.Add => InputKey.Plus,
            Key.OemOpenBrackets => InputKey.OpenBracket,
            Key.OemCloseBrackets => InputKey.CloseBracket,
            Key.OemTilde => InputKey.Grave,
            _ => InputKey.None
        };

        return inputKey != InputKey.None;
    }

    internal static Key ToAvaloniaKey(InputKey key) => key switch
    {
        >= InputKey.A and <= InputKey.Z => (Key)((int)Key.A + (key - InputKey.A)),
        >= InputKey.D0 and <= InputKey.D9 => (Key)((int)Key.D0 + (key - InputKey.D0)),
        >= InputKey.F1 and <= InputKey.F12 => (Key)((int)Key.F1 + (key - InputKey.F1)),
        InputKey.Tab => Key.Tab,
        InputKey.Enter => Key.Enter,
        InputKey.Space => Key.Space,
        InputKey.Backspace => Key.Back,
        InputKey.Delete => Key.Delete,
        InputKey.Escape => Key.Escape,
        InputKey.Left => Key.Left,
        InputKey.Right => Key.Right,
        InputKey.Up => Key.Up,
        InputKey.Down => Key.Down,
        InputKey.Home => Key.Home,
        InputKey.End => Key.End,
        InputKey.PageUp => Key.PageUp,
        InputKey.PageDown => Key.PageDown,
        InputKey.Insert => Key.Insert,
        InputKey.Comma => Key.OemComma,
        InputKey.Period => Key.OemPeriod,
        InputKey.Slash => Key.OemQuestion,
        InputKey.Backslash => Key.OemPipe,
        InputKey.Semicolon => Key.OemSemicolon,
        InputKey.Quote => Key.OemQuotes,
        InputKey.Minus => Key.OemMinus,
        InputKey.Plus => Key.OemPlus,
        InputKey.OpenBracket => Key.OemOpenBrackets,
        InputKey.CloseBracket => Key.OemCloseBrackets,
        InputKey.Grave => Key.OemTilde,
        _ => Key.None
    };

    internal static bool TryToKeyGesture(KeySequence sequence, out KeyGesture? gesture)
    {
        if (sequence.Second.HasValue)
        {
            gesture = null;
            return false;
        }

        var key = ToAvaloniaKey(sequence.First.Key);
        if (key == Key.None)
        {
            gesture = null;
            return false;
        }

        gesture = new KeyGesture(key, ToAvaloniaModifiers(sequence.First.Modifiers));
        return true;
    }
}
