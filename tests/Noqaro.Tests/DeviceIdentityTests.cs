using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Tests.Common;
using Noqaro.Workbench.Configuration;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.Privacy;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Settings;
using Xunit;

namespace Noqaro.Tests;

public sealed class DeviceIdentityTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"noqaro-devid-{Guid.NewGuid():N}");

    [Fact]
    public async Task DeviceIdentity_DerivesRfc9562UuidV8_IsolatesExtensions_PersistsAndResets()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = new AppHome(_tempRoot);
        using var contributions = new ContributionRegistry();
        contributions.Mount(HostContract.WorkbenchOwner, ExtensionContributionSet.Empty(HostContract.WorkbenchOwner) with
        {
            Settings = [new SettingContributionItem(PrivacySettings.GlobalPrivacyControl)]
        });
        var catalog = new SettingsCatalog(contributions);
        using var storage = new FileConfigurationStorage(home, watch: false);
        using var settings = new SettingsService(catalog, storage, NullLogger<SettingsService>.Instance);
        await settings.InitializeAsync(ct);

        string initialHostId;
        string initialExtA;
        using (var service = await DeviceIdentityService.CreateAsync(home, TestProduct.Default, settings, NullLogger<DeviceIdentityService>.Instance, ct))
        {
            initialHostId = service.HostDeviceId.CurrentValue;
            using var extA = service.CreateScopedDeviceId(new ExtensionId("acme.alpha"));
            using var extB = service.CreateScopedDeviceId(new ExtensionId("acme.beta"));

            initialExtA = extA.CurrentValue;
            var initialExtB = extB.CurrentValue;

            AssertValidUuidV8(initialHostId);
            AssertValidUuidV8(initialExtA);
            AssertValidUuidV8(initialExtB);

            // Host and each extension get distinct, unlinkable identifiers
            Assert.NotEqual(initialHostId, initialExtA);
            Assert.NotEqual(initialHostId, initialExtB);
            Assert.NotEqual(initialExtA, initialExtB);

            // GlobalPrivacyControl defaults to true and updates reactively
            Assert.True(service.GlobalPrivacyControl.CurrentValue);
            await service.SetGlobalPrivacyControlAsync(false, ct);
            Assert.False(service.GlobalPrivacyControl.CurrentValue);
        }

        // Reloading from disk preserves exact identifiers
        using (var reloaded = await DeviceIdentityService.CreateAsync(home, TestProduct.Default, settings, NullLogger<DeviceIdentityService>.Instance, ct))
        {
            using var extA = reloaded.CreateScopedDeviceId(new ExtensionId("acme.alpha"));
            Assert.Equal(initialHostId, reloaded.HostDeviceId.CurrentValue);
            Assert.Equal(initialExtA, extA.CurrentValue);

            // Reset rotates host and all scoped extension identifiers atomically
            await reloaded.ResetAsync(ct);
            AssertValidUuidV8(reloaded.HostDeviceId.CurrentValue);
            AssertValidUuidV8(extA.CurrentValue);
            Assert.NotEqual(initialHostId, reloaded.HostDeviceId.CurrentValue);
            Assert.NotEqual(initialExtA, extA.CurrentValue);
        }
    }

    private static void AssertValidUuidV8(string value)
    {
        Assert.Equal(value.ToLowerInvariant(), value);
        Assert.True(Guid.TryParseExact(value, "D", out var guid));
        Span<byte> bytes = stackalloc byte[16];
        guid.TryWriteBytes(bytes, bigEndian: true, out _);
        Assert.Equal(8, bytes[6] >> 4);
        Assert.Equal(0b10, bytes[8] >> 6);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
