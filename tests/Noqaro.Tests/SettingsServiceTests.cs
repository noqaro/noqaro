using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Shell.Chrome;
using Xunit;
using Zio;

namespace Noqaro.Tests;

public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"noqaro-settings-{Guid.NewGuid():N}");

    private static ExtensionContributionSet WithSetting(ExtensionId owner, SettingDefinition setting) =>
        new(
            owner,
            [],
            [],
            [new SettingContributionItem(setting)],
            [],
            [],
            [],
            [],
            []);

    [Fact]
    public async Task SetAsync_PersistsChangesImmediatelyAcrossReload()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_tempRoot);

        var owner = new ExtensionId("acme.persist");
        var fontSize = new Setting<int>(owner, "font-size", 14);

        await using var home = new AppHome(_tempRoot);
        using var storage = new SettingsFileStore(home);
        using var settings = new SettingsService(storage, NullLogger<SettingsService>.Instance);
        await settings.InitializeAsync(ct);

        settings.RegisterDefinitions([fontSize]);

        var observed = settings.Observe(fontSize);
        Assert.Equal(14, observed.CurrentValue);

        await settings.SetAsync(fontSize, 18, ct);
        Assert.Equal(18, settings.Get(fontSize));
        Assert.Equal(18, observed.CurrentValue);

        // Reload in a fresh SettingsService against the same AppHome
        using var storage2 = new SettingsFileStore(home);
        using var settings2 = new SettingsService(storage2, NullLogger<SettingsService>.Instance, [fontSize]);
        await settings2.InitializeAsync(ct);
        Assert.Equal(18, settings2.Get(fontSize));
    }

    [Fact]
    public async Task ScopedSettings_EnforcesOwnerIsolation_AndStopsObservingAfterDispose()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_tempRoot);

        var ownerA = new ExtensionId("acme.a");
        var ownerB = new ExtensionId("acme.b");
        var settingA = new Setting<string>(ownerA, "key", "v1");
        var settingB = new Setting<string>(ownerB, "key", "b1");

        await using var home = new AppHome(_tempRoot);
        using var storage = new SettingsFileStore(home);
        using var settings = new SettingsService(storage, NullLogger<SettingsService>.Instance, [settingA, settingB]);
        await settings.InitializeAsync(ct);

        var scopedA = settings.CreateScoped(ownerA);
        Assert.Equal("v1", scopedA.Get(settingA));
        Assert.Throws<UnauthorizedAccessException>(() => scopedA.Get(settingB));
        Assert.Throws<UnauthorizedAccessException>(() => scopedA.Observe(settingB));

        var propA = scopedA.Observe(settingA);
        await scopedA.SetAsync(settingA, "v2", ct);
        Assert.Equal("v2", propA.CurrentValue);

        ((IDisposable)scopedA).Dispose();
        Assert.Throws<ObjectDisposedException>(() => scopedA.Get(settingA));
    }

    [Fact]
    public async Task SettingsViewModel_ShowsOnlyExplicitPages_AndUiStateStorePersistsOutsideSettingsJson()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_tempRoot);

        var headlessOwner = new ExtensionId("acme.headless.only");
        var headlessSetting = new Setting<bool>(headlessOwner, "enabled", true);

        using var registry = new ContributionRegistry();
        await using var home = new AppHome(_tempRoot);
        using var storage = new SettingsFileStore(home);
        using var settings = new SettingsService(
            storage,
            NullLogger<SettingsService>.Instance,
            [AppearanceSettings.Language, headlessSetting]);
        await settings.InitializeAsync(ct);

        registry.Mount(AppearanceSettings.Language.Id.Owner, WithSetting(AppearanceSettings.Language.Id.Owner, AppearanceSettings.Language));
        registry.Mount(headlessOwner, WithSetting(headlessOwner, headlessSetting));

        using var l10n = new LocalizationService(NullLogger<LocalizationService>.Instance);
        using var l10nSub = l10n.BindPreference(settings.Observe(AppearanceSettings.Language));

        var product = Noqaro.Tests.Common.TestProduct.Default;
        using var extensions = ExtensionRegistry.CreateOffline(
            home,
            typeof(SettingsViewModel).Assembly,
            ExtensionContributions.Empty,
            product);

        using var vm = new SettingsViewModel(
            extensions,
            registry,
            l10n,
            ImmediateUiDispatcher.Instance,
            product);

        // Extensions registering only Setting<T> without AddSettingsPage must never produce auto-generated fallback nodes
        Assert.Empty(vm.FilteredRootNodes);

        // Machine UI state writes to AppHome.State/ui-state.json without touching AppHome.Config/settings.json
        using (var uiState = await UiStateStore.CreateAsync(home, ct))
        {
            await uiState.SetRecentDirectoriesAsync([ResourceUri.Parse("file:///work/alpha")], ct);
            await uiState.SetCommandPaletteHistoryAsync(["open", "save"], ct);
            await uiState.SetCommandPalettePinnedAsync(["noqaro.workbench/settings.open"], ct);
            await uiState.SetToolWindowOrderAsync(
                ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add("Left", ["noqaro.workbench/explorer"]),
                ct);
        }

        Assert.True(await home.State.FileExistsAsync(UPath.Root / "ui-state.json", TestContext.Current.CancellationToken));
        Assert.False(await home.Config.FileExistsAsync(UPath.Root / AppHomeLayout.SettingsFileName, TestContext.Current.CancellationToken));

        using var reloadedUiState = await UiStateStore.CreateAsync(home, ct);
        Assert.Single(reloadedUiState.RecentDirectories.CurrentValue, ResourceUri.Parse("file:///work/alpha"));
        Assert.Equal(["open", "save"], reloadedUiState.CommandPaletteHistory.CurrentValue);
        Assert.Equal(["noqaro.workbench/settings.open"], reloadedUiState.CommandPalettePinned.CurrentValue);
        Assert.Equal(["noqaro.workbench/explorer"], reloadedUiState.ToolWindowOrder.CurrentValue["Left"]);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
