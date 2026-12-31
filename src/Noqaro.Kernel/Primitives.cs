using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Noqaro.Extensibility;
using Zio;

namespace Noqaro.Kernel;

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
            return ["zh-Hans", "zh-CN", "en", "en-US"];

        return ["en", "en-US"];
    }
}

public static class UPathExtensions
{
    extension(UPath path)
    {
        public UPath GetParentOrRoot()
        {
            if (path.IsNull || path == UPath.Root)
                return UPath.Root;

            var dir = path.GetDirectory();
            return dir.IsNull ? UPath.Root : dir;
        }

        public UPath ToRelativePath()
        {
            if (path.IsNull || path == UPath.Root)
                return UPath.Empty;

            return path.IsAbsolute ? path.ToRelative() : path;
        }

        public bool IsEqualOrDescendantOf(UPath root, bool caseSensitive)
        {
            if (path.IsNull || root.IsNull)
                return false;

            var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var rootText = root.FullName;
            var pathText = path.FullName;
            if (string.Equals(pathText, rootText, comparison))
                return true;

            var prefix = root == UPath.Root ? "/" : rootText + "/";
            return pathText.StartsWith(prefix, comparison);
        }
    }
}

public static class TemplateVariableName
{
    public static bool IsValid([NotNullWhen(true)] string? name)
    {
        if (string.IsNullOrEmpty(name) || !char.IsAsciiLetter(name[0]))
            return false;

        for (var i = 1; i < name.Length; i++)
        {
            var c = name[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))
                return false;
        }

        return true;
    }

    public static string Validate(string name) =>
        IsValid(name)
            ? name
            : throw new ArgumentException($"Invalid variable name '{name}'. Expected [A-Za-z][A-Za-z0-9_-]*.", nameof(name));
}

public sealed record LiteralSegment(string Text);
public sealed record VariableSegment(string Name);
public union TemplateSegment(LiteralSegment, VariableSegment);

public sealed record TemplateEvaluated(string Value);
public sealed record TemplateMissingVariables(ImmutableArray<string> Names);
public union TemplateEvaluateResult(TemplateEvaluated, TemplateMissingVariables);

public readonly record struct StringTemplate : IEquatable<StringTemplate>
{
    private readonly string? _raw;
    private readonly ImmutableArray<TemplateSegment> _segments;
    private readonly ImmutableArray<string> _variables;

    private StringTemplate(
        string raw,
        ImmutableArray<TemplateSegment> segments,
        ImmutableArray<string> variables)
    {
        _raw = raw;
        _segments = segments;
        _variables = variables;
    }

    public string Raw => _raw ?? string.Empty;
    public ImmutableArray<TemplateSegment> Segments => _segments.IsDefault ? [] : _segments;
    public ImmutableArray<string> Variables => _variables.IsDefault ? [] : _variables;
    public bool HasVariables => Variables.Length > 0;

    public TemplateEvaluateResult Evaluate(IReadOnlyDictionary<string, string> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        return Evaluate(name => variables.TryGetValue(name, out var val) ? val : null);
    }

    public TemplateEvaluateResult Evaluate(Func<string, string?> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        var segments = Segments;
        if (segments.Length == 0)
            return new TemplateEvaluated(string.Empty);

        StringBuilder? output = null;
        ImmutableArray<string>.Builder? missing = null;
        HashSet<string>? seenMissing = null;

        foreach (var segment in segments)
        {
            switch (segment)
            {
                case LiteralSegment literal:
                    if (missing is null)
                    {
                        output ??= new StringBuilder(Raw.Length);
                        output.Append(literal.Text);
                    }
                    break;

                case VariableSegment variable:
                    var value = resolve(variable.Name);
                    if (string.IsNullOrEmpty(value))
                    {
                        seenMissing ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (seenMissing.Add(variable.Name))
                        {
                            missing ??= ImmutableArray.CreateBuilder<string>();
                            missing.Add(variable.Name);
                        }
                    }
                    else if (missing is null)
                    {
                        output ??= new StringBuilder(Raw.Length);
                        output.Append(value);
                    }
                    break;
            }
        }

        return missing is not null
            ? new TemplateMissingVariables(missing.ToImmutable())
            : new TemplateEvaluated(output?.ToString() ?? string.Empty);
    }

    public static StringTemplate Literal(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var escaped = text.Replace("$", "$$", StringComparison.Ordinal);
        return new StringTemplate(
            escaped,
            text.Length == 0 ? [] : [new LiteralSegment(text)],
            []);
    }

    public static StringTemplate Parse(string raw) =>
        TryParse(raw, out var template)
            ? template
            : throw new FormatException($"Invalid template expression '{raw}'.");

    public static bool TryParse([NotNullWhen(true)] string? raw, out StringTemplate template)
    {
        template = default;
        if (raw is null)
            return false;

        var segments = ImmutableArray.CreateBuilder<TemplateSegment>();
        var variables = ImmutableArray.CreateBuilder<string>();
        var seenVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var literal = new StringBuilder();

        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch != '$')
            {
                literal.Append(ch);
                continue;
            }

            if (i + 1 < raw.Length && raw[i + 1] == '$')
            {
                literal.Append('$');
                i++;
                continue;
            }

            if (i + 1 < raw.Length && raw[i + 1] == '{')
            {
                var closeIdx = raw.IndexOf('}', i + 2);
                if (closeIdx < 0)
                    return false;

                var varName = raw[(i + 2)..closeIdx];
                if (!TemplateVariableName.IsValid(varName))
                    return false;

                if (literal.Length > 0)
                {
                    segments.Add(new LiteralSegment(literal.ToString()));
                    literal.Clear();
                }

                segments.Add(new VariableSegment(varName));
                if (seenVars.Add(varName))
                    variables.Add(varName);

                i = closeIdx;
                continue;
            }

            literal.Append('$');
        }

        if (literal.Length > 0)
            segments.Add(new LiteralSegment(literal.ToString()));

        template = new StringTemplate(raw, segments.ToImmutable(), variables.ToImmutable());
        return true;
    }

    public bool Equals(StringTemplate other) => string.Equals(Raw, other.Raw, StringComparison.Ordinal);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Raw);
    public override string ToString() => Raw;
}

public readonly record struct ResourceLocation : IEquatable<ResourceLocation>
{
    private ResourceLocation(StringTemplate template) => Template = template;

    public StringTemplate Template { get; }
    public string Raw => Template.Raw;
    public ImmutableArray<string> Variables => Template.Variables;
    public bool HasVariables => Template.HasVariables;

    public static ResourceLocation FromUri(ResourceUri uri)
    {
        if (!uri.IsInitialized)
            throw new ArgumentException("ResourceUri must be initialized.", nameof(uri));

        return new ResourceLocation(StringTemplate.Literal(uri.ToString()));
    }

    public static ResourceLocation Parse(string raw) =>
        TryParse(raw, out var location)
            ? location
            : throw new FormatException($"Invalid resource location '{raw}'. Expected a valid ResourceUri or '${{var}}' template.");

    public static bool TryParse([NotNullWhen(true)] string? raw, out ResourceLocation location)
    {
        location = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        if (!StringTemplate.TryParse(trimmed, out var template))
            return false;

        if (!template.HasVariables)
        {
            if (template.Evaluate(static _ => null).Value is not TemplateEvaluated evaluated ||
                ContainsParentTraversal(evaluated.Value) ||
                !ResourceUri.TryParse(evaluated.Value, out _))
            {
                return false;
            }

            location = new ResourceLocation(template);
            return true;
        }

        if (ContainsParentTraversal(trimmed))
            return false;

        location = new ResourceLocation(template);
        return true;
    }

    internal static bool ContainsParentTraversal(string text)
    {
        var normalized = text.Replace('\\', '/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segments)
        {
            if (seg is "." or "..")
                return true;
        }
        return false;
    }

    public static implicit operator ResourceLocation(ResourceUri uri) => FromUri(uri);
    public bool Equals(ResourceLocation other) => Template.Equals(other.Template);
    public override int GetHashCode() => Template.GetHashCode();
    public override string ToString() => Raw;
}

public sealed record LoadIdle
{
    private LoadIdle() { }
    public static LoadIdle Instance { get; } = new();
}

public sealed record LoadPending(long Generation);
public sealed record LoadReady<T>(long Generation, T Value);
public sealed record LoadFailed(long Generation, string Message);

public union LoadState<T>(LoadIdle, LoadPending, LoadReady<T>, LoadFailed);

public static class LoadStateExtensions
{
    extension<T>(LoadState<T> state)
    {
        public bool IsLoading => state is LoadPending;
        public bool HasError => state is LoadFailed;

        public string? ErrorMessage => state switch
        {
            LoadFailed failed => failed.Message,
            _ => null
        };

        public T? ValueOrDefault => state switch
        {
            LoadReady<T> ready => ready.Value,
            _ => default
        };

        public long Generation => state switch
        {
            LoadIdle => 0,
            LoadPending pending => pending.Generation,
            LoadReady<T> ready => ready.Generation,
            LoadFailed failed => failed.Generation
        };
    }
}
