using System.Collections.Immutable;
using System.Text;

namespace Noqaro.Extensibility.Generators;

internal readonly struct FluentEntrySpan
{
    public FluentEntrySpan(
        string id,
        string? attribute,
        bool isTerm,
        int absoluteStart,
        int length,
        ImmutableArray<string> variables)
    {
        Id = id;
        Attribute = attribute;
        IsTerm = isTerm;
        AbsoluteStart = absoluteStart;
        Length = length;
        Variables = variables.IsDefault ? ImmutableArray<string>.Empty : variables;
    }

    public string Id { get; }
    public string? Attribute { get; }
    public bool IsTerm { get; }
    public int AbsoluteStart { get; }
    public int Length { get; }
    public ImmutableArray<string> Variables { get; }

    public string FullLookupKey => Attribute is null ? Id : $"{Id}.{Attribute}";
    public string EntryId => IsTerm ? "-" + Id : Id;
}

internal static class FluentSourceScanner
{
    public const string DefaultBaseLocale = "en";
    public const string LegacyBaseLocale = "en-US";

    public static bool IsLocaleFtlPath(string? path) =>
        path is not null &&
        path.EndsWith(".ftl", StringComparison.OrdinalIgnoreCase) &&
        path.Replace('\\', '/').IndexOf("/locales/", StringComparison.OrdinalIgnoreCase) >= 0;

    public static string GetLocaleCodeFromPath(string path) =>
        Path.GetFileNameWithoutExtension(path);

    public static ImmutableArray<FluentEntrySpan> ScanEntries(string content)
    {
        if (string.IsNullOrEmpty(content))
            return ImmutableArray<FluentEntrySpan>.Empty;

        var rawItems = new List<(string Id, string? Attribute, bool IsTerm, int Start, int Length, StringBuilder Body)>();
        string? currentMessageId = null;

        var index = 0;
        var len = content.Length;
        while (index < len)
        {
            var lineStart = index;
            var lineEnd = content.IndexOf('\n', index);
            if (lineEnd < 0)
            {
                lineEnd = len;
                index = len;
            }
            else
            {
                index = lineEnd + 1;
            }

            if (lineEnd > lineStart && content[lineEnd - 1] == '\r')
                lineEnd--;

            var contentStart = lineStart;
            if (contentStart == 0 && contentStart < lineEnd && content[contentStart] == '\uFEFF')
                contentStart++;

            if (contentStart >= lineEnd)
                continue;

            var first = content[contentStart];
            if (first == '#')
                continue;

            if (!char.IsWhiteSpace(first))
            {
                if (first == '*' || first == '[')
                {
                    currentMessageId = null;
                    continue;
                }

                var isTerm = first == '-';
                var idStart = isTerm ? contentStart + 1 : contentStart;
                var eqIndex = content.IndexOf('=', idStart, lineEnd - idStart);
                if (eqIndex <= idStart)
                {
                    currentMessageId = null;
                    continue;
                }

                var idEnd = eqIndex;
                while (idEnd > idStart && char.IsWhiteSpace(content[idEnd - 1]))
                    idEnd--;

                if (idEnd <= idStart)
                {
                    currentMessageId = null;
                    continue;
                }

                var id = content.Substring(idStart, idEnd - idStart);
                var body = new StringBuilder();
                if (eqIndex + 1 < lineEnd)
                    body.Append(content, eqIndex + 1, lineEnd - (eqIndex + 1));

                rawItems.Add((id, null, isTerm, idStart, idEnd - idStart, body));
                currentMessageId = isTerm ? null : id;
            }
            else
            {
                var pos = contentStart;
                while (pos < lineEnd && char.IsWhiteSpace(content[pos]))
                    pos++;

                if (pos < lineEnd && content[pos] == '.' && currentMessageId is not null)
                {
                    var attrStart = pos + 1;
                    var eqIndex = content.IndexOf('=', attrStart, lineEnd - attrStart);
                    if (eqIndex > attrStart)
                    {
                        var attrEnd = eqIndex;
                        while (attrEnd > attrStart && char.IsWhiteSpace(content[attrEnd - 1]))
                            attrEnd--;

                        if (attrEnd > attrStart)
                        {
                            var attr = content.Substring(attrStart, attrEnd - attrStart);
                            var body = new StringBuilder();
                            if (eqIndex + 1 < lineEnd)
                                body.Append(content, eqIndex + 1, lineEnd - (eqIndex + 1));

                            rawItems.Add((currentMessageId, attr, false, attrStart, attrEnd - attrStart, body));
                            continue;
                        }
                    }
                }

                if (rawItems.Count > 0)
                {
                    var last = rawItems[rawItems.Count - 1];
                    last.Body.Append('\n').Append(content, contentStart, lineEnd - contentStart);
                }
            }
        }

        var builder = ImmutableArray.CreateBuilder<FluentEntrySpan>(rawItems.Count);
        foreach (var item in rawItems)
        {
            var bodyText = item.Body.ToString();
            if (!item.IsTerm && item.Attribute is null && string.IsNullOrWhiteSpace(bodyText))
                continue;

            var vars = item.IsTerm
                ? ImmutableArray<string>.Empty
                : ExtractVariables(bodyText);
            builder.Add(new FluentEntrySpan(item.Id, item.Attribute, item.IsTerm, item.Start, item.Length, vars));
        }

        return builder.ToImmutable();
    }

    public static ImmutableArray<string> ExtractVariables(string patternBody)
    {
        if (string.IsNullOrEmpty(patternBody) || patternBody.IndexOf('$') < 0)
            return ImmutableArray<string>.Empty;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = ImmutableArray.CreateBuilder<string>();
        var braceDepth = 0;
        var inString = false;

        for (var i = 0; i < patternBody.Length; i++)
        {
            var ch = patternBody[i];
            if (inString)
            {
                if (ch == '\\' && i + 1 < patternBody.Length)
                {
                    i++;
                }
                else if (ch == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (ch == '{')
            {
                braceDepth++;
                continue;
            }

            if (ch == '}')
            {
                if (braceDepth > 0)
                    braceDepth--;
                continue;
            }

            if (braceDepth <= 0)
                continue;

            if (ch == '"')
            {
                inString = true;
                continue;
            }

            if (ch == '$' && i + 1 < patternBody.Length && IsAsciiLetter(patternBody[i + 1]))
            {
                var start = i + 1;
                var end = start + 1;
                while (end < patternBody.Length && IsFluentIdentPart(patternBody[end]))
                    end++;

                var varName = patternBody.Substring(start, end - start);
                if (seen.Add(varName))
                    ordered.Add(varName);

                i = end - 1;
            }
        }

        return ordered.ToImmutable();
    }

    private static bool IsAsciiLetter(char c) =>
        c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');

    private static bool IsFluentIdentPart(char c) =>
        IsAsciiLetter(c) || c is (>= '0' and <= '9') or '_' or '-';
}
