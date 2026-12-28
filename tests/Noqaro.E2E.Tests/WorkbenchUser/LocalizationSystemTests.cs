using Avalonia.Headless.XUnit;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.Diagnostics;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Chrome;
using Xunit;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class LocalizationSystemTests
{
    [AvaloniaFact]
    public async Task WorkbenchViewModels_UpdateLabels_OnLiveLocaleSwitch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(showWindow: false, ct: ct);

        var l10n = wb.Get<ILocalization>();
        var settings = wb.Get<SettingsService>();
        var catalog = wb.Get<ContributionCatalog>();
        using var contribVm = new ContributionsViewModel(catalog, ImmediateUiDispatcher.Instance, l10n, Noqaro.Tests.Common.TestProduct.Default);

        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("en"));
        wb.RunJobs();
        Assert.Equal("All Sources", contribVm.SelectedSource?.Label);
        Assert.Equal("Follow System", l10n[Workbench.L10n.CommonFollowSystem]);

        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("zh-Hans"));
        wb.RunJobs();
        Assert.Equal("全部来源", contribVm.SelectedSource?.Label);
        Assert.Equal("跟随系统", l10n[Workbench.L10n.CommonFollowSystem]);

        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("zh-Hant"));
        wb.RunJobs();
        Assert.Equal("全部來源", contribVm.SelectedSource?.Label);
        Assert.Equal("跟隨系統", l10n[Workbench.L10n.CommonFollowSystem]);

        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("en"));
        wb.RunJobs();
        var toggleSidebarNode = FindContributionNodeById(contribVm.RootNodes, "noqaro.workbench/view.toggle-left-sidebar");
        Assert.NotNull(toggleSidebarNode);
        contribVm.SelectedNode = toggleSidebarNode;
        Assert.Equal("Ctrl+B", toggleSidebarNode.DetailSummary);
        Assert.Equal(["Ctrl+B"], contribVm.InspectorSummaryBadges);
        Assert.All(contribVm.InspectorProperties, prop => Assert.DoesNotContain("noqaro.workbench/command-", prop.Value));

        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("zh-Hans"));
        wb.RunJobs();
        toggleSidebarNode = FindContributionNodeById(contribVm.RootNodes, "noqaro.workbench/view.toggle-left-sidebar");
        Assert.NotNull(toggleSidebarNode);
        contribVm.SelectedNode = toggleSidebarNode;
        Assert.Equal("切换左侧边栏", toggleSidebarNode.Name);
        Assert.Equal("Ctrl+B", toggleSidebarNode.DetailSummary);
        Assert.Contains(contribVm.InspectorProperties, prop => prop.Key == "Title" && prop.Value == "切换左侧边栏");
        Assert.DoesNotContain(contribVm.InspectorProperties, prop => prop.Key == "Category");
    }

    private static ContributionTreeNode? FindContributionNodeById(IEnumerable<ContributionTreeNode> nodes, string id)
    {
        foreach (var node in nodes)
        {
            if (node.Entry is { } entry && string.Equals(entry.Id, id, StringComparison.Ordinal))
                return node;

            if (FindContributionNodeById(node.Children, id) is { } match)
                return match;
        }

        return null;
    }
}
