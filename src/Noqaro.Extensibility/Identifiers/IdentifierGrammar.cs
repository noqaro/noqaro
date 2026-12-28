// Shared with Noqaro.Extensibility.Build via NOQARO_SHARED_INTERNAL.

using System.Buffers;
using System.ComponentModel;

namespace Noqaro.Extensibility;

#if !NOQARO_SHARED_INTERNAL
[EditorBrowsable(EditorBrowsableState.Never)]
public
#else
internal
#endif
enum IdentifierError
{
    None = 0,
    Empty,
    TooLong,
    BadSegment,
    BadCharacter,
    TooFewSegments,
    BadQualifier,
    WrongPrefix,
    BadEncoding,
}

#if !NOQARO_SHARED_INTERNAL
[EditorBrowsable(EditorBrowsableState.Never)]
public
#else
internal
#endif
static class IdentifierGrammar
{
    public const int MaxPartLength = 64;
    public const string ReservedOwnerSegment = "noqaro";

    private static readonly SearchValues<char> AllowedDottedChars =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-.");
    private static readonly SearchValues<byte> AllowedDottedBytes =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-."u8);

    public static IdentifierError ValidateExtensionId(string? value) =>
        value is null ? IdentifierError.Empty : ValidateDotted(value.AsSpan(), minSegments: 2);

    public static IdentifierError ValidateLocalName(string? value) =>
        value is null ? IdentifierError.Empty : ValidateDotted(value.AsSpan(), minSegments: 1);

    public static bool IsValidExtensionId(string? value) =>
        ValidateExtensionId(value) == IdentifierError.None;

    public static bool IsValidLocalName(string? value) =>
        ValidateLocalName(value) == IdentifierError.None;

    public static bool IsValid(string? value) =>
        TryFindSlash(value, out _) == IdentifierError.None;

    public static IdentifierError ValidateQualified(string? value) =>
        TryFindSlash(value, out _);

    public static bool IsReservedOwner(string extensionId) =>
        extensionId.StartsWith(ReservedOwnerSegment + ".", StringComparison.Ordinal);

    public static IdentifierError TryFindSlash(string? value, out int slash)
    {
        if (string.IsNullOrEmpty(value))
        {
            slash = -1;
            return IdentifierError.Empty;
        }

        return TryFindSlash(value.AsSpan(), out slash);
    }

    public static IdentifierError ValidateExtensionId(ReadOnlySpan<char> value) =>
        ValidateDotted(value, minSegments: 2);

    public static IdentifierError ValidateExtensionId(ReadOnlySpan<byte> utf8) =>
        ValidateDottedUtf8(utf8, minSegments: 2);

    public static IdentifierError ValidateLocalName(ReadOnlySpan<char> value) =>
        ValidateDotted(value, minSegments: 1);

    public static IdentifierError TryFindSlash(ReadOnlySpan<char> value, out int slash)
    {
        slash = -1;
        if (value.IsEmpty)
            return IdentifierError.Empty;

        int index = value.IndexOf('/');
        if (index <= 0 || index == value.Length - 1 || value[(index + 1)..].IndexOf('/') >= 0)
            return IdentifierError.BadQualifier;

        IdentifierError error = ValidateDotted(value[..index], minSegments: 2);
        if (error == IdentifierError.None)
            error = ValidateDotted(value[(index + 1)..], minSegments: 1);

        if (error == IdentifierError.None)
            slash = index;

        return error;
    }

    public static IdentifierError TryFindSlashUtf8(ReadOnlySpan<byte> utf8, out int slash)
    {
        slash = -1;
        if (utf8.IsEmpty)
            return IdentifierError.Empty;

        int index = utf8.IndexOf((byte)'/');
        if (index <= 0 || index == utf8.Length - 1 || utf8[(index + 1)..].IndexOf((byte)'/') >= 0)
            return IdentifierError.BadQualifier;

        IdentifierError error = ValidateDottedUtf8(utf8[..index], minSegments: 2);
        if (error == IdentifierError.None)
            error = ValidateDottedUtf8(utf8[(index + 1)..], minSegments: 1);

        if (error == IdentifierError.None)
            slash = index;

        return error;
    }

    private static IdentifierError ValidateDotted(ReadOnlySpan<char> span, int minSegments)
    {
        if (span.IsEmpty)
            return IdentifierError.Empty;

        if (span.Length > MaxPartLength)
            return IdentifierError.TooLong;

        if (span.IndexOfAnyExcept(AllowedDottedChars) >= 0)
            return IdentifierError.BadCharacter;

        int segments = 1;
        int segmentStart = 0;
        for (int i = 0; i <= span.Length; i++)
        {
            char c = i == span.Length ? '.' : span[i];
            if (c != '.')
                continue;

            if (i == segmentStart || span[segmentStart] == '-' || span[i - 1] == '-')
                return IdentifierError.BadSegment;

            if (i != span.Length)
            {
                segments++;
                segmentStart = i + 1;
            }
        }

        return segments < minSegments ? IdentifierError.TooFewSegments : IdentifierError.None;
    }

    private static IdentifierError ValidateDottedUtf8(ReadOnlySpan<byte> span, int minSegments)
    {
        if (span.IsEmpty)
            return IdentifierError.Empty;

        if (span.Length > MaxPartLength)
            return IdentifierError.TooLong;

        if (span.IndexOfAnyExcept(AllowedDottedBytes) >= 0)
            return IdentifierError.BadCharacter;

        int segments = 1;
        int segmentStart = 0;
        for (int i = 0; i <= span.Length; i++)
        {
            byte b = i == span.Length ? (byte)'.' : span[i];
            if (b != (byte)'.')
                continue;

            if (i == segmentStart || span[segmentStart] == (byte)'-' || span[i - 1] == (byte)'-')
                return IdentifierError.BadSegment;

            if (i != span.Length)
            {
                segments++;
                segmentStart = i + 1;
            }
        }

        return segments < minSegments ? IdentifierError.TooFewSegments : IdentifierError.None;
    }

    public static bool TrySplit(string? value, out string owner, out string localName)
    {
        if (TryFindSlash(value, out int slash) == IdentifierError.None)
        {
            owner = value!.Substring(0, slash);
            localName = value.Substring(slash + 1);
            return true;
        }

        owner = localName = string.Empty;
        return false;
    }

    public static string Qualify(string defaultOwner, string rawIdentifier)
    {
        ArgumentNullException.ThrowIfNull(rawIdentifier);

        return rawIdentifier.IndexOf('/') >= 0
            ? rawIdentifier
            : defaultOwner + "/" + rawIdentifier;
    }

    public static string Describe(IdentifierError error) => error switch
    {
        IdentifierError.Empty => "must not be empty",
        IdentifierError.TooLong => "each part must be at most " + MaxPartLength + " characters",
        IdentifierError.BadSegment => "segments must be non-empty and must not start or end with '-'",
        IdentifierError.BadCharacter => "only lowercase ASCII letters, digits, '-' and '.' are allowed",
        IdentifierError.TooFewSegments => "an extension id needs two dot-separated segments, e.g. 'acme.notes'",
        IdentifierError.BadQualifier => "expected 'owner/local-name'",
        IdentifierError.WrongPrefix => "unexpected identifier prefix",
        IdentifierError.BadEncoding => "malformed identifier payload",
        _ => "invalid",
    };
}
