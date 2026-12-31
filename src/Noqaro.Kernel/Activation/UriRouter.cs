using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

using Microsoft.Extensions.Logging;

using Noqaro.Extensibility;
using Noqaro.Kernel.Extensibility;
using Noqaro.Kernel.FileSystem;
using Noqaro.Kernel.Settings;

namespace Noqaro.Kernel.Activation;

public sealed record LaunchArgs(
    string? HomePath,
    ImmutableArray<string> Targets)
{
    public static readonly LaunchArgs Empty = new(null, []);

    public static LaunchArgs Parse(ReadOnlySpan<string> args)
    {
        if (args.IsEmpty)
            return Empty;

        string? homePath = null;
        var targets = ImmutableArray.CreateBuilder<string>();
        var literalOnly = false;

        for (var i = 0; i < args.Length; i++)
        {
            var raw = args[i];
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var arg = raw.Trim();
            if (literalOnly)
            {
                targets.Add(arg);
                continue;
            }

            if (arg == "--")
            {
                literalOnly = true;
                continue;
            }

            if (arg.StartsWith("--home=", StringComparison.Ordinal))
            {
                var value = arg["--home=".Length..].Trim();
                if (value.Length > 0)
                    homePath = value;
                continue;
            }

            if (arg == "--home")
            {
                if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                    homePath = args[++i].Trim();
                continue;
            }

            if (arg.StartsWith("--", StringComparison.Ordinal))
                continue;

            targets.Add(arg);
        }

        return new LaunchArgs(homePath, targets.ToImmutable());
    }

    public ImmutableArray<string> ToRestartArgs() =>
        string.IsNullOrWhiteSpace(HomePath) ? [] : ["--home", HomePath];
}

public sealed record NormalExit(int ExitCode);
public sealed record RestartExit(ImmutableArray<string> Args);
public union AppExit(NormalExit, RestartExit);

public enum ExtensionManageAction
{
    Enable,
    Disable,
    Uninstall,
    Unlink
}

public closed record AppUriIntent;

public sealed record OpenExtensionsIntent(ExtensionId? FocusExtensionId = null) : AppUriIntent;
public sealed record OpenKnowledgeIntent(KnowledgeTopicId TopicId, string? Anchor = null) : AppUriIntent;
public sealed record InstallExtensionPackageIntent(ResourceUri PackageUri) : AppUriIntent;
public sealed record LinkExtensionDirectoryIntent(ResourceUri DirectoryUri) : AppUriIntent;
public sealed record ManageExtensionIntent(ExtensionId ExtensionId, ExtensionManageAction Action) : AppUriIntent;

public sealed record DelegateToExtensionIntent(
    ExtensionId TargetExtensionId,
    string RelativePath,
    string SanitizedQuery,
    string Fragment,
    UriRouteToken Token) : AppUriIntent;

public sealed record UriParsed(AppUriIntent Intent);
public sealed record UriParseRejected(string Reason);
public union UriParseResult(UriParsed, UriParseRejected);

public sealed record UriHandled
{
    private UriHandled() { }
    public static UriHandled Instance { get; } = new();
}

public sealed record UriCanceled
{
    private UriCanceled() { }
    public static UriCanceled Instance { get; } = new();
}

public sealed record UriTargetUnavailable(string Reason);
public sealed record UriRejected(string Reason);
public union UriDispatchResult(UriHandled, UriCanceled, UriTargetUnavailable, UriRejected);

public static class UriParser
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
                    return new UriParseRejected($"Extension package path must end with '{HostContract.PackageFileExtension}'.");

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
            return new UriParseRejected($"Extension URI requires a valid host-issued '{TokenQueryParameterName}' routing credential.");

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

public sealed record UriTokenBinding(
    UriRouteToken Token,
    HostInstanceId HostInstanceId,
    ExtensionId ExtensionId,
    string AllowedPathPrefix,
    DateTimeOffset ExpiresAt,
    bool SingleUse);

public sealed class UriCallbackRegistry(
    ProductIdentity product,
    HostInstanceId? hostInstanceId = null,
    TimeProvider? timeProvider = null) : IDisposable
{
    public static readonly TimeSpan DefaultTimeToLive = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MinTimeToLive = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MaxTimeToLive = TimeSpan.FromHours(24);

    private readonly HostInstanceId _hostInstanceId = hostInstanceId ?? HostInstanceId.New();
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly ProductIdentity _product = product;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, UriTokenBinding> _tokens = new(StringComparer.Ordinal);
    private int _disposed;

    public HostInstanceId HostInstanceId => _hostInstanceId;

    public IUriCallbacks CreateScoped(ExtensionId extensionId) =>
        new ScopedUriCallbacks(extensionId, this);

    private sealed class ScopedUriCallbacks(ExtensionId extensionId, UriCallbackRegistry registry) : IUriCallbacks
    {
        public UriCallbackRegistration Create(UriCallbackOptions? options = null) =>
            registry.Issue(extensionId, options);

        public bool Revoke(UriRouteToken token) =>
            registry.Revoke(token, requiredOwner: extensionId);
    }

    public UriCallbackRegistration Issue(
        ExtensionId extensionId,
        UriCallbackOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!extensionId.IsInitialized)
            throw new ArgumentException("ExtensionId must be initialized.", nameof(extensionId));

        var normalizedPrefix = NormalizeRelativePath(options?.RelativePath);
        var ttl = ClampTtl(options?.TimeToLive ?? DefaultTimeToLive);
        var expiresAt = _time.GetUtcNow() + ttl;
        var singleUse = options?.SingleUse ?? true;

        var rawToken = CreateCryptographicToken();
        var token = new UriRouteToken(rawToken);
        var binding = new UriTokenBinding(
            token,
            _hostInstanceId,
            extensionId,
            normalizedPrefix,
            expiresAt,
            singleUse);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            PurgeExpiredUnlocked(_time.GetUtcNow());
            _tokens[rawToken] = binding;
        }

        var pathSuffix = string.IsNullOrEmpty(normalizedPrefix) ? string.Empty : "/" + normalizedPrefix;
        var callbackUri = new Uri(
            $"{_product.UriScheme}://ext/{extensionId.Value}{pathSuffix}?{UriParser.TokenQueryParameterName}={rawToken}",
            UriKind.Absolute);

        return new UriCallbackRegistration(callbackUri, token, expiresAt, singleUse, () => Revoke(token, requiredOwner: extensionId));
    }

    public bool TryInspect(
        UriRouteToken token,
        ExtensionId expectedExtensionId,
        string relativePath,
        [NotNullWhen(true)] out UriTokenBinding? binding,
        [NotNullWhen(false)] out string? rejectionReason)
    {
        lock (_gate)
            return TryValidateUnlocked(token, expectedExtensionId, relativePath, consumeIfSingleUse: false, out binding, out rejectionReason);
    }

    public bool TryConsume(
        UriRouteToken token,
        ExtensionId expectedExtensionId,
        string relativePath,
        [NotNullWhen(true)] out UriTokenBinding? binding,
        [NotNullWhen(false)] out string? rejectionReason)
    {
        lock (_gate)
            return TryValidateUnlocked(token, expectedExtensionId, relativePath, consumeIfSingleUse: true, out binding, out rejectionReason);
    }

    public bool Revoke(UriRouteToken token, ExtensionId? requiredOwner = null)
    {
        if (!token.IsInitialized)
            return false;

        var raw = token.Reveal();
        lock (_gate)
        {
            if (!_tokens.TryGetValue(raw, out var existing))
                return false;

            if (requiredOwner is { } owner && existing.ExtensionId != owner)
                return false;

            return _tokens.Remove(raw);
        }
    }

    public int RevokeAllForExtension(ExtensionId extensionId)
    {
        lock (_gate)
        {
            var keys = _tokens.Where(kv => kv.Value.ExtensionId == extensionId).Select(static kv => kv.Key).ToArray();
            foreach (var key in keys)
                _tokens.Remove(key);
            return keys.Length;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        lock (_gate)
            _tokens.Clear();
    }

    private bool TryValidateUnlocked(
        UriRouteToken token,
        ExtensionId expectedExtensionId,
        string relativePath,
        bool consumeIfSingleUse,
        [NotNullWhen(true)] out UriTokenBinding? binding,
        [NotNullWhen(false)] out string? rejectionReason)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            binding = null;
            rejectionReason = "URI routing registry is closed.";
            return false;
        }

        if (!token.IsInitialized)
        {
            binding = null;
            rejectionReason = "Missing ephemeral URI routing credential.";
            return false;
        }

        var raw = token.Reveal();
        if (!_tokens.TryGetValue(raw, out var found))
        {
            binding = null;
            rejectionReason = "Invalid, expired, or already-consumed URI routing credential.";
            return false;
        }

        if (_time.GetUtcNow() > found.ExpiresAt)
        {
            _tokens.Remove(raw);
            binding = null;
            rejectionReason = "URI routing credential has expired.";
            return false;
        }

        if (found.ExtensionId != expectedExtensionId)
        {
            binding = null;
            rejectionReason = $"URI routing credential was not issued for extension '{expectedExtensionId.Value}'.";
            return false;
        }

        if (!MatchesAllowedPrefix(found.AllowedPathPrefix, relativePath))
        {
            binding = null;
            rejectionReason = $"URI path '{relativePath}' does not match credential prefix '{found.AllowedPathPrefix}'.";
            return false;
        }

        if (consumeIfSingleUse && found.SingleUse)
            _tokens.Remove(raw);

        binding = found;
        rejectionReason = null;
        return true;
    }

    private void PurgeExpiredUnlocked(DateTimeOffset now)
    {
        var expired = _tokens.Where(kv => kv.Value.ExpiresAt < now).Select(static kv => kv.Key).ToArray();
        foreach (var key in expired)
            _tokens.Remove(key);
    }

    private static bool MatchesAllowedPrefix(string allowedPrefix, string incomingRelativePath)
    {
        if (string.IsNullOrEmpty(allowedPrefix))
            return true;

        if (string.Equals(incomingRelativePath, allowedPrefix, StringComparison.OrdinalIgnoreCase))
            return true;

        return incomingRelativePath.StartsWith(allowedPrefix + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return string.Empty;

        var trimmed = relativePath.Trim().Trim('/');
        if (trimmed.Contains('\0') || trimmed.Contains('\\'))
            throw new ArgumentException($"Invalid relative URI callback path '{relativePath}'.", nameof(relativePath));

        foreach (var segment in trimmed.Split('/'))
        {
            if (string.IsNullOrEmpty(segment) || segment is "." or ".." || segment.Any(char.IsControl))
                throw new ArgumentException($"Illegal segment '{segment}' in callback path.", nameof(relativePath));
        }

        return trimmed;
    }

    private static TimeSpan ClampTtl(TimeSpan ttl) =>
        ttl < MinTimeToLive ? MinTimeToLive
        : ttl > MaxTimeToLive ? MaxTimeToLive
        : ttl;

    private static string CreateCryptographicToken()
    {
        Span<byte> bytes = stackalloc byte[24];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}

public sealed record UriInstallDecision(bool Confirmed);
public sealed record UriManageDecision(bool Confirmed, bool PurgeData = false);

public interface IUriPrompts
{
    Task<UriInstallDecision> ConfirmInstallPackageAsync(ExtensionManifest manifest, string packagePath, CancellationToken cancellationToken = default);
    Task<UriInstallDecision> ConfirmLinkDirectoryAsync(ExtensionManifest manifest, string directoryPath, CancellationToken cancellationToken = default);
    Task<UriInstallDecision> ConfirmReplaceExtensionAsync(ExtensionManifest existing, ExtensionManifest incoming, CancellationToken cancellationToken = default);
    Task<UriManageDecision> ConfirmManageExtensionAsync(ExtensionRecord record, ExtensionManageAction action, CancellationToken cancellationToken = default);
    Task<bool> ConfirmExtensionCallbackAsync(ExtensionRecord record, UriCallbackContext context, CancellationToken cancellationToken = default);
    Task ShowNoticeAsync(string title, string message, MessageKind kind, CancellationToken cancellationToken = default);
}

public sealed class NullUriPrompts : IUriPrompts
{
    private NullUriPrompts() { }
    public static NullUriPrompts Instance { get; } = new();

    public Task<UriInstallDecision> ConfirmInstallPackageAsync(ExtensionManifest manifest, string packagePath, CancellationToken cancellationToken = default) =>
        Task.FromResult(new UriInstallDecision(false));
    public Task<UriInstallDecision> ConfirmLinkDirectoryAsync(ExtensionManifest manifest, string directoryPath, CancellationToken cancellationToken = default) =>
        Task.FromResult(new UriInstallDecision(false));
    public Task<UriInstallDecision> ConfirmReplaceExtensionAsync(ExtensionManifest existing, ExtensionManifest incoming, CancellationToken cancellationToken = default) =>
        Task.FromResult(new UriInstallDecision(false));
    public Task<UriManageDecision> ConfirmManageExtensionAsync(ExtensionRecord record, ExtensionManageAction action, CancellationToken cancellationToken = default) =>
        Task.FromResult(new UriManageDecision(false));
    public Task<bool> ConfirmExtensionCallbackAsync(ExtensionRecord record, UriCallbackContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);
    public Task ShowNoticeAsync(string title, string message, MessageKind kind, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

public sealed class UriRouter(
    ContributionRegistry contributions,
    UriCallbackRegistry callbacks,
    ExtensionService extensions,
    FileSystemRegistry fileSystems,
    ISettings settings,
    ILogger<UriRouter> logger,
    ProductIdentity product,
    IHostNavigator? navigator = null,
    IUriPrompts? prompts = null,
    IKnowledgeBase? knowledgeBase = null,
    Setting<bool>? developerModeSetting = null)
{
    private readonly IHostNavigator _navigator = navigator ?? NullHostNavigator.Instance;
    private readonly IUriPrompts _prompts = prompts ?? NullUriPrompts.Instance;
    private readonly Setting<bool> _developerModeSetting = developerModeSetting ?? KernelSettings.DeveloperMode;

    public async Task<UriDispatchResult> DispatchUriAsync(string rawUri, CancellationToken cancellationToken = default)
    {
        var parseResult = UriParser.Parse(rawUri, product.UriScheme);
        if (parseResult.Value is UriParseRejected rejected)
        {
            logger.LogWarning("Rejected malformed application URI: {Reason}", rejected.Reason);
            await _prompts.ShowNoticeAsync(
                $"Invalid {product.DisplayName} Link",
                rejected.Reason,
                MessageKind.Warning,
                cancellationToken).ConfigureAwait(false);
            return new UriRejected(rejected.Reason);
        }

        var parsed = (UriParsed)parseResult.Value;
        return await DispatchIntentAsync(parsed.Intent, cancellationToken).ConfigureAwait(false);
    }

    public Task<UriDispatchResult> DispatchIntentAsync(
        AppUriIntent intent,
        CancellationToken cancellationToken = default) =>
        intent switch
        {
            OpenExtensionsIntent open => HandleOpenExtensionsAsync(open, cancellationToken),
            OpenKnowledgeIntent openKb => HandleOpenKnowledgeAsync(openKb, cancellationToken),
            InstallExtensionPackageIntent install => HandleInstallPackageAsync(install, cancellationToken),
            LinkExtensionDirectoryIntent link => HandleLinkDirectoryAsync(link, cancellationToken),
            ManageExtensionIntent manage => HandleManageAsync(manage, cancellationToken),
            DelegateToExtensionIntent delegated => HandleDelegatedExtensionAsync(delegated, cancellationToken)
        };

    private async Task<UriDispatchResult> HandleOpenKnowledgeAsync(
        OpenKnowledgeIntent intent,
        CancellationToken cancellationToken)
    {
        await _navigator.FocusWindowAsync(cancellationToken).ConfigureAwait(false);
        if (knowledgeBase is not { } kb)
            return new UriTargetUnavailable("Knowledge base service is not available.");

        var openResult = await kb.OpenAsync(intent.TopicId, intent.Anchor).ConfigureAwait(false);
        return openResult switch
        {
            KnowledgeOpened => UriHandled.Instance,
            KnowledgeTopicNotFound notFound => new UriTargetUnavailable($"Knowledge topic '{notFound.TopicId}' was not found.")
        };
    }

    private async Task<UriDispatchResult> HandleOpenExtensionsAsync(
        OpenExtensionsIntent intent,
        CancellationToken cancellationToken)
    {
        await _navigator.OpenExtensionsAsync(intent.FocusExtensionId, cancellationToken).ConfigureAwait(false);
        return UriHandled.Instance;
    }

    private async Task<UriDispatchResult> HandleInstallPackageAsync(
        InstallExtensionPackageIntent intent,
        CancellationToken cancellationToken)
    {
        await _navigator.FocusWindowAsync(cancellationToken).ConfigureAwait(false);

        if (!TryResolveLocalFilePath(intent.PackageUri, out var packagePath, out var pathError))
        {
            await _prompts.ShowNoticeAsync("Cannot Install Extension", pathError, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
            return new UriRejected(pathError);
        }

        ExtensionManifest manifest;
        try
        {
            manifest = await extensions.InspectPackageManifestAsync(packagePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            await _prompts.ShowNoticeAsync("Cannot Install Extension", ex.Message, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
            return new UriRejected(ex.Message);
        }

        var decision = await _prompts.ConfirmInstallPackageAsync(manifest, packagePath, cancellationToken).ConfigureAwait(false);
        if (!decision.Confirmed)
            return UriCanceled.Instance;

        var installResult = await extensions.InstallPackageAsync(packagePath, overwrite: false, cancellationToken).ConfigureAwait(false);
        if (installResult.Value is ExtensionAlreadyExists exists)
        {
            var replaceDecision = await _prompts.ConfirmReplaceExtensionAsync(exists.Existing, exists.Incoming, cancellationToken).ConfigureAwait(false);
            if (!replaceDecision.Confirmed)
                return UriCanceled.Instance;

            installResult = await extensions.InstallPackageAsync(packagePath, overwrite: true, cancellationToken).ConfigureAwait(false);
        }

        switch (installResult)
        {
            case ExtensionInstallRejected rejected:
                await _prompts.ShowNoticeAsync("Install Rejected", rejected.Reason, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
                return new UriRejected(rejected.Reason);

            case ExtensionStaged staged:
                await _navigator.OpenExtensionsAsync(staged.Entry.Id, cancellationToken).ConfigureAwait(false);
                return UriHandled.Instance;

            case ExtensionAlreadyExists:
                return new UriRejected("Unexpected install result.");
        }

        return new UriRejected("Unexpected install result.");
    }

    private async Task<UriDispatchResult> HandleLinkDirectoryAsync(
        LinkExtensionDirectoryIntent intent,
        CancellationToken cancellationToken)
    {
        if (!settings.Get(_developerModeSetting))
        {
            const string reason = "Developer Mode is turned off. Enable it in Settings > System & Developer before linking development extensions via URI.";
            await _navigator.FocusWindowAsync(cancellationToken).ConfigureAwait(false);
            await _prompts.ShowNoticeAsync("Developer Mode Required", reason, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
            return new UriRejected(reason);
        }

        await _navigator.FocusWindowAsync(cancellationToken).ConfigureAwait(false);

        if (!TryResolveLocalFilePath(intent.DirectoryUri, out var directoryPath, out var pathError))
        {
            await _prompts.ShowNoticeAsync("Cannot Link Extension", pathError, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
            return new UriRejected(pathError);
        }

        ExtensionManifest manifest;
        try
        {
            manifest = extensions.ReadLinkedDirectoryManifest(directoryPath);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            await _prompts.ShowNoticeAsync("Cannot Link Extension", ex.Message, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
            return new UriRejected(ex.Message);
        }

        var decision = await _prompts.ConfirmLinkDirectoryAsync(manifest, directoryPath, cancellationToken).ConfigureAwait(false);
        if (!decision.Confirmed)
            return UriCanceled.Instance;

        var linkResult = await extensions.LinkDirectoryAsync(directoryPath, overwrite: false, cancellationToken).ConfigureAwait(false);
        if (linkResult.Value is ExtensionAlreadyExists exists)
        {
            var replaceDecision = await _prompts.ConfirmReplaceExtensionAsync(exists.Existing, exists.Incoming, cancellationToken).ConfigureAwait(false);
            if (!replaceDecision.Confirmed)
                return UriCanceled.Instance;

            linkResult = await extensions.LinkDirectoryAsync(directoryPath, overwrite: true, cancellationToken).ConfigureAwait(false);
        }

        if (linkResult.Value is ExtensionInstallRejected rejected)
        {
            await _prompts.ShowNoticeAsync("Link Rejected", rejected.Reason, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
            return new UriRejected(rejected.Reason);
        }

        await _navigator.OpenExtensionsAsync(manifest.Id, cancellationToken).ConfigureAwait(false);
        return UriHandled.Instance;
    }

    private bool TryResolveLocalFilePath(ResourceUri resource, out string physicalPath, [NotNullWhen(false)] out string? error)
    {
        if (!fileSystems.TryToLocalPath(resource, out var resolved))
        {
            physicalPath = string.Empty;
            error = $"Only local '{ResourceScheme.File}' resources are supported.";
            return false;
        }

        physicalPath = resolved;
        if (physicalPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            physicalPath = string.Empty;
            error = "UNC network paths are not allowed.";
            return false;
        }

        error = null;
        return true;
    }

    private async Task<UriDispatchResult> HandleManageAsync(
        ManageExtensionIntent intent,
        CancellationToken cancellationToken)
    {
        var record = extensions.TryGetRecord(intent.ExtensionId);
        if (record is null)
        {
            var msg = $"Extension '{intent.ExtensionId.Value}' is not installed.";
            await _navigator.FocusWindowAsync(cancellationToken).ConfigureAwait(false);
            await _prompts.ShowNoticeAsync("Extension Not Found", msg, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
            return new UriTargetUnavailable(msg);
        }

        await _navigator.OpenExtensionsAsync(intent.ExtensionId, cancellationToken).ConfigureAwait(false);

        var decision = await _prompts.ConfirmManageExtensionAsync(record, intent.Action, cancellationToken).ConfigureAwait(false);
        if (!decision.Confirmed)
            return UriCanceled.Instance;

        if (intent.Action is ExtensionManageAction.Uninstall or ExtensionManageAction.Unlink)
        {
            var uninstallResult = intent.Action == ExtensionManageAction.Unlink
                ? await extensions.UnlinkAsync(intent.ExtensionId, cancellationToken).ConfigureAwait(false)
                : await extensions.UninstallAsync(intent.ExtensionId, decision.PurgeData, cancellationToken).ConfigureAwait(false);

            return uninstallResult switch
            {
                ExtensionUninstalled => UriHandled.Instance,
                ExtensionUninstallRejected rejected => new UriRejected(rejected.Reason),
                ExtensionBlockedByDependents blocked => await NotifyAndRejectAsync(
                    "Extension Required by Other Extensions",
                    $"Required by: {string.Join(", ", blocked.Dependents.Select(static d => d.Value))}.",
                    cancellationToken).ConfigureAwait(false),
                ExtensionNotFound => new UriTargetUnavailable($"Extension '{intent.ExtensionId.Value}' was not found.")
            };
        }

        var desiredEnabled = intent.Action == ExtensionManageAction.Enable;
        var toggleResult = await extensions.SetEnabledAsync(intent.ExtensionId, desiredEnabled, cancellationToken).ConfigureAwait(false);
        return toggleResult switch
        {
            ExtensionToggled or ExtensionToggleUnchanged => UriHandled.Instance,
            ExtensionNotFound => new UriTargetUnavailable($"Extension '{intent.ExtensionId.Value}' was not found."),
            ExtensionToggleRejected rejected => await NotifyAndRejectAsync("Extension Update Rejected", rejected.Reason, cancellationToken).ConfigureAwait(false),
            ExtensionBlockedByDependents blocked => await NotifyAndRejectAsync(
                "Extension Required by Other Extensions",
                $"Required by: {string.Join(", ", blocked.Dependents.Select(static d => d.Value))}.",
                cancellationToken).ConfigureAwait(false)
        };
    }

    private async Task<UriDispatchResult> HandleDelegatedExtensionAsync(
        DelegateToExtensionIntent intent,
        CancellationToken cancellationToken)
    {
        if (!callbacks.TryInspect(intent.Token, intent.TargetExtensionId, intent.RelativePath, out _, out var inspectReason))
        {
            logger.LogWarning("Rejected extension URI callback for '{ExtensionId}': {Reason}", intent.TargetExtensionId.Value, inspectReason);
            await _prompts.ShowNoticeAsync("Callback Link Rejected", inspectReason, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
            return new UriRejected(inspectReason);
        }

        var record = extensions.TryGetRecord(intent.TargetExtensionId);
        if (record is null || !record.IsRunning ||
            !contributions.Current.TryGetUriHandler(intent.TargetExtensionId, out var handlerItem))
        {
            var msg = $"Extension '{intent.TargetExtensionId.Value}' is unavailable or does not expose an active URI handler.";
            await _prompts.ShowNoticeAsync("Extension Callback Unavailable", msg, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
            return new UriTargetUnavailable(msg);
        }

        await _navigator.FocusWindowAsync(cancellationToken).ConfigureAwait(false);

        var callbackContext = new UriCallbackContext(
            intent.RelativePath,
            intent.SanitizedQuery,
            intent.Fragment,
            intent.Token);

        var approved = await _prompts.ConfirmExtensionCallbackAsync(record, callbackContext, cancellationToken).ConfigureAwait(false);
        if (!approved)
            return UriCanceled.Instance;

        if (!callbacks.TryConsume(intent.Token, intent.TargetExtensionId, intent.RelativePath, out _, out var consumeReason))
        {
            await _prompts.ShowNoticeAsync("Callback Link Expired", consumeReason, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
            return new UriRejected(consumeReason);
        }

        try
        {
            var handler = contributions.Activate(handlerItem.HandlerFactory);
            await handler.HandleUriAsync(callbackContext, cancellationToken).ConfigureAwait(false);
            return UriHandled.Instance;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Extension '{ExtensionId}' failed while handling URI callback '{Path}'.", intent.TargetExtensionId.Value, intent.RelativePath);
            await _prompts.ShowNoticeAsync("Extension Callback Failed", ex.Message, MessageKind.Error, cancellationToken).ConfigureAwait(false);
            return new UriRejected(ex.Message);
        }
    }

    private async Task<UriDispatchResult> NotifyAndRejectAsync(
        string title,
        string reason,
        CancellationToken cancellationToken)
    {
        await _prompts.ShowNoticeAsync(title, reason, MessageKind.Warning, cancellationToken).ConfigureAwait(false);
        return new UriRejected(reason);
    }
}
