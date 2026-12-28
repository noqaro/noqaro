using System.Buffers.Binary;
using System.ComponentModel;
using System.Text;

namespace Noqaro.Extensibility;

[EditorBrowsable(EditorBrowsableState.Never)]
public static class InstanceIdFormat
{
    private const string Alphabet = "0123456789abcdefghjkmnpqrstvwxyz";
    private const int PayloadLength = 26;

    // O(1) ASCII lookup table for Crockford base32 lowercase digits ('0'..'z'), -1 for invalid.
    private static ReadOnlySpan<sbyte> DecodeTable =>
    [
         0,  1,  2,  3,  4,  5,  6,  7,  8,  9, -1, -1, -1, -1, -1, -1, // 0x30..0x3F ('0'..'9')
        -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, // 0x40..0x4F
        -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, // 0x50..0x5F
        -1, 10, 11, 12, 13, 14, 15, 16, 17, -1, 18, 19, -1, 20, 21, -1, // 0x60..0x6F ('a'..'o')
        22, 23, 24, 25, 26, -1, 27, 28, 29, 30, 31                      // 0x70..0x7A ('p'..'z')
    ];

    public static string Format(string prefix, Guid value)
    {
        int totalLength = prefix.Length + 1 + PayloadLength;
        return string.Create(totalLength, (prefix, value), static (dst, state) =>
        {
            TryFormat(state.prefix, state.value, dst, out _);
        });
    }

    public static bool TryFormat(string prefix, Guid value, Span<char> destination, out int charsWritten)
    {
        int required = prefix.Length + 1 + PayloadLength;
        if (destination.Length < required)
        {
            charsWritten = 0;
            return false;
        }

        prefix.AsSpan().CopyTo(destination);
        destination[prefix.Length] = '_';

        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes, bigEndian: true, out _);
        UInt128 number = BinaryPrimitives.ReadUInt128BigEndian(bytes);

        Span<char> payload = destination.Slice(prefix.Length + 1, PayloadLength);
        for (int i = PayloadLength - 1; i >= 0; i--)
        {
            payload[i] = Alphabet[(int)(number & 31)];
            number >>= 5;
        }

        charsWritten = required;
        return true;
    }

    public static bool TryFormatUtf8(string prefix, Guid value, Span<byte> utf8Destination, out int bytesWritten)
    {
        int required = prefix.Length + 1 + PayloadLength;
        if (utf8Destination.Length < required)
        {
            bytesWritten = 0;
            return false;
        }

        Encoding.ASCII.GetBytes(prefix, utf8Destination);
        utf8Destination[prefix.Length] = (byte)'_';

        Span<byte> bytes = stackalloc byte[16];
        value.TryWriteBytes(bytes, bigEndian: true, out _);
        UInt128 number = BinaryPrimitives.ReadUInt128BigEndian(bytes);

        Span<byte> payload = utf8Destination.Slice(prefix.Length + 1, PayloadLength);
        for (int i = PayloadLength - 1; i >= 0; i--)
        {
            payload[i] = (byte)Alphabet[(int)(number & 31)];
            number >>= 5;
        }

        bytesWritten = required;
        return true;
    }

    public static IdentifierError TryParse(string prefix, string? text, out Guid value)
    {
        if (string.IsNullOrEmpty(text))
        {
            value = default;
            return IdentifierError.Empty;
        }

        return TryParse(prefix, text.AsSpan(), out value);
    }

    public static IdentifierError TryParse(string prefix, ReadOnlySpan<char> text, out Guid value)
    {
        value = default;
        if (text.IsEmpty)
            return IdentifierError.Empty;

        if (text.Length != prefix.Length + 1 + PayloadLength ||
            text[prefix.Length] != '_' ||
            !text.StartsWith(prefix.AsSpan(), StringComparison.Ordinal))
        {
            return IdentifierError.WrongPrefix;
        }

        ReadOnlySpan<sbyte> table = DecodeTable;
        UInt128 number = 0;
        ReadOnlySpan<char> payload = text[(prefix.Length + 1)..];
        for (int i = 0; i < payload.Length; i++)
        {
            uint idx = (uint)(payload[i] - '0');
            int digit = idx < (uint)table.Length ? table[(int)idx] : -1;
            if (digit < 0 || (i == 0 && digit > 7))
                return IdentifierError.BadEncoding;

            number = (number << 5) | (uint)digit;
        }

        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt128BigEndian(bytes, number);
        value = new Guid(bytes, bigEndian: true);
        return IdentifierError.None;
    }

    public static IdentifierError TryParseUtf8(string prefix, ReadOnlySpan<byte> utf8, out Guid value)
    {
        value = default;
        if (utf8.IsEmpty)
            return IdentifierError.Empty;

        if (utf8.Length != prefix.Length + 1 + PayloadLength || utf8[prefix.Length] != (byte)'_')
            return IdentifierError.WrongPrefix;

        for (int p = 0; p < prefix.Length; p++)
        {
            if (utf8[p] != (byte)prefix[p])
                return IdentifierError.WrongPrefix;
        }

        ReadOnlySpan<sbyte> table = DecodeTable;
        UInt128 number = 0;
        ReadOnlySpan<byte> payload = utf8[(prefix.Length + 1)..];
        for (int i = 0; i < payload.Length; i++)
        {
            uint idx = (uint)(payload[i] - (byte)'0');
            int digit = idx < (uint)table.Length ? table[(int)idx] : -1;
            if (digit < 0 || (i == 0 && digit > 7))
                return IdentifierError.BadEncoding;

            number = (number << 5) | (uint)digit;
        }

        Span<byte> bytes = stackalloc byte[16];
        BinaryPrimitives.WriteUInt128BigEndian(bytes, number);
        value = new Guid(bytes, bigEndian: true);
        return IdentifierError.None;
    }

    public static int Compare(Guid left, Guid right)
    {
        Span<byte> a = stackalloc byte[16];
        Span<byte> b = stackalloc byte[16];
        left.TryWriteBytes(a, bigEndian: true, out _);
        right.TryWriteBytes(b, bigEndian: true, out _);
        return a.SequenceCompareTo(b);
    }
}
