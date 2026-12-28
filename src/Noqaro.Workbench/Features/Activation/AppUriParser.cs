using System.Diagnostics.CodeAnalysis;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Activation;

public static class AppUriParser
{
    public const int MaxUriLength = 16_384;
    public const string TokenQueryParameterName = "_token";

    public static UriParseResult Parse(string? rawUri, string expectedScheme)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedScheme);
        var scheme = expectedScheme.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(rawUri))
            return new UriParseRejected("URI cannot be empty.");

        var trimmed = rawUri.Trim();
        if (trimmed.Length > MaxUriLength)
            return new UriParseRejected($"URI exceeds maximum allowed length of {MaxUriLength} characters.");

        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch))
                return new UriParseRejected("URI contains illegal control characters.");
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return new UriParseRejected("Malformed URI syntax.");

        if (!string.Equals(uri.Scheme, scheme, StringComparison.OrdinalIgnoreCase))
            return new UriParseRejected($"Unsupported URI scheme '{uri.Scheme}'; expected '{scheme}'.");

        if (!TryExtractPathSegments(trimmed, uri, out var segments, out var pathError))
            return new UriParseRejected(pathError);

        var queryPairs = ParseRawQueryPairs(uri.Query);

        if (string.Equals(uri.Host, "extensions", StringComparison.OrdinalIgnoreCase))
            return ParseExtensionsRoute(scheme, segments, queryPairs);

        if (string.Equals(uri.Host, "kb", StringComparison.OrdinalIgnoreCase))
            return ParseKnowledgeRoute(scheme, segments, uri.Fragment);

        if (string.Equals(uri.Host, "ext", StringComparison.OrdinalIgnoreCase))
            return ParseExtensionDelegationRoute(scheme, segments, queryPairs, uri.Fragment);

        return new UriParseRejected($"Unsupported URI host '{uri.Host}'. Only 'extensions', 'kb', and 'ext' are supported.");
    }

    private static UriParseResult ParseKnowledgeRoute(string scheme, List<string> segments, string rawFragment)
    {
        if (segments.Count != 2)
            return new UriParseRejected($"'{scheme}://kb/<owner>/<topic>' requires an owner and a topic local-name.");

        string rawId = $"{segments[0]}/{segments[1]}";
        if (!KnowledgeTopicId.TryParse(rawId, null, out KnowledgeTopicId topicId))
            return new UriParseRejected($"Invalid knowledge topic identifier '{rawId}'.");

        string? anchor = string.IsNullOrEmpty(rawFragment)
            ? null
            : Uri.UnescapeDataString(rawFragment.TrimStart('#')).Trim();
        if (string.IsNullOrWhiteSpace(anchor))
            anchor = null;

        return new UriParsed(new OpenKnowledgeIntent(topicId, anchor));
    }

    private static UriParseResult ParseExtensionsRoute(
        string scheme,
        List<string> segments,
        List<(string RawPair, string Key, string Value)> queryPairs)
    {
        if (segments.Count == 0)
            return new UriParsed(new OpenExtensionsIntent());

        var verb = segments[0].ToLowerInvariant();
        switch (verb)
        {
            case "install":
                if (segments.Count != 1)
                    return new UriParseRejected($"'{scheme}://extensions/install' does not accept additional path segments.");

                if (!TryGetSingleQueryValue(queryPairs, "uri", out var rawPackageUri, out var installErr))
                    return new UriParseRejected(installErr);

                if (!TryParseFileResourceUri(rawPackageUri, out var packageUri, out var packageUriErr))
                    return new UriParseRejected(packageUriErr);

                if (!packageUri.Path.FullName.EndsWith(HostContract.PackageFileExtension, StringComparison.OrdinalIgnoreCase))
                {
                    return new UriParseRejected(
                        $"Extension package path must end with '{HostContract.PackageFileExtension}'.");
                }

                return new UriParsed(new InstallExtensionPackageIntent(packageUri));

            case "link":
                if (segments.Count != 1)
                    return new UriParseRejected($"'{scheme}://extensions/link' does not accept additional path segments.");

                if (!TryGetSingleQueryValue(queryPairs, "uri", out var rawDirectoryUri, out var linkErr))
                    return new UriParseRejected(linkErr);

                if (!TryParseFileResourceUri(rawDirectoryUri, out var directoryUri, out var directoryUriErr))
                    return new UriParseRejected(directoryUriErr);

                return new UriParsed(new LinkExtensionDirectoryIntent(directoryUri));

            case "unlink":
                if (segments.Count != 2)
                    return new UriParseRejected($"Expected route '{scheme}://extensions/unlink/<extensionId>'.");

                if (!ExtensionId.TryParse(segments[1], provider: null, out var unlinkId))
                    return new UriParseRejected($"Invalid extension ID '{segments[1]}'.");

                return new UriParsed(new ManageExtensionIntent(unlinkId, ExtensionManageAction.Unlink));

            case "manage":
                if (segments.Count != 2)
                    return new UriParseRejected($"Expected route '{scheme}://extensions/manage/<extensionId>?action=...'.");

                if (!ExtensionId.TryParse(segments[1], provider: null, out var manageId))
                    return new UriParseRejected($"Invalid extension ID '{segments[1]}'.");

                if (!TryGetSingleQueryValue(queryPairs, "action", out var actionText, out var actionErr))
                    return new UriParseRejected(actionErr);

                if (!TryParseManageAction(actionText, out var action))
                    return new UriParseRejected($"Unsupported extension action '{actionText}'; expected enable, disable, uninstall, or unlink.");

                return new UriParsed(new ManageExtensionIntent(manageId, action));

            default:
                if (segments.Count == 1 && ExtensionId.TryParse(segments[0], provider: null, out var focusId))
                    return new UriParsed(new OpenExtensionsIntent(focusId));

                return new UriParseRejected($"Unrecognized '{scheme}://extensions' route '/{string.Join('/', segments)}'.");
        }
    }

    private static UriParseResult ParseExtensionDelegationRoute(
        string scheme,
        List<string> segments,
        List<(string RawPair, string Key, string Value)> queryPairs,
        string rawFragment)
    {
        if (segments.Count == 0)
            return new UriParseRejected($"Expected '{scheme}://ext/<extensionId>/...'.");

        if (!ExtensionId.TryParse(segments[0], provider: null, out var targetExtensionId))
            return new UriParseRejected($"Invalid target extension ID '{segments[0]}'.");

        string? tokenRaw = null;
        var sanitizedPairs = new List<string>(queryPairs.Count);
        foreach (var (rawPair, key, value) in queryPairs)
        {
            if (string.Equals(key, TokenQueryParameterName, StringComparison.Ordinal))
            {
                if (tokenRaw is not null)
                    return new UriParseRejected($"Duplicate '{TokenQueryParameterName}' parameter is not allowed.");
                tokenRaw = value;
                continue;
            }

            sanitizedPairs.Add(rawPair);
        }

        if (!UriRouteToken.TryParse(tokenRaw, out var token))
        {
            return new UriParseRejected(
                $"Extension URI requires a valid host-issued '{TokenQueryParameterName}' routing credential.");
        }

        var relativePath = segments.Count > 1
            ? string.Join('/', segments.Skip(1))
            : string.Empty;

        var sanitizedQuery = sanitizedPairs.Count > 0 ? string.Join('&', sanitizedPairs) : string.Empty;
        var fragment = rawFragment.Length > 1 && rawFragment[0] == '#'
            ? rawFragment[1..]
            : rawFragment == "#" ? string.Empty : rawFragment;

        return new UriParsed(new DelegateToExtensionIntent(
            targetExtensionId,
            relativePath,
            sanitizedQuery,
            fragment,
            token));
    }

    private static bool TryExtractPathSegments(
        string rawOriginalUri,
        Uri uri,
        out List<string> segments,
        [NotNullWhen(false)] out string? error)
    {
        segments = [];

        // Validate the raw pre-canonicalization path because System.Uri resolves dot segments (e.g. /../)
        // before exposing uri.AbsolutePath.
        var schemeSep = rawOriginalUri.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep >= 0)
        {
            var authorityStart = schemeSep + 3;
            var pathEnd = rawOriginalUri.IndexOfAny(['?', '#'], authorityStart);
            if (pathEnd < 0)
                pathEnd = rawOriginalUri.Length;

            var slashIndex = rawOriginalUri.IndexOf('/', authorityStart, pathEnd - authorityStart);
            if (slashIndex < 0)
            {
                if (rawOriginalUri.AsSpan(authorityStart, pathEnd - authorityStart).Contains('\\'))
                {
                    error = "Illegal path separator '\\' in URI authority.";
                    return false;
                }
            }
            else
            {
                var rawPath = rawOriginalUri[slashIndex..pathEnd];
                if (!ValidateAndDecodePathSegments(rawPath, decodedSegments: segments, out error))
                    return false;

                error = null;
                return true;
            }
        }

        if (!ValidateAndDecodePathSegments(uri.AbsolutePath, decodedSegments: segments, out error))
            return false;

        error = null;
        return true;
    }

    private static bool ValidateAndDecodePathSegments(
        string pathText,
        List<string> decodedSegments,
        [NotNullWhen(false)] out string? error)
    {
        foreach (var raw in pathText.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(raw);
            }
            catch (UriFormatException)
            {
                error = $"Malformed escape sequence in path segment '{raw}'.";
                return false;
            }

            if (string.IsNullOrEmpty(decoded) ||
                decoded is "." or ".." ||
                decoded.Contains('\0') ||
                decoded.Contains('/') ||
                decoded.Contains('\\'))
            {
                error = $"Illegal path segment '{decoded}' in URI.";
                return false;
            }

            decodedSegments.Add(decoded);
        }

        error = null;
        return true;
    }

    private static List<(string RawPair, string Key, string Value)> ParseRawQueryPairs(string rawQuery)
    {
        var list = new List<(string, string, string)>();
        if (string.IsNullOrEmpty(rawQuery) || rawQuery == "?")
            return list;

        var trimmed = rawQuery[0] == '?' ? rawQuery[1..] : rawQuery;
        foreach (var part in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var rawKey = eq >= 0 ? part[..eq] : part;
            var rawVal = eq >= 0 ? part[(eq + 1)..] : string.Empty;
            var key = Uri.UnescapeDataString(rawKey);
            var val = Uri.UnescapeDataString(rawVal);
            list.Add((part, key, val));
        }

        return list;
    }

    private static bool TryGetSingleQueryValue(
        List<(string RawPair, string Key, string Value)> pairs,
        string name,
        out string value,
        [NotNullWhen(false)] out string? error)
    {
        string? found = null;
        foreach (var (_, key, val) in pairs)
        {
            if (!string.Equals(key, name, StringComparison.Ordinal))
                continue;

            if (found is not null)
            {
                value = string.Empty;
                error = $"Duplicate query parameter '{name}'.";
                return false;
            }

            found = val;
        }

        if (string.IsNullOrWhiteSpace(found) || found.Contains('\0'))
        {
            value = string.Empty;
            error = $"Missing or invalid '{name}' query parameter.";
            return false;
        }

        value = found;
        error = null;
        return true;
    }

    private static bool TryParseManageAction(string actionText, out ExtensionManageAction action)
    {
        if (string.Equals(actionText, "enable", StringComparison.OrdinalIgnoreCase))
        {
            action = ExtensionManageAction.Enable;
            return true;
        }

        if (string.Equals(actionText, "disable", StringComparison.OrdinalIgnoreCase))
        {
            action = ExtensionManageAction.Disable;
            return true;
        }

        if (string.Equals(actionText, "uninstall", StringComparison.OrdinalIgnoreCase))
        {
            action = ExtensionManageAction.Uninstall;
            return true;
        }

        if (string.Equals(actionText, "unlink", StringComparison.OrdinalIgnoreCase))
        {
            action = ExtensionManageAction.Unlink;
            return true;
        }

        action = default;
        return false;
    }

    private static bool TryParseFileResourceUri(string rawUri, out ResourceUri resource, [NotNullWhen(false)] out string? error)
    {
        if (!ResourceUri.TryParse(rawUri, out resource))
        {
            error = $"Invalid ResourceUri '{rawUri}'; expected 'file:/<absolute-zio-path>'.";
            return false;
        }

        if (resource.Scheme != ResourceScheme.File)
        {
            resource = default;
            error = $"Unsupported resource scheme '{resource.Scheme}'; only '{ResourceScheme.File}' is allowed.";
            return false;
        }

        error = null;
        return true;
    }
}
