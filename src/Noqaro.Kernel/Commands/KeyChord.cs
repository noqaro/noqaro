using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;

namespace Noqaro.Kernel.Commands;

internal sealed class KeyChordJsonConverter : JsonConverter<KeyChord>
{
    public override KeyChord Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String || !KeyChord.TryParse(reader.GetString(), out var chord))
            throw new JsonException("Expected valid key chord string.");
        return chord;
    }

    public override void Write(Utf8JsonWriter writer, KeyChord value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Format());
}

internal sealed class KeySequenceJsonConverter : JsonConverter<KeySequence>
{
    public override KeySequence Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String || !KeySequence.TryParse(reader.GetString(), out var seq))
            throw new JsonException("Expected valid key sequence string.");
        return seq;
    }

    public override void Write(Utf8JsonWriter writer, KeySequence value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Format());
}

[Flags]
public enum InputModifiers
{
    None = 0,
    Control = 1 << 0,
    Alt = 1 << 1,
    Shift = 1 << 2,
    Meta = 1 << 3
}

public enum InputKey
{
    None = 0,
    A, B, C, D, E, F, G, H, I, J, K, L, M,
    N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    Tab, Enter, Space, Backspace, Delete, Escape,
    Left, Right, Up, Down, Home, End, PageUp, PageDown, Insert,
    Comma, Period, Slash, Backslash, Semicolon, Quote, Minus, Plus, OpenBracket, CloseBracket, Grave
}

[JsonConverter(typeof(KeyChordJsonConverter))]
public readonly record struct KeyChord(InputModifiers Modifiers, InputKey Key)
{
    public bool IsValid =>
        (Modifiers & ~(InputModifiers.Control | InputModifiers.Alt | InputModifiers.Shift | InputModifiers.Meta)) == 0 &&
        Enum.IsDefined(Key) && Key != InputKey.None;

    public static bool TryParse([NotNullWhen(true)] string? text, out KeyChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return false;

        var modifiers = InputModifiers.None;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToUpperInvariant())
            {
                case "CTRL" or "CONTROL":
                    modifiers |= InputModifiers.Control;
                    break;
                case "ALT":
                    modifiers |= InputModifiers.Alt;
                    break;
                case "SHIFT":
                    modifiers |= InputModifiers.Shift;
                    break;
                case "META" or "CMD" or "WIN" or "SUPER":
                    modifiers |= InputModifiers.Meta;
                    break;
                default:
                    return false;
            }
        }

        if (!TryParseKey(parts[^1], out var key))
            return false;

        chord = new KeyChord(modifiers, key);
        return chord.IsValid;
    }

    public string Format()
    {
        var tokens = new List<string>(5);
        if (Modifiers.HasFlag(InputModifiers.Control)) tokens.Add("Ctrl");
        if (Modifiers.HasFlag(InputModifiers.Alt)) tokens.Add("Alt");
        if (Modifiers.HasFlag(InputModifiers.Shift)) tokens.Add("Shift");
        if (Modifiers.HasFlag(InputModifiers.Meta)) tokens.Add("Meta");
        tokens.Add(FormatKey(Key));
        return string.Join('+', tokens);
    }

    public override string ToString() => IsValid ? Format() : string.Empty;

    private static bool TryParseKey(string token, out InputKey key)
    {
        if (token.Length == 1)
        {
            var ch = char.ToUpperInvariant(token[0]);
            if (ch is >= 'A' and <= 'Z')
            {
                key = (InputKey)((int)InputKey.A + (ch - 'A'));
                return true;
            }
            if (ch is >= '0' and <= '9')
            {
                key = (InputKey)((int)InputKey.D0 + (ch - '0'));
                return true;
            }
        }

        key = token.ToUpperInvariant() switch
        {
            "ESC" or "ESCAPE" => InputKey.Escape,
            "RETURN" or "ENTER" => InputKey.Enter,
            "BACK" or "BACKSPACE" => InputKey.Backspace,
            "DEL" or "DELETE" => InputKey.Delete,
            "PGUP" or "PAGEUP" => InputKey.PageUp,
            "PGDN" or "PAGEDOWN" => InputKey.PageDown,
            "," or "COMMA" => InputKey.Comma,
            "." or "PERIOD" => InputKey.Period,
            "/" or "SLASH" => InputKey.Slash,
            "\\" or "BACKSLASH" => InputKey.Backslash,
            ";" or "SEMICOLON" => InputKey.Semicolon,
            "'" or "QUOTE" => InputKey.Quote,
            "-" or "MINUS" => InputKey.Minus,
            "+" or "PLUS" => InputKey.Plus,
            "[" or "OPENBRACKET" => InputKey.OpenBracket,
            "]" or "CLOSEBRACKET" => InputKey.CloseBracket,
            "`" or "GRAVE" => InputKey.Grave,
            _ => Enum.TryParse<InputKey>(token, ignoreCase: true, out var parsed) ? parsed : InputKey.None
        };
        return key != InputKey.None;
    }

    private static string FormatKey(InputKey key) => key switch
    {
        >= InputKey.D0 and <= InputKey.D9 => ((char)('0' + (key - InputKey.D0))).ToString(),
        InputKey.Comma => ",",
        InputKey.Period => ".",
        InputKey.Slash => "/",
        InputKey.Backslash => "\\",
        InputKey.Semicolon => ";",
        InputKey.Quote => "'",
        InputKey.Minus => "-",
        InputKey.Plus => "+",
        InputKey.OpenBracket => "[",
        InputKey.CloseBracket => "]",
        InputKey.Grave => "`",
        _ => key.ToString()
    };
}

[JsonConverter(typeof(KeySequenceJsonConverter))]
public readonly record struct KeySequence(KeyChord First, KeyChord? Second = null)
{
    public bool IsValid => First.IsValid && (Second is null || Second.Value.IsValid);

    public static bool TryParse([NotNullWhen(true)] string? text, out KeySequence sequence)
    {
        sequence = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 1 && KeyChord.TryParse(parts[0], out var first))
        {
            sequence = new KeySequence(first);
            return true;
        }

        if (parts.Length == 2 &&
            KeyChord.TryParse(parts[0], out var chord1) &&
            KeyChord.TryParse(parts[1], out var chord2))
        {
            sequence = new KeySequence(chord1, chord2);
            return true;
        }

        return false;
    }

    public static KeySequence Parse(string text) =>
        TryParse(text, out var sequence)
            ? sequence
            : throw new FormatException($"Invalid keyboard shortcut '{text}'.");

    public string Format() => Second is { } second ? $"{First.Format()}, {second.Format()}" : First.Format();
    public override string ToString() => IsValid ? Format() : string.Empty;
}

public sealed record KeyMapReservedChord(string CommandIds)
{
    public string Message => $"Shortcut uses a reserved chord ({CommandIds}).";
}

public sealed record KeyMapConflict(CommandScope Scope, KeyChord Chord, string CommandIds)
{
    public string Message => $"Conflicting shortcut {Chord.Format()} on commands {CommandIds}.";
}

public union KeyMapBuildResult(KeyMap, KeyMapReservedChord, KeyMapConflict);

public sealed record ScopeKeyMap(
    FrozenDictionary<KeySequence, CommandId> BySequence,
    FrozenDictionary<KeyChord, ImmutableArray<CommandId>> Prefixes)
{
    public static ScopeKeyMap Empty { get; } = new(
        FrozenDictionary<KeySequence, CommandId>.Empty,
        FrozenDictionary<KeyChord, ImmutableArray<CommandId>>.Empty);
}

public sealed record KeyMap(
    long Version,
    ImmutableDictionary<CommandId, KeySequence> ByCommand,
    FrozenDictionary<CommandScope, ScopeKeyMap> Scopes)
{
    public ScopeKeyMap Workbench => GetScope(CommandScope.Workbench);
    public FrozenDictionary<KeySequence, CommandId> BySequence => Workbench.BySequence;
    public FrozenDictionary<KeyChord, ImmutableArray<CommandId>> Prefixes => Workbench.Prefixes;

    public ScopeKeyMap GetScope(CommandScope scope)
    {
        var normalized = scope.Value is null ? CommandScope.Workbench : scope;
        return Scopes.TryGetValue(normalized, out var found) ? found : ScopeKeyMap.Empty;
    }

    public static KeyMapBuildResult Build(
        long version,
        ImmutableDictionary<CommandId, KeySequence> commands,
        IReadOnlySet<KeyChord> reservedChords,
        Func<CommandId, CommandScope>? scopeResolver = null)
    {
        var scopesBuilder = new Dictionary<CommandScope, ScopeKeyMap>();

        foreach (var scopeGroup in commands.GroupBy(pair => NormalizeScope(scopeResolver?.Invoke(pair.Key) ?? default)))
        {
            var scope = scopeGroup.Key;
            foreach (var chordGroup in scopeGroup.GroupBy(pair => pair.Value.First))
            {
                var ids = string.Join(", ", chordGroup.Select(pair => pair.Key.Value).Order(StringComparer.Ordinal));
                if (reservedChords.Contains(chordGroup.Key) ||
                    chordGroup.Any(pair => pair.Value.Second is { } second && reservedChords.Contains(second)))
                {
                    return new KeyMapReservedChord(ids);
                }

                if (chordGroup.Count() > 1 &&
                    (chordGroup.Any(pair => !pair.Value.Second.HasValue) ||
                     chordGroup.GroupBy(pair => pair.Value.Second).Any(second => second.Count() > 1)))
                {
                    return new KeyMapConflict(scope, chordGroup.Key, ids);
                }
            }

            var bySequence = scopeGroup.ToFrozenDictionary(pair => pair.Value, pair => pair.Key);
            var prefixes = scopeGroup
                .Where(pair => pair.Value.Second.HasValue)
                .GroupBy(pair => pair.Value.First, pair => pair.Key)
                .ToFrozenDictionary(g => g.Key, g => g.ToImmutableArray());

            scopesBuilder[scope] = new ScopeKeyMap(bySequence, prefixes);
        }

        return new KeyMap(version, commands, scopesBuilder.ToFrozenDictionary());
    }

    private static CommandScope NormalizeScope(CommandScope scope) =>
        scope.Value is null ? CommandScope.Workbench : scope;
}
