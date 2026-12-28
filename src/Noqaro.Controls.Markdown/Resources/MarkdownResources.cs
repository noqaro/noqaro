using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Noqaro.Resvg.Avalonia;

namespace Noqaro.Controls.Markdown;

public enum CodeTokenKind : byte
{
    Plain,
    Keyword,
    Type,
    Function,
    Property,
    String,
    Comment,
    Number,
    Operator,
    Annotation,
}

public readonly record struct CodeHighlightSpan(int Start, int Length, CodeTokenKind Kind);

public interface IMarkdownSyntaxHighlighter
{
    IReadOnlyList<CodeHighlightSpan> Highlight(string code, string? language);
}

public sealed partial class DefaultMarkdownSyntaxHighlighter : IMarkdownSyntaxHighlighter
{
    public static DefaultMarkdownSyntaxHighlighter Instance { get; } = new();

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "base", "bool", "break", "by", "byte", "case", "catch",
        "char", "checked", "class", "const", "continue", "decimal", "default", "delegate", "do",
        "double", "elif", "else", "enum", "event", "except", "explicit", "export", "extern", "false",
        "file", "final", "finally", "fixed", "float", "fn", "for", "foreach", "from", "function",
        "get", "goto", "if", "impl", "import", "in", "init", "inline", "int", "interface", "internal",
        "is", "lambda", "let", "lock", "long", "match", "mut", "namespace", "new", "nil", "None",
        "not", "null", "object", "operator", "or", "out", "override", "package", "params", "pass",
        "private", "protected", "pub", "public", "raise", "readonly", "record", "ref", "required",
        "return", "sbyte", "sealed", "select", "self", "set", "short", "sizeof", "stackalloc",
        "static", "string", "struct", "super", "switch", "this", "throw", "trait", "true", "True",
        "False", "try", "type", "typeof", "uint", "ulong", "unchecked", "union", "unsafe", "ushort",
        "using", "val", "value", "var", "virtual", "void", "volatile", "when", "where", "while",
        "with", "yield", "def", "and",
    };

    private static readonly HashSet<string> SqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "FROM", "WHERE", "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "CREATE",
        "TABLE", "ALTER", "DROP", "INDEX", "VIEW", "JOIN", "INNER", "LEFT", "RIGHT", "OUTER", "ON",
        "GROUP", "ORDER", "BY", "HAVING", "LIMIT", "OFFSET", "AS", "AND", "OR", "NOT", "NULL", "IS",
        "IN", "EXISTS", "DISTINCT", "UNION", "ALL", "CASE", "WHEN", "THEN", "ELSE", "END", "PRIMARY",
        "KEY", "FOREIGN", "REFERENCES", "DEFAULT", "TRUE", "FALSE", "ASC", "DESC", "WITH",
    };

    private static readonly HashSet<string> HashCommentLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "python", "py", "sh", "bash", "shell", "zsh", "powershell", "ps1", "pwsh",
        "ruby", "rb", "dockerfile", "makefile", "ftl",
    };

    private static readonly HashSet<string> MarkupLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "xml", "xaml", "axaml", "html", "htm", "svg", "csproj", "props", "targets",
    };

    private static readonly HashSet<string> ConfigLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "yaml", "yml", "toml", "ini",
    };

    private static readonly HashSet<string> JsonLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "json", "jsonc", "json5",
    };

    private static readonly HashSet<string> SqlLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "sql", "sqlite", "postgres", "postgresql", "tsql", "mysql",
    };

    private static readonly HashSet<string> DiffLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "diff", "patch",
    };

    private static readonly HashSet<string> PlainLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "plain", "plaintext", "txt", "raw", "none",
    };

    public IReadOnlyList<CodeHighlightSpan> Highlight(string code, string? language)
    {
        if (string.IsNullOrEmpty(code))
            return [];

        string? lang = language?.Trim();
        if (lang is not null && PlainLanguages.Contains(lang))
            return [];

        if (lang is not null)
        {
            if (JsonLanguages.Contains(lang))
                return HighlightJson(code);
            if (MarkupLanguages.Contains(lang))
                return HighlightMarkup(code);
            if (ConfigLanguages.Contains(lang))
                return HighlightConfig(code);
            if (SqlLanguages.Contains(lang))
                return HighlightSql(code);
            if (DiffLanguages.Contains(lang))
                return HighlightDiff(code);
        }

        Regex regex = lang is not null && HashCommentLanguages.Contains(lang)
            ? HashCommentRegex()
            : SlashCommentRegex();

        var spans = new List<CodeHighlightSpan>();
        foreach (Match m in regex.Matches(code))
        {
            if (m.Groups["comment"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Comment));
            else if (m.Groups["string"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.String));
            else if (m.Groups["annotation"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Annotation));
            else if (m.Groups["number"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Number));
            else if (m.Groups["word"].Success)
            {
                string word = m.Value;
                if (Keywords.Contains(word))
                {
                    spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Keyword));
                }
                else
                {
                    int after = m.Index + m.Length;
                    if (after < code.Length && code[after] == '(')
                        spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Function));
                    else if (word.Length > 1 && char.IsAsciiLetterUpper(word[0]) && HasLowerOrDigit(word))
                        spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Type));
                }
            }
        }

        return spans;
    }

    private static bool HasLowerOrDigit(string word)
    {
        for (int i = 1; i < word.Length; i++)
        {
            if (char.IsAsciiLetterLower(word[i]) || char.IsAsciiDigit(word[i]))
                return true;
        }
        return false;
    }

    private static List<CodeHighlightSpan> HighlightJson(string code)
    {
        var spans = new List<CodeHighlightSpan>();
        foreach (Match m in JsonRegex().Matches(code))
        {
            if (m.Groups["comment"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Comment));
            else if (m.Groups["key"].Success)
                spans.Add(new CodeHighlightSpan(m.Groups["key"].Index, m.Groups["key"].Length, CodeTokenKind.Property));
            else if (m.Groups["string"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.String));
            else if (m.Groups["number"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Number));
            else if (m.Groups["literal"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Keyword));
        }
        return spans;
    }

    private static List<CodeHighlightSpan> HighlightMarkup(string code)
    {
        var spans = new List<CodeHighlightSpan>();
        foreach (Match m in MarkupRegex().Matches(code))
        {
            if (m.Groups["comment"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Comment));
            else if (m.Groups["tag"].Success)
                spans.Add(new CodeHighlightSpan(m.Groups["tag"].Index, m.Groups["tag"].Length, CodeTokenKind.Keyword));
            else if (m.Groups["attr"].Success)
                spans.Add(new CodeHighlightSpan(m.Groups["attr"].Index, m.Groups["attr"].Length, CodeTokenKind.Property));
            else if (m.Groups["string"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.String));
        }
        return spans;
    }

    private static List<CodeHighlightSpan> HighlightConfig(string code)
    {
        var spans = new List<CodeHighlightSpan>();
        foreach (Match m in ConfigRegex().Matches(code))
        {
            if (m.Groups["comment"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Comment));
            else if (m.Groups["section"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Type));
            else if (m.Groups["key"].Success)
                spans.Add(new CodeHighlightSpan(m.Groups["key"].Index, m.Groups["key"].Length, CodeTokenKind.Property));
            else if (m.Groups["string"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.String));
            else if (m.Groups["literal"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Keyword));
            else if (m.Groups["number"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Number));
        }
        return spans;
    }

    private static List<CodeHighlightSpan> HighlightSql(string code)
    {
        var spans = new List<CodeHighlightSpan>();
        foreach (Match m in SqlRegex().Matches(code))
        {
            if (m.Groups["comment"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Comment));
            else if (m.Groups["string"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.String));
            else if (m.Groups["number"].Success)
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Number));
            else if (m.Groups["word"].Success && SqlKeywords.Contains(m.Value))
                spans.Add(new CodeHighlightSpan(m.Index, m.Length, CodeTokenKind.Keyword));
        }
        return spans;
    }

    private static List<CodeHighlightSpan> HighlightDiff(string code)
    {
        var spans = new List<CodeHighlightSpan>();
        int start = 0;
        while (start < code.Length)
        {
            int end = code.IndexOf('\n', start);
            if (end < 0)
                end = code.Length;

            int len = end - start;
            if (len > 0)
            {
                char ch = code[start];
                if (ch == '@' && len >= 2 && code[start + 1] == '@')
                    spans.Add(new CodeHighlightSpan(start, len, CodeTokenKind.Type));
                else if (ch == '+' && !(len >= 3 && code[start + 1] == '+' && code[start + 2] == '+'))
                    spans.Add(new CodeHighlightSpan(start, len, CodeTokenKind.String));
                else if (ch == '-' && !(len >= 3 && code[start + 1] == '-' && code[start + 2] == '-'))
                    spans.Add(new CodeHighlightSpan(start, len, CodeTokenKind.Keyword));
                else if (ch is '+' or '-')
                    spans.Add(new CodeHighlightSpan(start, len, CodeTokenKind.Comment));
            }

            start = end + 1;
        }
        return spans;
    }

    [GeneratedRegex(@"(?<comment>//[^\n]*|/\*[\s\S]*?\*/)|(?<string>""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*')|(?<annotation>@\w+|\[[A-Z]\w*)|(?<number>\b\d+(?:\.\d+)?\b)|(?<word>\b[A-Za-z_]\w*\b)", RegexOptions.CultureInvariant)]
    private static partial Regex SlashCommentRegex();

    [GeneratedRegex(@"(?<comment>#[^\n]*)|(?<string>""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*')|(?<annotation>@\w+)|(?<number>\b\d+(?:\.\d+)?\b)|(?<word>\b[A-Za-z_]\w*\b)", RegexOptions.CultureInvariant)]
    private static partial Regex HashCommentRegex();

    [GeneratedRegex(@"(?<comment>//[^\n]*|/\*[\s\S]*?\*/)|(?<key>""(?:\\.|[^""\\\n])*"")(?=\s*:)|(?<string>""(?:\\.|[^""\\\n])*"")|(?<number>-?\b\d+(?:\.\d+)?(?:[eE][+-]?\d+)?\b)|(?<literal>\b(?:true|false|null)\b)", RegexOptions.CultureInvariant)]
    private static partial Regex JsonRegex();

    [GeneratedRegex(@"(?<comment><!--[\s\S]*?-->)|(?<=</?)(?<tag>[A-Za-z_][\w:.-]*)|(?<=\s)(?<attr>[A-Za-z_][\w:.-]*)(?=\s*=)|(?<string>""[^""]*""|'[^']*')", RegexOptions.CultureInvariant)]
    private static partial Regex MarkupRegex();

    [GeneratedRegex(@"(?<comment>#[^\n]*)|(?<section>^\[[^\]]+\])|(?<=^[\t ]*(?:-\s+)?)(?<key>[A-Za-z0-9_.-]+)(?=\s*[:=])|(?<string>""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*')|(?<literal>\b(?:true|false|null|yes|no)\b)|(?<number>\b\d+(?:\.\d+)?\b)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ConfigRegex();

    [GeneratedRegex(@"(?<comment>--[^\n]*|/\*[\s\S]*?\*/)|(?<string>'(?:''|[^'])*')|(?<number>\b\d+(?:\.\d+)?\b)|(?<word>\b[A-Za-z_]\w*\b)", RegexOptions.CultureInvariant)]
    private static partial Regex SqlRegex();
}

public sealed record MarkdownResourceData(
    Stream Stream,
    bool IsSvg);

public interface IMarkdownResourceResolver
{
    ValueTask<MarkdownResourceData?> ResolveAsync(string uri, bool isDarkTheme, CancellationToken cancellationToken = default);
}

public interface IMarkdownIconProvider
{
    IImage? ResolveIcon(string name, bool isDarkTheme);
}

public enum ImageLoadState : byte
{
    Loading,
    Loaded,
    Failed,
}

public readonly record struct CachedImageEntry(
    ImageLoadState State,
    Bitmap? Bitmap,
    Size PixelSize)
{
    internal AnimatedBitmap? Animated { get; init; }
}

internal sealed class MarkdownImageCache
{
    private const int MaxEntries = 128;
    private readonly ConcurrentDictionary<string, CachedImageEntry> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.Ordinal);

    public CachedImageEntry GetOrRequest(
        string url,
        bool isDarkTheme,
        IMarkdownResourceResolver? resolver,
        Action onUpdated,
        CancellationToken cancellationToken)
    {
        string key = $"{(isDarkTheme ? 'D' : 'L')}|{url}";
        if (_entries.TryGetValue(key, out var existing))
            return existing;

        if (_entries.Count >= MaxEntries)
            Clear();

        _entries.TryAdd(key, new CachedImageEntry(ImageLoadState.Loading, null, default));
        if (!cancellationToken.IsCancellationRequested && _inFlight.TryAdd(key, 0))
            _ = LoadAsync(key, url, isDarkTheme, resolver, onUpdated, cancellationToken);

        return new CachedImageEntry(ImageLoadState.Loading, null, default);
    }

    public bool TryGet(string url, bool isDarkTheme, out CachedImageEntry entry) =>
        _entries.TryGetValue($"{(isDarkTheme ? 'D' : 'L')}|{url}", out entry);

    public void Clear()
    {
        foreach (var kv in _entries)
        {
            if (_entries.TryRemove(kv.Key, out var removed))
            {
                if (removed.Animated is not null)
                    removed.Animated.Dispose();
                else
                    removed.Bitmap?.Dispose();
            }
        }
    }

    private async Task LoadAsync(
        string key,
        string url,
        bool isDarkTheme,
        IMarkdownResourceResolver? resolver,
        Action onUpdated,
        CancellationToken ct)
    {
        try
        {
            var (bitmap, animated) = await Task.Run(() => DecodeAsync(url, isDarkTheme, resolver, ct), ct);
            if (ct.IsCancellationRequested)
            {
                if (animated is not null)
                    animated.Dispose();
                else
                    bitmap?.Dispose();
                _entries.TryRemove(key, out _);
                return;
            }

            if (animated is not null)
            {
                _entries[key] = new CachedImageEntry(ImageLoadState.Loaded, animated.CurrentBitmap, animated.PixelSize)
                {
                    Animated = animated,
                };
            }
            else if (bitmap is not null)
            {
                _entries[key] = new CachedImageEntry(ImageLoadState.Loaded, bitmap, new Size(bitmap.PixelSize.Width, bitmap.PixelSize.Height));
            }
            else
            {
                _entries[key] = new CachedImageEntry(ImageLoadState.Failed, null, default);
            }
        }
        catch (OperationCanceledException)
        {
            _entries.TryRemove(key, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            if (!ct.IsCancellationRequested)
                _entries[key] = new CachedImageEntry(ImageLoadState.Failed, null, default);
        }
        finally
        {
            _inFlight.TryRemove(key, out _);
            if (!ct.IsCancellationRequested)
                Dispatcher.UIThread.Post(onUpdated, DispatcherPriority.Background);
        }
    }

    private static async Task<(Bitmap? Bitmap, AnimatedBitmap? Animated)> DecodeAsync(
        string url,
        bool isDarkTheme,
        IMarkdownResourceResolver? resolver,
        CancellationToken ct)
    {
        if (resolver is not null)
        {
            var res = await resolver.ResolveAsync(url, isDarkTheme, ct);
            if (res is not null)
            {
                await using (res.Stream)
                {
                    return res.IsSvg
                        ? (RenderSvgToBitmap(res.Stream), null)
                        : await DecodeRasterAsync(res.Stream, ct);
                }
            }
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme.Equals("avares", StringComparison.OrdinalIgnoreCase))
            {
                await using Stream s = AssetLoader.Open(uri);
                bool isSvg = uri.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
                return isSvg
                    ? (RenderSvgToBitmap(s), null)
                    : await DecodeRasterAsync(s, ct);
            }

            if (uri.IsFile && File.Exists(uri.LocalPath))
            {
                await using Stream s = File.OpenRead(uri.LocalPath);
                bool isSvg = uri.LocalPath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
                return isSvg
                    ? (RenderSvgToBitmap(s), null)
                    : await DecodeRasterAsync(s, ct);
            }
        }

        return (null, null);
    }

    private static async Task<(Bitmap? Bitmap, AnimatedBitmap? Animated)> DecodeRasterAsync(Stream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);
        byte[] bytes = ms.ToArray();

        AnimatedBitmap? animated = AnimatedBitmap.TryCreate(bytes);
        if (animated is not null)
            return (animated.CurrentBitmap, animated);

        ms.Position = 0;
        return (new Bitmap(ms), null);
    }

    private static Bitmap? RenderSvgToBitmap(Stream stream) =>
        ResvgBitmap.Render(stream, scale: 2f, maxWidth: 1600, maxHeight: 1200);
}
