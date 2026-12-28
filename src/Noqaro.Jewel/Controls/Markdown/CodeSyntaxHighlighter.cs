using System.Text.RegularExpressions;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Noqaro.Jewel.Controls;

public static partial class CodeSyntaxHighlighter
{
    private static readonly IImmutableSolidColorBrush DarkKeywordBrush = new ImmutableSolidColorBrush(Color.Parse("#CF8E6D"));
    private static readonly IImmutableSolidColorBrush LightKeywordBrush = new ImmutableSolidColorBrush(Color.Parse("#0033B3"));
    private static readonly IImmutableSolidColorBrush DarkStringBrush = new ImmutableSolidColorBrush(Color.Parse("#6AAB73"));
    private static readonly IImmutableSolidColorBrush LightStringBrush = new ImmutableSolidColorBrush(Color.Parse("#067D17"));
    private static readonly IImmutableSolidColorBrush DarkCommentBrush = new ImmutableSolidColorBrush(Color.Parse("#7A7E85"));
    private static readonly IImmutableSolidColorBrush LightCommentBrush = new ImmutableSolidColorBrush(Color.Parse("#8C8C8C"));
    private static readonly IImmutableSolidColorBrush DarkNumberBrush = new ImmutableSolidColorBrush(Color.Parse("#2AACB8"));
    private static readonly IImmutableSolidColorBrush LightNumberBrush = new ImmutableSolidColorBrush(Color.Parse("#1750EB"));
    private static readonly IImmutableSolidColorBrush DarkAnnotationBrush = new ImmutableSolidColorBrush(Color.Parse("#B3AE60"));
    private static readonly IImmutableSolidColorBrush LightAnnotationBrush = new ImmutableSolidColorBrush(Color.Parse("#9E880D"));

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "base", "bool", "break", "by", "byte", "case", "catch",
        "char", "checked", "class", "companion", "const", "continue", "data", "decimal", "default",
        "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "file",
        "final", "finally", "fixed", "float", "for", "foreach", "fun", "get", "goto", "if", "import",
        "in", "init", "inline", "int", "interface", "internal", "is", "it", "lateinit", "let", "lock",
        "long", "namespace", "new", "null", "object", "open", "operator", "out", "override", "package",
        "params", "private", "protected", "public", "readonly", "record", "ref", "reified", "return",
        "sbyte", "sealed", "select", "set", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "super", "suspend", "switch", "this", "throw", "true", "try", "typealias", "typeof",
        "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "val", "value", "var", "virtual",
        "void", "volatile", "when", "where", "while", "yield", "def", "from", "lambda", "export",
        "function",
    };

    private static readonly HashSet<string> JsonLiterals = new(StringComparer.Ordinal)
    {
        "true", "false", "null",
    };

    private static readonly HashSet<string> HashCommentLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "python", "py", "sh", "bash", "shell", "zsh", "powershell", "ps1", "pwsh",
        "yaml", "yml", "toml", "ruby", "rb", "r", "perl", "dockerfile", "makefile",
    };

    private static readonly HashSet<string> PlainTextLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "plain", "plaintext", "txt", "raw", "none",
    };

    public static void PopulateInlines(InlineCollection inlines, string code, bool isDark) =>
        PopulateInlines(inlines, code, null, isDark);

    public static void PopulateInlines(InlineCollection inlines, string code, string? language, bool isDark)
    {
        inlines.Clear();
        if (string.IsNullOrEmpty(code))
        {
            return;
        }

        var lang = NormalizeLanguage(language);
        if (lang is not null && PlainTextLanguages.Contains(lang))
        {
            inlines.Add(new Run(code));
            return;
        }

        var keywordBrush = isDark ? DarkKeywordBrush : LightKeywordBrush;
        var stringBrush = isDark ? DarkStringBrush : LightStringBrush;
        var commentBrush = isDark ? DarkCommentBrush : LightCommentBrush;
        var numberBrush = isDark ? DarkNumberBrush : LightNumberBrush;
        var annotationBrush = isDark ? DarkAnnotationBrush : LightAnnotationBrush;

        var isJson = lang is "json" or "jsonl" or "jsonc";
        var regex = isJson
            ? (lang == "jsonc" ? SlashCommentTokenRegex() : JsonTokenRegex())
            : (lang is not null && HashCommentLanguages.Contains(lang)
                ? HashCommentTokenRegex()
                : SlashCommentTokenRegex());

        var pos = 0;
        foreach (Match match in regex.Matches(code))
        {
            if (match.Index > pos)
            {
                inlines.Add(new Run(code[pos..match.Index]));
            }

            var text = match.Value;
            var run = new Run(text);
            if (match.Groups["comment"].Success)
            {
                run.Foreground = commentBrush;
                run.FontStyle = FontStyle.Italic;
            }
            else if (match.Groups["string"].Success)
            {
                run.Foreground = stringBrush;
            }
            else if (!isJson && match.Groups["annotation"].Success)
            {
                run.Foreground = annotationBrush;
            }
            else if (match.Groups["number"].Success)
            {
                run.Foreground = numberBrush;
            }
            else if (match.Groups["ident"].Success)
            {
                var isKeyword = isJson ? JsonLiterals.Contains(text) : Keywords.Contains(text);
                if (isKeyword)
                {
                    run.Foreground = keywordBrush;
                    run.FontWeight = FontWeight.Bold;
                }
            }

            inlines.Add(run);
            pos = match.Index + match.Length;
        }

        if (pos < code.Length)
        {
            inlines.Add(new Run(code[pos..]));
        }
    }

    private static string? NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        var span = language.AsSpan().Trim();
        var spaceIdx = span.IndexOfAny(' ', '\t');
        if (spaceIdx >= 0)
        {
            span = span[..spaceIdx];
        }

        if (span.StartsWith("."))
        {
            span = span[1..];
        }

        return span.Length == 0 ? null : span.ToString();
    }

    [GeneratedRegex(
        @"(?<comment>//[^\r\n]*|/\*[\s\S]*?\*/)|(?<string>""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*')|(?<annotation>@[A-Za-z_][A-Za-z0-9_]*)|(?<number>\b\d+(?:\.\d+)?[fFdDlL]?\b)|(?<ident>\b[A-Za-z_][A-Za-z0-9_]*\b)",
        RegexOptions.CultureInvariant)]
    private static partial Regex SlashCommentTokenRegex();

    [GeneratedRegex(
        @"(?<comment>//[^\r\n]*|/\*[\s\S]*?\*/|#[^\r\n]*)|(?<string>""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*')|(?<annotation>@[A-Za-z_][A-Za-z0-9_]*)|(?<number>\b\d+(?:\.\d+)?[fFdDlL]?\b)|(?<ident>\b[A-Za-z_][A-Za-z0-9_]*\b)",
        RegexOptions.CultureInvariant)]
    private static partial Regex HashCommentTokenRegex();

    [GeneratedRegex(
        @"(?<string>""(?:\\.|[^""\\])*"")|(?<number>-?\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?\b)|(?<ident>\b(?:true|false|null)\b)",
        RegexOptions.CultureInvariant)]
    private static partial Regex JsonTokenRegex();
}
