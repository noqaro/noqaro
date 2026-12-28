using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Logging;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using R3;
using Zio;

namespace Noqaro.Workbench.Features.Privacy;

public static class PrivacySettings
{
    public static readonly Setting<bool> GlobalPrivacyControl = new(
        HostContract.WorkbenchOwner,
        "privacy.global-privacy-control",
        true);
}

internal static partial class PrivacyLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Reset device identity to a new anonymous identifier {DeviceId}.")]
    public static partial void DeviceIdentityReset(ILogger logger, [PrivateData] string deviceId);
}

internal sealed class DeviceIdentityService : IDisposable
{
    private const string FileName = "device-identity.json";
    private const int SeedLength = 32;

    private readonly IFileSystemAsync _fs;
    private readonly UPath _storagePath;
    private readonly string _productSlug;
    private readonly SettingsService _settings;
    private readonly ILogger<DeviceIdentityService> _logger;
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly ReactiveProperty<byte[]> _seed;
    private readonly ReadOnlyReactiveProperty<string> _hostDeviceId;
    private readonly ReadOnlyReactiveProperty<bool> _gpc;

    public DeviceIdentityService(
        AppHome home,
        ProductIdentity product,
        SettingsService settings,
        ILogger<DeviceIdentityService> logger,
        byte[] initialSeed)
    {
        ArgumentNullException.ThrowIfNull(initialSeed);
        if (initialSeed.Length != SeedLength)
            throw new ArgumentException($"Expected a {SeedLength}-byte seed.", nameof(initialSeed));

        _fs = home.RootFileSystem;
        _storagePath = home.RootPath / FileName;
        _productSlug = product.Slug;
        _settings = settings;
        _logger = logger;

        _seed = new ReactiveProperty<byte[]>(initialSeed);
        _hostDeviceId = _seed
            .Select(seed => DeriveUuidV8(seed, $"noqaro.device-id.v1:host:{_productSlug}"))
            .ToReadOnlyReactiveProperty(DeriveUuidV8(initialSeed, $"noqaro.device-id.v1:host:{_productSlug}"));
        _gpc = _settings.Observe(PrivacySettings.GlobalPrivacyControl);
    }

    public static async Task<DeviceIdentityService> CreateAsync(
        AppHome home,
        ProductIdentity product,
        SettingsService settings,
        ILogger<DeviceIdentityService> logger,
        CancellationToken cancellationToken = default) =>
        new(home, product, settings, logger, await LoadOrCreateSeedAsync(home, cancellationToken).ConfigureAwait(false));

    public static Task<byte[]> LoadOrCreateSeedAsync(AppHome home, CancellationToken cancellationToken = default) =>
        LoadOrCreateSeedAsync(home.RootFileSystem, home.RootPath / FileName, cancellationToken);

    public ReadOnlyReactiveProperty<string> HostDeviceId => _hostDeviceId;

    public ReadOnlyReactiveProperty<bool> GlobalPrivacyControl => _gpc;

    public ReadOnlyReactiveProperty<string> CreateScopedDeviceId(ExtensionId owner)
    {
        var domain = $"noqaro.device-id.v1:ext:{_productSlug}:{owner.Value}";
        var initial = DeriveUuidV8(_seed.CurrentValue, domain);
        return _seed.Select(seed => DeriveUuidV8(seed, domain)).ToReadOnlyReactiveProperty(initial);
    }

    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var nextSeed = RandomNumberGenerator.GetBytes(SeedLength);
            await PersistSeedAsync(_fs, _storagePath, nextSeed, cancellationToken).ConfigureAwait(false);
            _seed.Value = nextSeed;
            PrivacyLog.DeviceIdentityReset(_logger, _hostDeviceId.CurrentValue);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public Task SetGlobalPrivacyControlAsync(bool enabled, CancellationToken cancellationToken = default) =>
        _settings.SetAsync(PrivacySettings.GlobalPrivacyControl, enabled, cancellationToken);

    internal static string DeriveUuidV8(ReadOnlySpan<byte> masterSeed, string domain)
    {
        Span<byte> domainBytes = domain.Length <= 256
            ? stackalloc byte[Encoding.UTF8.GetMaxByteCount(domain.Length)]
            : new byte[Encoding.UTF8.GetMaxByteCount(domain.Length)];
        int domainLen = Encoding.UTF8.GetBytes(domain, domainBytes);

        Span<byte> mac = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(masterSeed, domainBytes[..domainLen], mac);

        Span<byte> uuid = mac[..16];
        // RFC 9562 UUIDv8: version = 8 (bits 48..51), variant = 10xx (bits 64..65).
        uuid[6] = (byte)((uuid[6] & 0x0F) | 0x80);
        uuid[8] = (byte)((uuid[8] & 0x3F) | 0x80);

        return new Guid(uuid, bigEndian: true).ToString("D");
    }

    private static async Task<byte[]> LoadOrCreateSeedAsync(IFileSystemAsync fs, UPath path, CancellationToken ct)
    {
        if (await ReadSeedAsync(fs, path, ct).ConfigureAwait(false) is { } existing)
            return existing;

        var fresh = RandomNumberGenerator.GetBytes(SeedLength);
        await PersistSeedAsync(fs, path, fresh, ct).ConfigureAwait(false);
        return fresh;
    }

    private static async Task<byte[]?> ReadSeedAsync(IFileSystemAsync fs, UPath path, CancellationToken ct)
    {
        if (!await fs.FileExistsAsync(path, ct).ConfigureAwait(false))
            return null;

        try
        {
            var json = await fs.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            var doc = JsonSerializer.Deserialize<DeviceIdentityFile>(json);
            if (doc is null || string.IsNullOrWhiteSpace(doc.Seed))
                return null;

            var bytes = Convert.FromBase64String(doc.Seed);
            return bytes.Length == SeedLength ? bytes : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task PersistSeedAsync(IFileSystemAsync fs, UPath path, byte[] seed, CancellationToken ct)
    {
        var parent = path.GetDirectory();
        if (!parent.IsNull && !await fs.DirectoryExistsAsync(parent, ct).ConfigureAwait(false))
            await fs.CreateDirectoryAsync(parent, ct).ConfigureAwait(false);

        var temp = parent / $"{path.GetName()}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(new DeviceIdentityFile(1, Convert.ToBase64String(seed)));
        await fs.WriteAllTextAsync(temp, json, Encoding.UTF8, ct).ConfigureAwait(false);
        if (await fs.FileExistsAsync(path, ct).ConfigureAwait(false))
            await fs.ReplaceFileAsync(temp, path, default, ignoreMetadataErrors: true, ct).ConfigureAwait(false);
        else
            await fs.MoveFileAsync(temp, path, ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _hostDeviceId.Dispose();
        _seed.Dispose();
        _ioGate.Dispose();
    }

    private sealed record DeviceIdentityFile(int SchemaVersion, string Seed);
}
