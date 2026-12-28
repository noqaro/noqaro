using System.Collections.Immutable;
using System.Text;

namespace Noqaro.Text.IO;

public sealed record TextEncodingOption(string WebName, string DisplayName, bool HasBom = false);

public static class TextEncodingCatalog
{
    static TextEncodingCatalog() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static ImmutableArray<TextEncodingOption> CommonOptions { get; } =
    [
        new("utf-8", "UTF-8", HasBom: false),
        new("utf-8", "UTF-8 with BOM", HasBom: true),
        new("utf-16", "UTF-16 LE", HasBom: true),
        new("utf-16BE", "UTF-16 BE", HasBom: true),
        new("gb18030", "GB18030 / GBK", HasBom: false),
        new("big5", "Big5", HasBom: false),
        new("shift_jis", "Shift-JIS", HasBom: false),
        new("euc-kr", "EUC-KR", HasBom: false),
        new("windows-1252", "Windows-1252", HasBom: false)
    ];

    public static Encoding ResolveEncoding(string webName, bool hasBom)
    {
        if (string.Equals(webName, "utf-8", StringComparison.OrdinalIgnoreCase))
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: hasBom, throwOnInvalidBytes: false);

        if (string.Equals(webName, "utf-16", StringComparison.OrdinalIgnoreCase))
            return new UnicodeEncoding(bigEndian: false, byteOrderMark: hasBom);

        if (string.Equals(webName, "utf-16BE", StringComparison.OrdinalIgnoreCase))
            return new UnicodeEncoding(bigEndian: true, byteOrderMark: hasBom);

        return Encoding.GetEncoding(webName);
    }

    public static bool TryResolveEncoding(string webName, bool hasBom, out Encoding encoding)
    {
        try
        {
            encoding = ResolveEncoding(webName, hasBom);
            return true;
        }
        catch (ArgumentException)
        {
            encoding = default!;
            return false;
        }
    }

    public static string FormatDisplayLabel(string webName, bool hasBom)
    {
        if (string.Equals(webName, "utf-8", StringComparison.OrdinalIgnoreCase))
            return hasBom ? "UTF-8 BOM" : "UTF-8";
        if (string.Equals(webName, "utf-16", StringComparison.OrdinalIgnoreCase))
            return "UTF-16 LE";
        if (string.Equals(webName, "utf-16BE", StringComparison.OrdinalIgnoreCase))
            return "UTF-16 BE";
        if (string.Equals(webName, "gb18030", StringComparison.OrdinalIgnoreCase))
            return "GB18030";
        return webName.ToUpperInvariant();
    }

    public static string NormalizeDetectedName(string? detected)
    {
        if (string.IsNullOrWhiteSpace(detected))
            return "utf-8";

        var trimmed = detected.Trim();
        if (trimmed.Equals("gb2312", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("gbk", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("gb18030", StringComparison.OrdinalIgnoreCase))
        {
            return "gb18030";
        }

        if (trimmed.Equals("ascii", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
        {
            return "utf-8";
        }

        return trimmed;
    }
}
