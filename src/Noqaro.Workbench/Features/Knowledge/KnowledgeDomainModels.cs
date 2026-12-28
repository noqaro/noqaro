using System.Collections.Immutable;
using System.Globalization;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Features.Knowledge;

public sealed record KnowledgeFrontMatter(
    string? Title,
    string? Summary,
    int Order,
    ImmutableArray<string> Keywords,
    bool Hidden)
{
    public static KnowledgeFrontMatter Empty { get; } = new(null, null, int.MaxValue, [], false);
}

public sealed record KnowledgeParsedMarkdownMeta(
    KnowledgeFrontMatter FrontMatter,
    string DerivedTitle,
    string BodyWithoutFrontMatter,
    ImmutableArray<string> Headings);

public static class KnowledgeFrontMatterParser
{
    public static KnowledgeParsedMarkdownMeta Parse(string markdown, string fallbackTitle)
    {
        if (string.IsNullOrEmpty(markdown))
            return new KnowledgeParsedMarkdownMeta(KnowledgeFrontMatter.Empty, fallbackTitle, string.Empty, []);

        string body = markdown;
        KnowledgeFrontMatter fm = KnowledgeFrontMatter.Empty;

        ReadOnlySpan<char> span = markdown.AsSpan();
        if (span.StartsWith("---"))
        {
            int firstLineEnd = span.IndexOf('\n');
            if (firstLineEnd > 0 && span[..firstLineEnd].Trim().SequenceEqual("---"))
            {
                int pos = firstLineEnd + 1;
                string? title = null;
                string? summary = null;
                int order = int.MaxValue;
                bool hidden = false;
                var keywords = ImmutableArray.CreateBuilder<string>();

                while (pos < span.Length)
                {
                    int nextNl = span[pos..].IndexOf('\n');
                    int lineEnd = nextNl < 0 ? span.Length : pos + nextNl;
                    ReadOnlySpan<char> line = span[pos..lineEnd].Trim();

                    if (line.SequenceEqual("---"))
                    {
                        body = nextNl < 0 ? string.Empty : markdown[(lineEnd + 1)..];
                        fm = new KnowledgeFrontMatter(title, summary, order, keywords.ToImmutable(), hidden);
                        break;
                    }

                    int colon = line.IndexOf(':');
                    if (colon > 0)
                    {
                        ReadOnlySpan<char> key = line[..colon].Trim();
                        ReadOnlySpan<char> val = line[(colon + 1)..].Trim();

                        if (key.Equals("title", StringComparison.OrdinalIgnoreCase))
                            title = Unquote(val);
                        else if (key.Equals("summary", StringComparison.OrdinalIgnoreCase))
                            summary = Unquote(val);
                        else if (key.Equals("order", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, CultureInfo.InvariantCulture, out int parsedOrder))
                            order = parsedOrder;
                        else if (key.Equals("hidden", StringComparison.OrdinalIgnoreCase) && bool.TryParse(val, out bool parsedHidden))
                            hidden = parsedHidden;
                        else if (key.Equals("keywords", StringComparison.OrdinalIgnoreCase))
                            ParseKeywords(val, keywords);
                    }

                    pos = nextNl < 0 ? span.Length : lineEnd + 1;
                }
            }
        }

        string? firstH1 = null;
        var headings = ImmutableArray.CreateBuilder<string>();
        bool inFence = false;
        ReadOnlySpan<char> bodySpan = body.AsSpan();
        int bPos = 0;
        while (bPos < bodySpan.Length)
        {
            int nl = bodySpan[bPos..].IndexOf('\n');
            int lineEnd = nl < 0 ? bodySpan.Length : bPos + nl;
            ReadOnlySpan<char> trimmed = bodySpan[bPos..lineEnd].Trim();

            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
            {
                inFence = !inFence;
            }
            else if (!inFence && trimmed.Length > 1 && trimmed[0] == '#')
            {
                int hashes = 0;
                while (hashes < trimmed.Length && trimmed[hashes] == '#')
                    hashes++;

                if (hashes <= 6 && hashes < trimmed.Length && trimmed[hashes] == ' ')
                {
                    string headingText = StripHeadingAnchorSuffix(trimmed[(hashes + 1)..].Trim());
                    if (headingText.Length > 0)
                    {
                        if (hashes == 1 && firstH1 is null)
                            firstH1 = headingText;
                        headings.Add(headingText);
                    }
                }
            }

            bPos = nl < 0 ? bodySpan.Length : lineEnd + 1;
        }

        string derivedTitle = !string.IsNullOrWhiteSpace(fm.Title)
            ? fm.Title
            : !string.IsNullOrWhiteSpace(firstH1)
                ? firstH1
                : fallbackTitle;

        return new KnowledgeParsedMarkdownMeta(fm, derivedTitle, body, headings.ToImmutable());
    }

    private static string Unquote(ReadOnlySpan<char> val)
    {
        if (val.Length >= 2 && ((val[0] == '"' && val[^1] == '"') || (val[0] == '\'' && val[^1] == '\'')))
            return val[1..^1].ToString();
        return val.ToString();
    }

    private static void ParseKeywords(ReadOnlySpan<char> val, ImmutableArray<string>.Builder target)
    {
        if (val.Length >= 2 && val[0] == '[' && val[^1] == ']')
            val = val[1..^1];

        while (!val.IsEmpty)
        {
            int comma = val.IndexOf(',');
            ReadOnlySpan<char> item = (comma < 0 ? val : val[..comma]).Trim();
            string cleaned = Unquote(item);
            if (!string.IsNullOrWhiteSpace(cleaned))
                target.Add(cleaned);
            if (comma < 0)
                break;
            val = val[(comma + 1)..];
        }
    }

    private static string StripHeadingAnchorSuffix(ReadOnlySpan<char> heading)
    {
        int brace = heading.LastIndexOf("{#");
        if (brace > 0 && heading[^1] == '}')
            return heading[..brace].Trim().ToString();
        return heading.ToString();
    }
}

public static class KnowledgeTopicPathMapper
{
    public static bool TryMapRelativeMarkdownPath(string relativePath, out string localName, out string? error)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            localName = string.Empty;
            error = "Knowledge file path cannot be empty.";
            return false;
        }

        return Noqaro.Workbench.Runtime.ExtensionArchivePacker.TryMapKnowledgeTopicLocalName(
            relativePath,
            out localName,
            out error);
    }
}

public closed record KnowledgeLinkTarget;

public sealed record KnowledgeAnchorLink(string Anchor) : KnowledgeLinkTarget;

public sealed record KnowledgeTopicLink(KnowledgeTopicId TopicId, string? Anchor = null) : KnowledgeLinkTarget;

public sealed record KnowledgeSettingsLink(SettingsPageId PageId, SettingId? SettingId = null) : KnowledgeLinkTarget;

public sealed record KnowledgeToolWindowLink(ToolWindowId ToolWindowId) : KnowledgeLinkTarget;

public sealed record KnowledgeExtensionsLink(ExtensionId? FocusExtensionId = null) : KnowledgeLinkTarget;

public sealed record KnowledgeCommandLink(CommandId CommandId) : KnowledgeLinkTarget;

public sealed record KnowledgeExternalLink(Uri Url, string DisplayHost, bool IsHttps) : KnowledgeLinkTarget;

public sealed record KnowledgeRejectedLink(string RawHref, string Reason) : KnowledgeLinkTarget;

public static class KnowledgeLinkParser
{
    private static readonly IdnMapping s_idn = new();

    public static KnowledgeLinkTarget Parse(
        string? rawHref,
        KnowledgeTopicId sourceTopicId,
        string? sourceRelativeMarkdownPath,
        string expectedScheme)
    {
        if (string.IsNullOrWhiteSpace(rawHref))
            return new KnowledgeRejectedLink(rawHref ?? string.Empty, "Empty link target.");

        string trimmed = rawHref.Trim();
        foreach (char c in trimmed)
        {
            if (char.IsControl(c))
                return new KnowledgeRejectedLink(trimmed, "Link contains illegal control characters.");
        }

        if (trimmed[0] == '#')
        {
            string anchor = trimmed[1..].Trim();
            return anchor.Length == 0
                ? new KnowledgeRejectedLink(trimmed, "Anchor cannot be empty.")
                : new KnowledgeAnchorLink(anchor);
        }

        string scheme = expectedScheme.Trim().ToLowerInvariant();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? absUri))
        {
            if (string.Equals(absUri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(absUri.Scheme, "http", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(absUri.Host))
                    return new KnowledgeRejectedLink(trimmed, "External URL is missing a host.");

                string displayHost = NormalizeHost(absUri.IdnHost);
                return new KnowledgeExternalLink(
                    absUri,
                    displayHost,
                    string.Equals(absUri.Scheme, "https", StringComparison.OrdinalIgnoreCase));
            }

            if (string.Equals(absUri.Scheme, scheme, StringComparison.OrdinalIgnoreCase))
                return ParseInternalScheme(trimmed, absUri);

            return new KnowledgeRejectedLink(trimmed, $"Unsupported link scheme '{absUri.Scheme}'.");
        }

        return ParseRelativeTopicLink(trimmed, sourceTopicId, sourceRelativeMarkdownPath);
    }

    private static KnowledgeLinkTarget ParseInternalScheme(string rawHref, Uri uri)
    {
        string host = uri.Host.ToLowerInvariant();
        string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? fragment = string.IsNullOrEmpty(uri.Fragment) ? null : Uri.UnescapeDataString(uri.Fragment.TrimStart('#'));
        if (string.IsNullOrWhiteSpace(fragment))
            fragment = null;

        switch (host)
        {
            case "kb":
                if (segments.Length != 2)
                    return new KnowledgeRejectedLink(rawHref, "Expected 'kb/<owner>/<topic>'.");
                string topicRaw = $"{segments[0]}/{segments[1]}";
                if (!KnowledgeTopicId.TryParse(topicRaw, null, out KnowledgeTopicId topicId))
                    return new KnowledgeRejectedLink(rawHref, $"Invalid knowledge topic id '{topicRaw}'.");
                return new KnowledgeTopicLink(topicId, fragment);

            case "settings":
                if (segments.Length != 2)
                    return new KnowledgeRejectedLink(rawHref, "Expected 'settings/<owner>/<page>'.");
                string pageRaw = $"{segments[0]}/{segments[1]}";
                if (!SettingsPageId.TryParse(pageRaw, null, out SettingsPageId pageId))
                    return new KnowledgeRejectedLink(rawHref, $"Invalid settings page id '{pageRaw}'.");
                SettingId? settingId = null;
                if (fragment is not null)
                {
                    string qualifiedSetting = IdentifierGrammar.Qualify(pageId.Owner.Value, fragment);
                    if (SettingId.TryParse(qualifiedSetting, null, out SettingId parsedSetting))
                        settingId = parsedSetting;
                }
                return new KnowledgeSettingsLink(pageId, settingId);

            case "toolwindow":
                if (segments.Length != 2)
                    return new KnowledgeRejectedLink(rawHref, "Expected 'toolwindow/<owner>/<id>'.");
                string twRaw = $"{segments[0]}/{segments[1]}";
                if (!ToolWindowId.TryParse(twRaw, null, out ToolWindowId twId))
                    return new KnowledgeRejectedLink(rawHref, $"Invalid tool window id '{twRaw}'.");
                return new KnowledgeToolWindowLink(twId);

            case "extensions":
                if (segments.Length == 0)
                    return new KnowledgeExtensionsLink();
                if (segments.Length == 1 && ExtensionId.TryParse(segments[0], null, out ExtensionId extId))
                    return new KnowledgeExtensionsLink(extId);
                return new KnowledgeRejectedLink(rawHref, "Expected 'extensions' or 'extensions/<extension-id>'.");

            case "command":
                if (segments.Length != 2)
                    return new KnowledgeRejectedLink(rawHref, "Expected 'command/<owner>/<command>'.");
                string cmdRaw = $"{segments[0]}/{segments[1]}";
                if (!CommandId.TryParse(cmdRaw, null, out CommandId cmdId))
                    return new KnowledgeRejectedLink(rawHref, $"Invalid command id '{cmdRaw}'.");
                return new KnowledgeCommandLink(cmdId);

            default:
                return new KnowledgeRejectedLink(rawHref, $"Unsupported internal link host '{uri.Host}'.");
        }
    }

    private static KnowledgeLinkTarget ParseRelativeTopicLink(
        string rawHref,
        KnowledgeTopicId sourceTopicId,
        string? sourceRelativeMarkdownPath)
    {
        int hashIdx = rawHref.IndexOf('#');
        string pathPart = hashIdx >= 0 ? rawHref[..hashIdx] : rawHref;
        string? anchor = hashIdx >= 0 ? rawHref[(hashIdx + 1)..].Trim() : null;
        if (string.IsNullOrWhiteSpace(anchor))
            anchor = null;

        int queryIdx = pathPart.IndexOf('?');
        if (queryIdx >= 0)
            pathPart = pathPart[..queryIdx];

        string baseDir = string.Empty;
        if (!string.IsNullOrWhiteSpace(sourceRelativeMarkdownPath))
        {
            string normSource = sourceRelativeMarkdownPath.Replace('\\', '/');
            int lastSlash = normSource.LastIndexOf('/');
            if (lastSlash > 0)
                baseDir = normSource[..lastSlash];
        }

        string combined = CombineRelativePath(baseDir, pathPart, out bool escapedRoot);
        if (escapedRoot)
            return new KnowledgeRejectedLink(rawHref, "Relative knowledge link escapes the Knowledge root directory.");

        if (!KnowledgeTopicPathMapper.TryMapRelativeMarkdownPath(combined, out string localName, out string? mapError))
            return new KnowledgeRejectedLink(rawHref, mapError ?? "Invalid relative knowledge link.");

        var resolvedId = new KnowledgeTopicId(sourceTopicId.Owner, localName);
        return new KnowledgeTopicLink(resolvedId, anchor);
    }

    private static string CombineRelativePath(string baseDir, string relative, out bool escapedRoot)
    {
        escapedRoot = false;
        var stack = new List<string>();
        if (!string.IsNullOrEmpty(baseDir))
        {
            foreach (string seg in baseDir.Split('/', StringSplitOptions.RemoveEmptyEntries))
                stack.Add(seg);
        }

        string norm = relative.Replace('\\', '/');
        if (norm.StartsWith('/'))
        {
            stack.Clear();
            norm = norm.TrimStart('/');
        }

        foreach (string seg in norm.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".")
                continue;
            if (seg == "..")
            {
                if (stack.Count == 0)
                {
                    escapedRoot = true;
                    return string.Empty;
                }
                stack.RemoveAt(stack.Count - 1);
                continue;
            }
            stack.Add(seg);
        }

        return string.Join('/', stack);
    }

    private static string NormalizeHost(string host)
    {
        try
        {
            return s_idn.GetAscii(host).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return host.ToLowerInvariant();
        }
    }
}

public closed record KnowledgeCommandGateDecision;

public sealed record AllowKnowledgeCommandSilently : KnowledgeCommandGateDecision
{
    private AllowKnowledgeCommandSilently() { }
    public static AllowKnowledgeCommandSilently Instance { get; } = new();
}

public sealed record RequireKnowledgeCommandConfirmation(bool IsCrossOwner) : KnowledgeCommandGateDecision;

public static class KnowledgeCommandPolicy
{
    public static KnowledgeCommandGateDecision Evaluate(
        ExtensionId sourceTopicOwner,
        CommandId targetCommandId,
        ExtensionId workbenchOwner)
    {
        if (sourceTopicOwner == workbenchOwner && targetCommandId.Owner == workbenchOwner)
            return AllowKnowledgeCommandSilently.Instance;

        return new RequireKnowledgeCommandConfirmation(sourceTopicOwner != targetCommandId.Owner);
    }
}

public sealed record KnowledgeLinkHandled
{
    private KnowledgeLinkHandled() { }
    public static KnowledgeLinkHandled Instance { get; } = new();
}

public sealed record KnowledgeLinkCanceled
{
    private KnowledgeLinkCanceled() { }
    public static KnowledgeLinkCanceled Instance { get; } = new();
}

public sealed record KnowledgeLinkTargetUnavailable(string Reason);

public sealed record KnowledgeLinkRejected(string Reason);

public union KnowledgeLinkDispatchResult(
    KnowledgeLinkHandled,
    KnowledgeLinkCanceled,
    KnowledgeLinkTargetUnavailable,
    KnowledgeLinkRejected);
