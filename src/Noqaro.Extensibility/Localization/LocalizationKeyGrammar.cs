// Shared between Noqaro.Extensibility and netstandard2.0 Roslyn/MSBuild tooling.

namespace Noqaro.Extensibility;

#if NOQARO_SHARED_INTERNAL
internal
#else
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public
#endif
static class LocalizationKeyGrammar
{
    public static bool ValidateEntryId(string? entryId, out string? errorReason)
    {
        if (string.IsNullOrWhiteSpace(entryId))
        {
            errorReason = "Localization entry identifier must not be empty.";
            return false;
        }

        if (!ValidateSegment(entryId.AsSpan(), out var segReason))
        {
            errorReason = $"Localization entry '{entryId}' {segReason}";
            return false;
        }

        errorReason = null;
        return true;
    }

    public static bool ValidateLookupKey(string? key, out string? errorReason)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            errorReason = "Localization key must not be empty.";
            return false;
        }

        var span = key.AsSpan();
        var dot = span.IndexOf('.');
        if (dot >= 0)
        {
            if (dot == 0 || dot == span.Length - 1 || span.Slice(dot + 1).IndexOf('.') >= 0)
            {
                errorReason = $"'{key}' has an invalid attribute suffix (expected '<name>.<attr>').";
                return false;
            }

            if (!ValidateSegment(span.Slice(0, dot), out var nameReason))
            {
                errorReason = $"Localization key '{key}' {nameReason}";
                return false;
            }

            if (!ValidateSegment(span.Slice(dot + 1), out var attrReason))
            {
                errorReason = $"Localization key attribute in '{key}' {attrReason}";
                return false;
            }
        }
        else if (!ValidateSegment(span, out var nameReason))
        {
            errorReason = $"Localization key '{key}' {nameReason}";
            return false;
        }

        errorReason = null;
        return true;
    }

    public static bool IsValidLookupKey(string? key) => ValidateLookupKey(key, out _);

    private static bool ValidateSegment(ReadOnlySpan<char> segment, out string? reason)
    {
        if (segment.IsEmpty)
        {
            reason = "must not be empty.";
            return false;
        }

        if (segment[0] == '-' || segment[segment.Length - 1] == '-')
        {
            reason = "must not start or end with '-'.";
            return false;
        }

        var prevDash = false;
        foreach (var ch in segment)
        {
            if (ch == '_')
            {
                reason = "must use module-local kebab-case without '_' owner prefixes (e.g. 'menu-file').";
                return false;
            }

            if (ch == '/')
            {
                reason = "must be a module-local key without '<owner>/' qualification (e.g. 'menu-file').";
                return false;
            }

            if (ch == '-')
            {
                if (prevDash)
                {
                    reason = "must not contain consecutive '-'.";
                    return false;
                }
                prevDash = true;
                continue;
            }

            prevDash = false;
            if (!(ch is (>= 'a' and <= 'z') or (>= '0' and <= '9')))
            {
                reason = $"contains invalid character '{ch}'. Expected lowercase ASCII kebab-case ('a-z', '0-9', '-').";
                return false;
            }
        }

        reason = null;
        return true;
    }
}
