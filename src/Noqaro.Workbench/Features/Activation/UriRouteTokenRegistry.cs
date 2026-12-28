using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Primitives;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Activation;

public sealed record UriTokenBinding(
    UriRouteToken Token,
    HostInstanceId HostInstanceId,
    ExtensionId ExtensionId,
    string AllowedPathPrefix,
    DateTimeOffset ExpiresAt,
    bool SingleUse);

public sealed class UriRouteTokenRegistry(
    ProductIdentity product,
    HostInstanceId? hostInstanceId = null,
    TimeProvider? timeProvider = null) : IExtensionLifecycleParticipant, IDisposable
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

    private sealed class ScopedUriCallbacks(ExtensionId extensionId, UriRouteTokenRegistry registry) : IUriCallbacks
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
            $"{_product.UriScheme}://ext/{extensionId.Value}{pathSuffix}?{AppUriParser.TokenQueryParameterName}={rawToken}",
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
            var keys = _tokens.Where(kv => kv.Value.ExtensionId == extensionId).Select(kv => kv.Key).ToArray();
            foreach (var key in keys)
                _tokens.Remove(key);
            return keys.Length;
        }
    }

    public Task OnExtensionDeactivatedAsync(ExtensionId extensionId, CancellationToken cancellationToken = default)
    {
        RevokeAllForExtension(extensionId);
        return Task.CompletedTask;
    }

    public Task OnExtensionDisabledAsync(ExtensionId extensionId, CancellationToken cancellationToken = default)
    {
        RevokeAllForExtension(extensionId);
        return Task.CompletedTask;
    }

    public Task OnExtensionUninstalledAsync(ExtensionId extensionId, bool purgeData, CancellationToken cancellationToken = default)
    {
        RevokeAllForExtension(extensionId);
        return Task.CompletedTask;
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
        var expired = _tokens.Where(kv => kv.Value.ExpiresAt < now).Select(kv => kv.Key).ToArray();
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

    private static TimeSpan ClampTtl(TimeSpan ttl)
    {
        if (ttl < MinTimeToLive)
            return MinTimeToLive;
        if (ttl > MaxTimeToLive)
            return MaxTimeToLive;
        return ttl;
    }

    private static string CreateCryptographicToken()
    {
        Span<byte> bytes = stackalloc byte[24];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
