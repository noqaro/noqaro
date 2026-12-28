using Avalonia.Input;

namespace Noqaro.Jewel.Controls;

public enum KbdDisplayStyle
{
    Auto,
    Symbols,
    Text,
}

public readonly record struct KbdChord(IReadOnlyList<string> Keys, string AccessibleName);

public static class KeyGestureFormatter
{
    public static IReadOnlyList<KbdChord> Format(
        KeyGesture? gesture,
        KbdDisplayStyle style = KbdDisplayStyle.Auto,
        bool? isMacOs = null)
    {
        if (gesture is null)
        {
            return [];
        }

        var macOs = isMacOs ?? OperatingSystem.IsMacOS();
        var useSymbols = ShouldUseSymbols(style, macOs);
        var keys = new List<string>(4);
        var accessible = new List<string>(4);

        var modifiers = gesture.KeyModifiers;
        if (useSymbols)
        {
            // Apple HIG modifier order: Control, Option, Shift, Command
            AppendModifier(modifiers, KeyModifiers.Control, "Ctrl", useSymbols, macOs, keys, accessible);
            AppendModifier(modifiers, KeyModifiers.Alt, "Alt", useSymbols, macOs, keys, accessible);
            AppendModifier(modifiers, KeyModifiers.Shift, "Shift", useSymbols, macOs, keys, accessible);
            AppendModifier(modifiers, KeyModifiers.Meta, "Meta", useSymbols, macOs, keys, accessible);
        }
        else
        {
            AppendModifier(modifiers, KeyModifiers.Control, "Ctrl", useSymbols, macOs, keys, accessible);
            AppendModifier(modifiers, KeyModifiers.Alt, "Alt", useSymbols, macOs, keys, accessible);
            AppendModifier(modifiers, KeyModifiers.Shift, "Shift", useSymbols, macOs, keys, accessible);
            AppendModifier(modifiers, KeyModifiers.Meta, "Meta", useSymbols, macOs, keys, accessible);
        }

        if (gesture.Key != Key.None)
        {
            var (label, name) = NormalizeToken(gesture.Key.ToString(), useSymbols, macOs);
            keys.Add(label);
            accessible.Add(name);
        }

        if (keys.Count == 0)
        {
            return [];
        }

        return [new KbdChord(keys, string.Join(" + ", accessible))];
    }

    public static IReadOnlyList<KbdChord> Parse(
        string? text,
        KbdDisplayStyle style = KbdDisplayStyle.Auto,
        bool? isMacOs = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var macOs = isMacOs ?? OperatingSystem.IsMacOS();
        var useSymbols = ShouldUseSymbols(style, macOs);
        var rawChords = SplitChords(text);
        var result = new List<KbdChord>(rawChords.Count);

        foreach (var rawChord in rawChords)
        {
            var rawTokens = SplitKeys(rawChord);
            if (rawTokens.Count == 0)
            {
                continue;
            }

            var keys = new List<string>(rawTokens.Count);
            var accessible = new List<string>(rawTokens.Count);

            foreach (var rawToken in rawTokens)
            {
                var (label, name) = NormalizeToken(rawToken, useSymbols, macOs);
                keys.Add(label);
                accessible.Add(name);
            }

            if (keys.Count > 0)
            {
                result.Add(new KbdChord(keys, string.Join(" + ", accessible)));
            }
        }

        return result;
    }

    public static string BuildAccessibleName(IReadOnlyList<KbdChord> chords)
    {
        if (chords.Count == 0)
        {
            return string.Empty;
        }

        if (chords.Count == 1)
        {
            return chords[0].AccessibleName;
        }

        return string.Join(", ", chords.Select(static c => c.AccessibleName));
    }

    private static bool ShouldUseSymbols(KbdDisplayStyle style, bool isMacOs) =>
        style switch
        {
            KbdDisplayStyle.Symbols => true,
            KbdDisplayStyle.Text => false,
            _ => isMacOs,
        };

    private static void AppendModifier(
        KeyModifiers modifiers,
        KeyModifiers flag,
        string token,
        bool useSymbols,
        bool isMacOs,
        List<string> keys,
        List<string> accessible)
    {
        if (!modifiers.HasFlag(flag))
        {
            return;
        }

        var (label, name) = NormalizeToken(token, useSymbols, isMacOs);
        keys.Add(label);
        accessible.Add(name);
    }

    private static List<string> SplitChords(string text)
    {
        var trimmed = text.Trim();
        if (trimmed == ",")
        {
            return [","];
        }

        var chords = new List<string>(2);
        var start = 0;

        for (var i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] != ',')
            {
                continue;
            }

            // Treat a comma directly following '+' (e.g. "Ctrl+,") as the comma key, not a chord boundary.
            if (PrecededByPlus(trimmed, i))
            {
                continue;
            }

            var segment = trimmed[start..i].Trim();
            if (segment.Length > 0)
            {
                chords.Add(segment);
            }

            start = i + 1;
        }

        var tail = trimmed[start..].Trim();
        if (tail.Length > 0)
        {
            chords.Add(tail);
        }

        return chords;
    }

    private static List<string> SplitKeys(string chord)
    {
        var trimmed = chord.Trim();
        if (trimmed == "+")
        {
            return ["+"];
        }

        var tokens = new List<string>(4);
        var start = 0;

        for (var i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] != '+')
            {
                continue;
            }

            // Treat a '+' directly following another '+' (e.g. "Ctrl++") as the plus key.
            if (i > start)
            {
                var segment = trimmed[start..i].Trim();
                if (segment.Length > 0)
                {
                    tokens.Add(segment);
                }

                start = i + 1;
            }
            else if (i == trimmed.Length - 1)
            {
                tokens.Add("+");
                start = i + 1;
            }
        }

        if (start < trimmed.Length)
        {
            var tail = trimmed[start..].Trim();
            if (tail.Length > 0)
            {
                tokens.Add(tail);
            }
        }

        return tokens;
    }

    private static bool PrecededByPlus(string text, int index)
    {
        for (var j = index - 1; j >= 0; j--)
        {
            if (char.IsWhiteSpace(text[j]))
            {
                continue;
            }

            return text[j] == '+';
        }

        return false;
    }

    private static (string Label, string AccessibleName) NormalizeToken(string raw, bool useSymbols, bool isMacOs)
    {
        var token = raw.Trim();
        if (token.Length == 0)
        {
            return (string.Empty, string.Empty);
        }

        if (token.Equals("Primary", StringComparison.OrdinalIgnoreCase)
            || token.Equals("CmdOrCtrl", StringComparison.OrdinalIgnoreCase)
            || token.Equals("Accel", StringComparison.OrdinalIgnoreCase))
        {
            token = isMacOs ? "Cmd" : "Ctrl";
        }

        if (token.Length == 1 && char.IsAsciiLetter(token[0]))
        {
            var upper = char.ToUpperInvariant(token[0]).ToString();
            return (upper, upper);
        }

        if (token.Length == 2 && (token[0] == 'D' || token[0] == 'd') && char.IsAsciiDigit(token[1]))
        {
            var digit = token[1].ToString();
            return (digit, digit);
        }

        if (token.StartsWith("NumPad", StringComparison.OrdinalIgnoreCase)
            && token.Length == 7
            && char.IsAsciiDigit(token[6]))
        {
            var digit = token[6];
            return ($"Num {digit}", $"NumPad {digit}");
        }

        return token.ToUpperInvariant() switch
        {
            "CTRL" or "CONTROL" => (useSymbols ? "⌃" : "Ctrl", "Control"),
            "CMD" or "COMMAND" => (useSymbols ? "⌘" : "Cmd", "Command"),
            "META" => (useSymbols ? "⌘" : (isMacOs ? "Cmd" : "Win"), isMacOs ? "Command" : "Meta"),
            "WIN" or "WINDOWS" => (useSymbols ? "⌘" : "Win", "Windows"),
            "SUPER" => ("Super", "Super"),
            "ALT" or "OPTION" or "OPT" => (useSymbols ? "⌥" : (isMacOs ? "Option" : "Alt"), isMacOs ? "Option" : "Alt"),
            "SHIFT" => (useSymbols ? "⇧" : "Shift", "Shift"),
            "ESC" or "ESCAPE" => ("Esc", "Escape"),
            "ENTER" or "RETURN" => (useSymbols ? "↵" : "Enter", "Enter"),
            "BACK" or "BACKSPACE" => (useSymbols ? "⌫" : "Backspace", "Backspace"),
            "DEL" or "DELETE" => (useSymbols ? "⌦" : "Del", "Delete"),
            "TAB" => (useSymbols ? "⇥" : "Tab", "Tab"),
            "SPACE" => ("Space", "Space"),
            "UP" => ("↑", "Up"),
            "DOWN" => ("↓", "Down"),
            "LEFT" => ("←", "Left"),
            "RIGHT" => ("→", "Right"),
            "HOME" => ("Home", "Home"),
            "END" => ("End", "End"),
            "PAGEUP" or "PGUP" or "PRIOR" => ("PgUp", "Page Up"),
            "PAGEDOWN" or "PGDN" or "NEXT" => ("PgDn", "Page Down"),
            "INSERT" or "INS" => ("Ins", "Insert"),
            "OEMPLUS" or "ADD" or "+" => ("+", "Plus"),
            "OEMMINUS" or "SUBTRACT" or "-" => ("-", "Minus"),
            "OEMCOMMA" or "," => (",", "Comma"),
            "OEMPERIOD" or "." => (".", "Period"),
            "OEMQUESTION" or "DIVIDE" or "/" => ("/", "Slash"),
            "OEMTILDE" or "`" => ("`", "Backtick"),
            "OEMOPENBRACKETS" or "[" => ("[", "Left Bracket"),
            "OEMCLOSEBRACKETS" or "]" => ("]", "Right Bracket"),
            "OEMPIPE" or "\\" => ("\\", "Backslash"),
            "OEMSEMICOLON" or ";" => (";", "Semicolon"),
            "OEMQUOTES" or "'" => ("'", "Quote"),
            "MULTIPLY" => ("*", "Multiply"),
            _ => (token, token),
        };
    }
}
