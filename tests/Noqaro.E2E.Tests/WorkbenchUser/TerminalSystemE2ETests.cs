using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.Terminal;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Xunit;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class TerminalSystemE2ETests
{
    private sealed class GuardedViewTab(IViewTabContext context) : IViewTab, IGuardClose
    {
        public bool AllowClose { get; set; }
        public IViewTabContext Context => context;

        public void UpdateTitle(string title, string tooltip = "") =>
            context.SetHeader(new ViewTabHeader(title, Tooltip: tooltip));

        public Task<bool> CanCloseAsync() =>
            Task.FromResult(AllowClose);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [AvaloniaFact]
    public async Task ViewTab_ContextHeaderAndCanCloseGuard_WorkEndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);
        var owner = new ExtensionId("test.viewtab.guard");
        var id = new ViewTabId(owner, "guarded");
        GuardedViewTab? createdVm = null;
        wb.Get<Noqaro.Workbench.Localization.LocalizationService>().MountResources(
            owner,
            new Dictionary<string, string> { ["en"] = "default-guarded = Default Guarded" });

        wb.Get<ContributionRegistry>().Mount(owner, ExtensionContributionSet.Empty(owner) with
        {
            ViewTabs =
            [
                new ViewTabContributionItem(
                    new ViewTabEntry(id, new ScopedLocalizationKey(owner, "default-guarded")),
                    typeof(GuardedViewTab),
                    ViewFactory: (_, ctx) =>
                    {
                        createdVm = new GuardedViewTab(ctx);
                        createdVm.UpdateTitle($"Session · {ctx.InstanceKey}", tooltip: $"/work/{ctx.InstanceKey}");
                        return new ViewActivation(createdVm, () => new Border { DataContext = createdVm });
                    })
            ]
        });

        var viewTabs = wb.Get<IViewTabs>();
        var viewTabsSvc = wb.Get<WorkbenchViewTabsService>();
        using var ownerScoped = (IDisposable)viewTabsSvc.CreateScoped(owner);
        var scopedViewTabs = (IViewTabs)ownerScoped;
        var tabHost = wb.Get<WorkbenchTabHost>();
        var isOpen = viewTabs.ObserveOpen(id, "alpha");
        Assert.False(isOpen.CurrentValue);
        Assert.IsType<NoActiveViewTab>(scopedViewTabs.Active.CurrentValue.Value);

        Assert.True(await viewTabs.OpenAsync(id, "alpha"));
        wb.RunJobs();

        var tab = Assert.Single(tabHost.Tabs);
        Assert.Empty(tabHost.DocumentTabs);
        Assert.True(isOpen.CurrentValue);
        var localActive = Assert.IsType<LocalActiveViewTab>(scopedViewTabs.Active.CurrentValue.Value);
        Assert.Equal(id, localActive.Id);
        Assert.Equal("alpha", localActive.InstanceKey);
        Assert.Same(createdVm, localActive.ViewModel);
        var externalActive = Assert.IsType<ExternalActiveViewTab>(viewTabs.Active.CurrentValue.Value);
        Assert.Equal(id, externalActive.Id);

        Assert.NotNull(createdVm);
        Assert.Equal("alpha", createdVm!.Context.InstanceKey);
        Assert.Equal("Session · alpha", tab.Title);
        Assert.Equal("/work/alpha", tab.ResourceAddress);

        // Close blocked by IGuardClose.CanCloseAsync returning false
        createdVm.AllowClose = false;
        Assert.False(await viewTabs.CloseAsync(id, "alpha"));
        wb.RunJobs();
        Assert.Single(tabHost.Tabs);

        // Dynamic header reset & close allowed
        createdVm.Context.ResetHeader();
        wb.RunJobs();
        Assert.Equal("Default Guarded", tab.Title);

        createdVm.AllowClose = true;
        Assert.True(await createdVm.Context.CloseAsync());
        wb.RunJobs();
        Assert.Empty(tabHost.Tabs);
        Assert.False(isOpen.CurrentValue);
        Assert.IsType<NoActiveViewTab>(scopedViewTabs.Active.CurrentValue.Value);
    }

    [AvaloniaFact]
    public async Task TerminalProfileService_MergesCustomProfilesAndUpdatesDefault()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);
        var settings = wb.Get<SettingsService>();
        var profiles = wb.Get<TerminalProfileService>();

        var custom = new CustomTerminalProfile(
            "custom-test",
            "My Custom Shell",
            OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
            ["/c", "echo hi"],
            "${workspace}",
            ImmutableDictionary<string, string>.Empty.Add("NOQARO_TEST", "1"));

        await settings.SetAsync(TerminalSettings.CustomProfiles, [custom]);
        await settings.SetAsync(TerminalSettings.DefaultProfileId, "custom-test");
        wb.RunJobs();

        var resolved = profiles.DefaultProfile;
        Assert.Equal("custom-test", resolved.Id);
        Assert.Equal("My Custom Shell", resolved.DisplayName);
        Assert.False(resolved.IsBuiltIn);
        Assert.Equal("1", resolved.EffectiveEnvironment["NOQARO_TEST"]);
    }
}
