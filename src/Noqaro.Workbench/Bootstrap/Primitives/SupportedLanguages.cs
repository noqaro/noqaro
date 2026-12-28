using System.Collections.Immutable;

namespace Noqaro.Workbench.Primitives;

public sealed record SupportedLanguage(string Code, string DisplayName);

public static class SupportedLanguages
{
    public const string DefaultFallbackLocale = "en";

    public static ImmutableArray<SupportedLanguage> All { get; } =
    [
        new("zh-Hans", "中文 (简体)"),
        new("zh-Hant", "中文 (繁體)"),
        new("en", "English")
    ];

    public static bool IsSupported(string? code) =>
        !string.IsNullOrWhiteSpace(code) &&
        All.Any(l => string.Equals(l.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string GetDisplayName(string locale)
    {
        foreach (var lang in All)
        {
            if (string.Equals(lang.Code, locale, StringComparison.OrdinalIgnoreCase))
                return lang.DisplayName;
        }

        return locale;
    }

    public static ImmutableArray<string> ResolveRequestedChain(string? locale)
    {
        var normalized = string.IsNullOrWhiteSpace(locale) ? DefaultFallbackLocale : locale.Trim();

        if (normalized.Equals("zh-Hant", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-HK", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-MO", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-Hant-TW", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-Hant-HK", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("zh-Hant-MO", StringComparison.OrdinalIgnoreCase))
        {
            return ["zh-Hant", "zh-TW", "zh-HK", "zh-Hans", "zh-CN", "en", "en-US"];
        }

        if (normalized.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            return ["zh-Hans", "zh-CN", "en", "en-US"];
        }

        return ["en", "en-US"];
    }
}
