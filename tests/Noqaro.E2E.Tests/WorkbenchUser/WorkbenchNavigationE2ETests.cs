using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Noqaro.Jewel.Controls;
using Microsoft.Extensions.DependencyInjection;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Workspace;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Features.CommandPalette;
using Noqaro.Workbench.Features.Commands;
using Noqaro.Workbench.Features.Diagnostics;
using Noqaro.Workbench.Features.FileAssociations;
using Noqaro.Workbench.Features.Keymap;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Features.Workspace;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Notifications;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.ToolWindows;
using Noqaro.Workbench.Shell.Windowing;
using Xunit;

namespace Noqaro.E2E.Tests.WorkbenchUser;

public sealed class WorkbenchNavigationE2ETests
{
    [AvaloniaFact]
    public async Task Workbench_KeyboardPaletteFileExplorerAndNoBuiltInPlainText_EndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var wsDir = wb.CreateWorkspaceDir();
        await File.WriteAllTextAsync(Path.Combine(wsDir, "notes.txt"), "initial text", ct);

        var wsUri = wb.Get<FileSystemRegistry>().FromLocalPath(wsDir);
        var wsService = wb.Get<WorkspaceService>();
        await wsService.CreateWorkspaceAsync("NavTest", activate: true, ct);
        await wsService.MountUriAsync(wsUri, ct: ct);

        var explorer = wb.Get<FileExplorerViewModel>();
        await NoqaroTestWorkbench.WaitUntilAsync(
            () => explorer.Roots.Count == 1 && explorer.Roots[0].Children.Any(c => c.Name == "notes.txt"),
            ct);
        Assert.NotNull(wb.Window.GetVisualDescendants().OfType<FileExplorer>().FirstOrDefault()?.FindDescendantOfType<TreeDataGrid>());

        wb.Window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        wb.RunJobs();
        var store = wb.Get<WorkbenchStore>();
        var palette = wb.Get<CommandPaletteViewModel>();
        Assert.IsType<CommandPaletteOverlay>(store.Current.Overlay.Value);
        Assert.True(palette.IsOpen);

        palette.SearchText = "settings";
        var leftPaneWasVisible = store.Current.LeftPane.IsVisible;
        wb.Get<ToolWindowHost>().TogglePane(ToolWindowLocation.Left);
        Assert.NotEqual(leftPaneWasVisible, store.Current.LeftPane.IsVisible);
        Assert.Equal("settings", palette.SearchText);

        wb.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        wb.RunJobs();
        Assert.IsType<NoOverlay>(store.Current.Overlay.Value);

        Assert.Contains(
            wb.Get<ContributionRegistry>().Current.Documents,
            d => d.Descriptor.ModelId.Value == "noqaro.workbench/text");

        await wb.CloseWindowAsync(ct);
    }

    [AvaloniaFact]
    public async Task Workbench_SettingsToolWindow_Contributions_StatusBar_AndFocusCycling_EndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);
        var window = wb.Window;

        window.KeyPressQwerty(PhysicalKey.Comma, RawInputModifiers.Control);
        wb.RunJobs();

        var mainVm = wb.Get<MainViewModel>();
        Assert.Empty(mainVm.Documents);

        var settingsLauncher = wb.Get<SettingsDialogLauncher>();
        var settingsWindow = settingsLauncher.OpenWindow;
        Assert.NotNull(settingsWindow);

        var settingsView = settingsWindow.GetVisualDescendants().OfType<SettingsView>().FirstOrDefault();
        Assert.NotNull(settingsView);
        Assert.NotNull(settingsView.FindDescendantOfType<TreeView>());
        Assert.NotNull(settingsView.FindDescendantOfType<AppearanceSettingsView>());
        settingsWindow.Close();
        wb.RunJobs();

        foreach (var width in new[] { 800d, 641d, 640d, 680d, 640d, 1280d })
        {
            window.Width = width;
            window.UpdateLayout();
            wb.RunJobs();
        }

        await wb.Get<IViewTabs>().OpenAsync<ContributionsViewModel>();
        wb.RunJobs();

        var contribView = window.GetVisualDescendants().OfType<ContributionsView>().FirstOrDefault();
        Assert.NotNull(contribView);
        Assert.NotNull(contribView.FindDescendantOfType<TreeDataGrid>());
        var contribVm = Assert.IsType<ContributionsViewModel>(contribView.DataContext);
        Assert.Contains(contribVm.RootNodes, n => n.Name == Noqaro.Tests.Common.TestProduct.Default.DisplayName);

        contribVm.SetGroupByKindCommand.Execute(null);
        contribVm.FilterText = "noqaro.workbench/appearance.theme";
        wb.RunJobs();
        Assert.Equal("appearance.theme", contribVm.InspectorTitle);

        var statusTexts = window.GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(tb => tb.Text)
            .Where(t => !string.IsNullOrEmpty(t))
            .ToArray();
        Assert.DoesNotContain(statusTexts, t => t!.Contains("Ln ", StringComparison.Ordinal) && t.Contains("Col ", StringComparison.Ordinal));

        var dock = window.FindControl<Noqaro.Workbench.Shell.Docking.JewelDock>("Dock")!;
        var explorerPane = dock.Panes.First(p => p.Location == Noqaro.Workbench.Shell.Docking.DockLocation.Left && p.IsExpanded);
        explorerPane.Size = 365;
        window.UpdateLayout();
        wb.RunJobs();
        var resizedWidth = explorerPane.Bounds.Width;
        Assert.True(resizedWidth >= 340, $"Expected resized width >= 340, got {resizedWidth}");

        wb.Get<WorkbenchStore>().CloseOverlay();
        wb.RunJobs();
        Assert.Equal(resizedWidth, explorerPane.Bounds.Width);

        Assert.False(dock.ShowStripeLabels);
        await wb.Get<ISettings>().SetAsync(AppearanceSettings.ToolStripeLabels, ToolStripeLabelMode.IconAndText);
        wb.RunJobs();
        Assert.True(dock.ShowStripeLabels);
        await wb.Get<ISettings>().SetAsync(AppearanceSettings.ToolStripeLabels, ToolStripeLabelMode.IconOnly);
        wb.RunJobs();
        Assert.False(dock.ShowStripeLabels);

        window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        wb.RunJobs();
        var palette = window.ActiveCommandPalette!;
        Assert.NotNull(palette);
        Assert.NotNull(palette.FindDescendantOfType<ListBox>());
        var popupContainer = palette.FindDescendantOfType<PopupContainer>();
        Assert.NotNull(popupContainer);
        Assert.NotNull(popupContainer.AdContent);
        Assert.NotEmpty(palette.GetVisualDescendants().OfType<RadioChip>());
        Assert.NotNull(palette.FindDescendantOfType<ToggleChip>());

        var paletteVm = wb.Get<CommandPaletteViewModel>();
        paletteVm.SelectScope(CommandPaletteScope.Tools);
        wb.RunJobs();
        var loc = wb.Get<ILocalization>();
        var expectedExplorerTitle = loc[new LocalizationKey("tool-window-explorer")];
        var expectedExplorerDesc = loc[new LocalizationKey("tool-window-explorer.description")];
        var explorerEntry = Assert.Single(paletteVm.Items, item => item.Title == expectedExplorerTitle);
        Assert.Contains(expectedExplorerDesc, explorerEntry.Subtitle);
        Assert.NotEmpty(palette.GetVisualDescendants().OfType<SpeedSearchHighlightText>());

        paletteVm.SearchText = "> settings";
        wb.RunJobs();
        Assert.True(paletteVm.HasPrefixLock);
        Assert.Equal(CommandPaletteScope.Commands, paletteVm.EffectiveScope);
        Assert.Equal("settings", paletteVm.SearchText);
        paletteVm.ClearPrefixLock();
        wb.RunJobs();
        Assert.False(paletteVm.HasPrefixLock);

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        wb.RunJobs();

        mainVm.Notifications.TogglePopoverCommand.Execute(null);
        wb.RunJobs();
        Assert.True(mainVm.Notifications.IsPopoverOpen);
        Assert.NotNull(window.ActiveNotificationDrawer);
        var notifWin = Assert.IsType<Noqaro.Jewel.Controls.PopupWindow>(window.ActiveNotificationsWindow);
        var notifPopup = Assert.IsType<Noqaro.Jewel.Controls.JewelPopup>(notifWin.Content);
        Assert.True(notifWin.CloseOnDeactivated);
        notifPopup.IsPinned = true;
        Assert.False(notifWin.CloseOnDeactivated);
        Assert.False(notifWin.CloseOnEscape);
        mainVm.Notifications.IsPopoverOpen = false;
        wb.RunJobs();
        Assert.Null(window.ActiveNotificationsWindow);

        var leftPane = dock.Panes.First(p => p.Location == Noqaro.Workbench.Shell.Docking.DockLocation.Left && p.IsExpanded);
        Assert.True(wb.Get<ToolWindowHost>().Show(KnownWorkbenchIds.ToolWindows.Problems));
        wb.RunJobs();
        var bottomPane = dock.Panes.First(p => p.Location == Noqaro.Workbench.Shell.Docking.DockLocation.Bottom && p.IsExpanded);
        var docTabs = window.FindControl<DocumentTabs>("DocumentTabs")!;

        var focusSvc = wb.Get<WindowFocusService>();
        focusSvc.FocusPane(docTabs, isKeyboard: false);
        wb.RunJobs();
        Assert.Contains("pane-focused", docTabs.Classes);
        Assert.DoesNotContain("pane-focused", leftPane.Classes);

        var nextPaneResult = await wb.Get<CommandService>().ExecuteAsync(ViewCommands.FocusNextPaneId, ct);
        Assert.IsType<CommandSucceeded>(nextPaneResult.Value);
        wb.RunJobs();
        Assert.Contains("pane-focused", bottomPane.Classes);
        Assert.Contains("pane-keyboard-focused", bottomPane.Classes);
        Assert.DoesNotContain("pane-focused", docTabs.Classes);

        await wb.CloseWindowAsync(ct);
    }

    [AvaloniaFact]
    public async Task ViewTab_OpensOnce_HidesFileToolbar_DoesNotPolluteOpenWith_AndClosesCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        Assert.False(wb.Get<ContributionRegistry>().Current.TryGetViewTab(new ViewTabId("noqaro.workbench/welcome"), out _));

        var viewTabId = MountStubViewTab(wb);
        var resolver = wb.Get<EditorResolver>();
        var resolution = Assert.IsType<ResourceResolution.RequiresSelection>(
            resolver.Resolve(ResourceUri.File("/tmp/tsk.txt"), chooseEditor: true));
        Assert.DoesNotContain(resolution.Candidates, c => c.EditorName.Key.Value.Contains("dashboard", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(resolver.GetEditors(), e => e.EditorName.Key.Value.Contains("dashboard", StringComparison.OrdinalIgnoreCase));

        var viewTabs = wb.Get<IViewTabs>();
        await viewTabs.OpenAsync(viewTabId);
        wb.RunJobs();

        var mainVm = wb.Get<MainViewModel>();
        var tab = Assert.Single(mainVm.Documents);
        Assert.IsType<ViewTabItem>(tab);
        Assert.Empty(wb.Get<FileExplorerViewModel>().OpenDocuments);
        Assert.False(mainVm.StatusBar.ShowFileStatus);
        Assert.False(mainVm.StatusBar.HasBreadcrumbs);

        await viewTabs.OpenAsync(viewTabId);
        wb.RunJobs();
        Assert.Single(mainVm.Documents);

        Assert.True(await viewTabs.CloseAsync(viewTabId));
        wb.RunJobs();
        Assert.Empty(mainVm.Documents);
    }

    [AvaloniaFact]
    public void ToolWindowItem_CreatesViewOnceAndServiceProjectsActiveState()
    {
        var toolId = new ToolWindowId("test.pkg/tool");
        var registration = new ToolWindowEntry(toolId, new ScopedLocalizationKey(toolId.Owner, "test-tool"), ToolWindowLocation.Left);
        var item = new ToolWindowItemViewModel(registration, null, _ => { });
        var createCount = 0;

        ViewActivation Create()
        {
            createCount++;
            var view = new Border();
            return new ViewActivation(view, () => view);
        }

        item.EnsureView(Create);
        item.EnsureView(Create);

        Assert.Equal(1, createCount);
        Assert.NotNull(item.View);

        var store = new WorkbenchStore();
        using var contributions = new ContributionRegistry();
        contributions.Mount(new ExtensionId("test.pkg"), ExtensionContributionSet.Empty(new ExtensionId("test.pkg")) with
        {
            ToolWindows = [new ToolWindowContributionItem(registration, typeof(Border), ViewFactory: _ => new ViewActivation(new object(), static () => new Border()))]
        });
        using var toolService = new ToolWindowHost(store, contributions, ImmediateUiDispatcher.Instance);

        toolService.Show(toolId);
        Assert.True(toolService.IsLeftPaneVisible);
        Assert.Equal(toolId, store.Current.LeftPane.ActiveTool);

        toolService.Hide(toolId);
        Assert.False(toolService.IsLeftPaneVisible);
    }

    [AvaloniaFact]
    public async Task Workbench_OpenSettingsAndVaultPage_CloseWindow_DisposesCleanlyEvenFromBackgroundThread()
    {
        var ct = TestContext.Current.CancellationToken;
        var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);
        var windowHost = wb.Get<WorkbenchWindowHost>();

        await wb.Get<SettingsDialogLauncher>().ShowOrActivateAsync("section:noqaro.workbench/vault", ct);
        wb.RunJobs();

        var settingsWindow = wb.Get<SettingsDialogLauncher>().OpenWindow;
        Assert.NotNull(settingsWindow);
        Assert.NotNull(settingsWindow.GetVisualDescendants().OfType<VaultSettingsView>().FirstOrDefault());

        var viewTabId = MountStubViewTab(wb);
        await wb.Get<IViewTabs>().OpenAsync(viewTabId);
        wb.RunJobs();

        Assert.NotNull(windowHost.Window);
        await wb.CloseWindowAsync(ct);
        Assert.Null(windowHost.Window);

        await Task.Run(async () => await wb.DisposeAsync(), ct);
    }

    [AvaloniaFact]
    public async Task DocumentTabs_ShowsCloseButtonOnlyOnSelectedOrHoveredTab_AndRendersBottomIndicatorBar()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var viewTabId = MountStubViewTab(wb);
        var viewTabs = wb.Get<IViewTabs>();
        await viewTabs.OpenAsync(viewTabId, instanceKey: "a");
        await viewTabs.OpenAsync(viewTabId, instanceKey: "b");
        wb.RunJobs();

        var tabStrip = wb.Window.FindControl<DocumentTabs>("DocumentTabs")!.FindControl<AdvancedTabStrip>("DocumentTabStrip")!;
        var tabs = tabStrip.GetVisualDescendants()
            .OfType<AdvancedTabStripItem>()
            .ToArray();

        Assert.Equal(2, tabs.Length);

        var inactiveTab = tabs[0];
        var selectedTab = tabs[1];

        Assert.False(inactiveTab.IsSelected);
        Assert.True(selectedTab.IsSelected);

        var inactiveClose = inactiveTab.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_CloseButton");
        var selectedClose = selectedTab.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_CloseButton");
        Assert.False(inactiveClose.IsVisible);
        Assert.True(selectedClose.IsVisible);

        var inactiveBar = inactiveTab.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_SelectedPipe");
        var selectedBar = selectedTab.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_SelectedPipe");
        Assert.False(inactiveBar.IsVisible);
        Assert.True(selectedBar.IsVisible);
        Assert.Equal(40d, selectedTab.Height);
        Assert.Equal(3d, selectedBar.Height);
        Assert.Equal(Avalonia.Layout.VerticalAlignment.Bottom, selectedBar.VerticalAlignment);

        await wb.CloseWindowAsync(ct);
    }

    [AvaloniaFact]
    public async Task DocumentTabs_DragReordersTabs_AndKeepsActiveEditorInSync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var viewTabId = MountStubViewTab(wb);
        var viewTabs = wb.Get<IViewTabs>();
        await viewTabs.OpenAsync(viewTabId, instanceKey: "ViewTests");
        wb.RunJobs();
        await viewTabs.OpenAsync(viewTabId, instanceKey: "LocalizationTests");
        wb.RunJobs();
        await viewTabs.OpenAsync(viewTabId, instanceKey: "Csproj");
        wb.RunJobs();

        var docTabs = wb.Window.FindControl<DocumentTabs>("DocumentTabs")!;
        var tabStrip = docTabs.FindControl<AdvancedTabStrip>("DocumentTabStrip")!;
        var tabHost = wb.Get<WorkbenchTabHost>();

        void VerifySync(string step)
        {
            var active = Assert.IsAssignableFrom<WorkbenchTab>(tabHost.SelectedTab);
            var stripSelected = Enumerable.Range(0, tabHost.Tabs.Count)
                .Select(i => Assert.IsType<AdvancedTabStripItem>(tabStrip.ContainerFromIndex(i)))
                .Where(c => c.IsSelected)
                .ToArray();
            var visibleTabsByView = tabHost.Tabs
                .Where(t => TopLevel.GetTopLevel(t.View) is not null && t.View.IsEffectivelyVisible)
                .ToArray();

            var diag = $"[{step}] Host.Selected={active.Header}; StripSelected=[{string.Join(",", stripSelected.Select(c => ((WorkbenchTab)c.DataContext!).Header))}]; VisibleViews=[{string.Join(",", visibleTabsByView.Select(t => t.Header))}]";
            Assert.True(stripSelected.Length == 1, diag);
            Assert.True(ReferenceEquals(stripSelected[0].DataContext, active), diag);
            Assert.True(visibleTabsByView.Length == 1 && ReferenceEquals(visibleTabsByView[0], active), diag);
        }

        // 1. Drag Tab 2 (Csproj) left across Tab 1 (LocalizationTests)
        var item2 = Assert.IsType<AdvancedTabStripItem>(tabStrip.ContainerFromIndex(2));
        var start = Avalonia.VisualExtensions.TranslatePoint(item2, new Avalonia.Point(30, 20), wb.Window)!.Value;
        wb.Window.MouseMove(start);
        wb.Window.MouseDown(start, Avalonia.Input.MouseButton.Left);
        wb.Window.MouseMove(new Avalonia.Point(start.X - 140, start.Y), Avalonia.Input.RawInputModifiers.LeftMouseButton);
        wb.RunJobs();
        wb.Window.MouseUp(new Avalonia.Point(start.X - 140, start.Y), Avalonia.Input.MouseButton.Left);
        wb.RunJobs();

        VerifySync("After drag 1");

        // 2. Drag UNSELECTED Tab 0 right across Tab 1
        var item0 = Assert.IsType<AdvancedTabStripItem>(tabStrip.ContainerFromIndex(0));
        var s0 = Avalonia.VisualExtensions.TranslatePoint(item0, new Avalonia.Point(30, 20), wb.Window)!.Value;
        wb.Window.MouseMove(s0);
        wb.Window.MouseDown(s0, Avalonia.Input.MouseButton.Left);
        wb.Window.MouseMove(new Avalonia.Point(s0.X + 140, s0.Y), Avalonia.Input.RawInputModifiers.LeftMouseButton);
        wb.RunJobs();
        wb.Window.MouseUp(new Avalonia.Point(s0.X + 140, s0.Y), Avalonia.Input.MouseButton.Left);
        wb.RunJobs();

        VerifySync("After drag 2");

        await wb.CloseWindowAsync(ct);
    }

    [AvaloniaFact]
    public async Task WorkbenchDock_SwitchesBottomToolsBetweenBottomHorizontalStripeAndLeftVerticalStripe()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var dock = wb.Window.FindControl<Noqaro.Workbench.Shell.Docking.JewelDock>("Dock")!;
        var stripes = dock.GetVisualDescendants()
            .OfType<Noqaro.Workbench.Shell.Docking.JewelDockStripe>()
            .ToArray();
        var leftStripe = stripes.Single(s => s.Side == Noqaro.Workbench.Shell.Docking.JewelDockStripeSide.Left);
        var bottomStripe = stripes.Single(s => s.Side == Noqaro.Workbench.Shell.Docking.JewelDockStripeSide.Bottom);

        Assert.False(dock.ShowStripeLabels);
        Assert.False(bottomStripe.IsVisible);
        Assert.Empty(bottomStripe.GetButtons());
        Assert.NotEmpty(leftStripe.GetButtons(secondary: true));

        await wb.Get<ISettings>().SetAsync(AppearanceSettings.ToolStripeLabels, ToolStripeLabelMode.IconAndText);
        wb.Window.Height = 480;
        wb.Window.UpdateLayout();
        wb.RunJobs();

        Assert.True(dock.ShowStripeLabels);
        Assert.True(bottomStripe.IsVisible);
        Assert.Equal(40d, bottomStripe.Bounds.Height);
        Assert.NotEmpty(bottomStripe.GetButtons());
        Assert.Empty(leftStripe.GetButtons(secondary: true));

        await wb.CloseWindowAsync(ct);
    }

    [AvaloniaFact]
    public async Task WorkbenchDock_IntraLocationReorder_IgnoresCrossLocationAndPersistsAcrossRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        var sandboxRoot = Path.Combine(Path.GetTempPath(), $"noqaro-dock-order-{Guid.NewGuid():N}");
        var homeDir = Path.Combine(sandboxRoot, "home");

        try
        {
            var initialIds = new List<ToolWindowId>();
            await using (var wb1 = await NoqaroTestWorkbench.StartAsync(sandboxRoot, homeDir, ct: ct))
            {
                var host1 = wb1.Get<ToolWindowHost>();
                var bottom1 = host1.GetItems(ToolWindowLocation.Bottom);
                var left1 = host1.GetItems(ToolWindowLocation.Left);
                Assert.True(bottom1.Count >= 2);
                initialIds.AddRange(bottom1.Select(static i => i.Id));

                var reversedWithForeign = new List<ToolWindowId>
                {
                    left1[0].Id,
                    initialIds[^1],
                    initialIds[0]
                };

                await wb1.Get<ISettings>().SetAsync(AppearanceSettings.ToolStripeLabels, ToolStripeLabelMode.IconAndText);
                wb1.RunJobs();
                wb1.Get<IToolWindows>().Show(initialIds[0]);
                wb1.Window.UpdateLayout();
                wb1.RunJobs();

                host1.Reorder(ToolWindowLocation.Bottom, reversedWithForeign);
                wb1.Window.UpdateLayout();
                wb1.RunJobs();
                await NoqaroTestWorkbench.WaitUntilAsync(
                    () => !host1.IsPersistingOrder &&
                        wb1.Get<Noqaro.Workbench.Home.WorkbenchUiStateStore>().ToolWindowOrder.CurrentValue
                            .TryGetValue(ToolWindowLocation.Bottom.ToString(), out var saved) &&
                        saved.Length > 0 && saved[0] == initialIds[^1].Value,
                    ct);

                var bottomAfter = host1.GetItems(ToolWindowLocation.Bottom);
                Assert.DoesNotContain(left1[0].Id, bottomAfter.Select(static i => i.Id));
                Assert.Equal(initialIds[^1], bottomAfter[0].Id);
                Assert.Equal(initialIds[0], bottomAfter[1].Id);

                var dock1 = wb1.Window.FindControl<Noqaro.Workbench.Shell.Docking.JewelDock>("Dock")!;
                var bottomStripe1 = dock1.GetVisualDescendants()
                    .OfType<Noqaro.Workbench.Shell.Docking.JewelDockStripe>()
                    .Single(s => s.Side == Noqaro.Workbench.Shell.Docking.JewelDockStripeSide.Bottom);
                var buttons1 = bottomStripe1.GetButtons();
                Assert.Equal(initialIds[^1], buttons1[0].Pane.PaneKey);
                Assert.Equal(initialIds[0], buttons1[1].Pane.PaneKey);

                dock1.NotifyLocationReordered(Noqaro.Workbench.Shell.Docking.DockLocation.Bottom, buttons1.Reverse().Select(static b => b.Pane).ToArray());
                wb1.Window.UpdateLayout();
                wb1.RunJobs();

                host1.Reorder(ToolWindowLocation.Bottom, reversedWithForeign);
                wb1.Window.UpdateLayout();
                wb1.RunJobs();
                await NoqaroTestWorkbench.WaitUntilAsync(
                    () => !host1.IsPersistingOrder &&
                        wb1.Get<Noqaro.Workbench.Home.WorkbenchUiStateStore>().ToolWindowOrder.CurrentValue
                            .TryGetValue(ToolWindowLocation.Bottom.ToString(), out var saved) &&
                        saved.Length > 0 && saved[0] == initialIds[^1].Value,
                    ct);

                await wb1.CloseWindowAsync(ct);
            }

            await using (var wb2 = await NoqaroTestWorkbench.StartAsync(sandboxRoot, homeDir, ct: ct))
            {
                wb2.RunJobs();
                var host2 = wb2.Get<ToolWindowHost>();
                var bottom2 = host2.GetItems(ToolWindowLocation.Bottom);
                Assert.Equal(initialIds[^1], bottom2[0].Id);
                Assert.Equal(initialIds[0], bottom2[1].Id);
                await wb2.CloseWindowAsync(ct);
            }
        }
        finally
        {
            if (Directory.Exists(sandboxRoot))
            {
                try { Directory.Delete(sandboxRoot, recursive: true); } catch { }
            }
        }
    }

    [AvaloniaFact]
    public async Task Workbench_AppearanceBackgroundSettings_UpdatesWatermark_TracksDirtyApply_AndOrdersPages()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var fillTopLeft = Workbench.Shell.Chrome.WorkbenchBackgroundLayer.ComputeDestinationRect(
            new Avalonia.Size(200, 100),
            new Avalonia.Size(100, 100),
            BackgroundPlacement.Fill,
            BackgroundAnchor.TopLeft);
        Assert.Equal(new Avalonia.Rect(0, 0, 200, 200), fillTopLeft);

        var fillBottomRight = Workbench.Shell.Chrome.WorkbenchBackgroundLayer.ComputeDestinationRect(
            new Avalonia.Size(200, 100),
            new Avalonia.Size(100, 100),
            BackgroundPlacement.Fill,
            BackgroundAnchor.BottomRight);
        Assert.Equal(new Avalonia.Rect(0, -100, 200, 200), fillBottomRight);

        var fitCenter = Workbench.Shell.Chrome.WorkbenchBackgroundLayer.ComputeDestinationRect(
            new Avalonia.Size(200, 100),
            new Avalonia.Size(100, 100),
            BackgroundPlacement.Fit,
            BackgroundAnchor.Center);
        Assert.Equal(new Avalonia.Rect(50, 0, 100, 100), fitCenter);

        var launcher = wb.Get<SettingsDialogLauncher>();
        await launcher.ShowOrActivateAsync(cancellationToken: ct);
        wb.RunJobs();

        var settingsWindow = Assert.IsType<StandardDialogWindow>(launcher.OpenWindow);
        Assert.Equal(new Avalonia.Thickness(0), settingsWindow.Padding);
        Assert.True(settingsWindow.Footer.ShowTopBorder);
        Assert.Equal(DialogButton.OK, settingsWindow.Footer.Buttons);

        var settingsView = settingsWindow.GetVisualDescendants().OfType<SettingsView>().Single();
        var tree = settingsView.FindDescendantOfType<TreeView>()!;
        var rootGroup = Assert.Single(tree.ItemsSource!.Cast<SettingsNavNode>());
        var navTitles = rootGroup.Children.Select(static n => n.Title).ToArray();
        var l10n = wb.Get<ILocalization>();
        Assert.Equal(9, navTitles.Length);
        Assert.Equal(l10n[new LocalizationKey("settings-page-appearance")], navTitles[0]);
        Assert.Equal(l10n[new LocalizationKey("settings-page-workspace")], navTitles[1]);
        Assert.Equal(l10n[new LocalizationKey("settings-page-text-editor")], navTitles[2]);
        Assert.Equal(l10n[new LocalizationKey("settings-page-terminal")], navTitles[3]);
        Assert.Equal(l10n[new LocalizationKey("settings-page-accounts")], navTitles[4]);
        Assert.Equal(l10n[new LocalizationKey("settings-page-vault")], navTitles[5]);
        Assert.Equal(l10n[new LocalizationKey("settings-page-privacy")], navTitles[6]);
        Assert.Equal(l10n[new LocalizationKey("settings-page-logging")], navTitles[7]);
        Assert.Equal(l10n[new LocalizationKey("settings-page-system")], navTitles[8]);

        var appearanceView = settingsView.FindDescendantOfType<AppearanceSettingsView>()!;
        var appearanceVm = Assert.IsType<AppearanceSettingsViewModel>(appearanceView.DataContext);
        Assert.NotEmpty(appearanceVm.DocLanguageOptions);

        var tempImg = Path.Combine(wb.CreateWorkspaceDir(), "wallpaper.png");
        await File.WriteAllBytesAsync(
            tempImg,
            Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="),
            ct);
        var tempImgUri = wb.Get<FileSystemRegistry>().FromLocalPath(tempImg);

        await appearanceVm.SetBackgroundImageAsync(tempImgUri);
        appearanceVm.BackgroundOpacity = 25;
        appearanceVm.SelectPlacementCommand.Execute(BackgroundPlacement.Fit);
        appearanceVm.SelectAnchorCommand.Execute(BackgroundAnchor.BottomRight);
        appearanceVm.IsFlipHorizontal = true;
        wb.RunJobs();

        var bgLayer = Assert.IsType<Noqaro.Workbench.Shell.Chrome.WorkbenchBackgroundLayer>(wb.Window.WatermarkContent);
        await NoqaroTestWorkbench.WaitUntilAsync(
            () => bgLayer.Settings.ImageUri == tempImgUri
                && bgLayer.Settings.Opacity == 25
                && bgLayer.Settings.Placement == BackgroundPlacement.Fit
                && bgLayer.Settings.Anchor == BackgroundAnchor.BottomRight
                && bgLayer.Settings.Flip == BackgroundFlip.Horizontal,
            ct);

        appearanceVm.BackgroundOpacity = 60;
        await NoqaroTestWorkbench.WaitUntilAsync(
            () => wb.Get<ISettings>().Get(AppearanceSettings.Background).Opacity == 60,
            ct);

        var closeBtn = settingsWindow.Footer.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_OKButton");
        Assert.Equal(l10n[new LocalizationKey("common-close")], closeBtn.Content);
        closeBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        wb.RunJobs();

        Assert.Equal(60, wb.Get<ISettings>().Get(AppearanceSettings.Background).Opacity);
        Assert.Equal(60, bgLayer.Settings.Opacity);

        await wb.CloseWindowAsync(ct);
    }

    [AvaloniaFact]
    public async Task StatusBar_TracksExplorerSelectionAndActiveEditor_WithoutIdleReadyNoise()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var mainVm = wb.Get<MainViewModel>();
        Assert.False(mainVm.StatusBar.HasBreadcrumbs);
        Assert.False(mainVm.StatusBar.ShowFileStatus);

        var wsDir = wb.CreateWorkspaceDir();
        var subDir = Path.Combine(wsDir, "bin", "debug");
        Directory.CreateDirectory(subDir);
        var xmlFile = Path.Combine(subDir, "DotNet.ex.xml");
        var txtFile = Path.Combine(subDir, "readme.txt");
        await File.WriteAllTextAsync(xmlFile, "<doc />", ct);
        await File.WriteAllTextAsync(txtFile, "hello", ct);

        var wsUri = wb.Get<FileSystemRegistry>().FromLocalPath(wsDir);
        var wsService = wb.Get<WorkspaceService>();
        await wsService.CreateWorkspaceAsync("NavTest", activate: true, ct);
        await wsService.MountUriAsync(wsUri, ct: ct);
        var explorer = wb.Get<FileExplorerViewModel>();
        await NoqaroTestWorkbench.WaitUntilAsync(() => explorer.Roots.Count == 1 && explorer.Roots[0].Children.Count > 0, ct);

        var binNode = explorer.Roots[0].Children.Single(n => n.Name == "bin");
        binNode.IsExpanded = true;
        await NoqaroTestWorkbench.WaitUntilAsync(() => binNode.Children.Count > 0, ct);
        var debugNode = binNode.Children.Single(n => n.Name == "debug");
        debugNode.IsExpanded = true;
        await NoqaroTestWorkbench.WaitUntilAsync(() => debugNode.Children.Count == 2, ct);

        var xmlNode = debugNode.Children.Single(n => n.Name == "DotNet.ex.xml");
        var txtNode = debugNode.Children.Single(n => n.Name == "readme.txt");
        explorer.SelectedNode = xmlNode;
        wb.RunJobs();

        // With no open document, Explorer selection alone does not populate Status Bar breadcrumbs
        Assert.False(mainVm.StatusBar.HasBreadcrumbs);

        // Opening a file document populates Status Bar breadcrumbs with its workspace path
        MountStubXmlEditor(wb);
        var openRes = await wb.Get<IEditors>().OpenAsync(xmlNode.SourceUri!.Value, chooseEditor: false, ct);
        Assert.IsType<ResourceOpened>(openRes.Value);
        wb.RunJobs();

        Assert.True(mainVm.StatusBar.HasBreadcrumbs);
        Assert.Equal(4, mainVm.StatusBar.BreadcrumbSegments.Count);
        Assert.Equal("bin", mainVm.StatusBar.BreadcrumbSegments[1].Name);
        Assert.Equal("debug", mainVm.StatusBar.BreadcrumbSegments[2].Name);
        Assert.Equal("DotNet.ex.xml", mainVm.StatusBar.BreadcrumbSegments[3].Name);
        Assert.True(mainVm.StatusBar.BreadcrumbSegments[3].IsLast);

        // Directory segment enumerates children for upward popup
        var debugSegment = mainVm.StatusBar.BreadcrumbSegments[2];
        Assert.True(debugSegment.IsDirectory);
        Assert.NotNull(debugSegment.WorkspacePath);
        var entries = await mainVm.StatusBar.LoadDirectoryEntriesAsync(debugSegment.WorkspacePath!.Value, ct);
        Assert.Equal(2, entries.Length);

        // Changing Explorer selection or focusing Explorer does not override active document breadcrumbs
        explorer.SelectedNode = txtNode;
        var dock = wb.Window.FindControl<Noqaro.Workbench.Shell.Docking.JewelDock>("Dock")!;
        var leftPane = dock.Panes.First(p => p.Location == Noqaro.Workbench.Shell.Docking.DockLocation.Left && p.IsExpanded);
        var focusSvc = wb.Get<WindowFocusService>();
        focusSvc.FocusPane(leftPane, isKeyboard: false);
        wb.RunJobs();

        Assert.True(mainVm.StatusBar.HasBreadcrumbs);
        Assert.Equal("DotNet.ex.xml", mainVm.StatusBar.BreadcrumbSegments[^1].Name);

        // Opening a ViewTab silences breadcrumbs
        var viewTabId = MountStubViewTab(wb);
        await wb.Get<IViewTabs>().OpenAsync(viewTabId);
        wb.RunJobs();

        Assert.False(mainVm.StatusBar.ShowFileStatus);
        Assert.False(mainVm.StatusBar.HasBreadcrumbs);

        await wb.CloseWindowAsync(ct);
    }

    private static void MountStubXmlEditor(NoqaroTestWorkbench wb)
    {
        var owner = new ExtensionId("test.xml");
        var modelId = new DocumentModelId(owner, "xml-doc");
        var editorId = new EditorId(owner, "xml-editor");
        var builder = new ExtensionBuilder(owner);
        builder.AddDocument<StubXmlDocument, StubXmlFormat, string>("xml-doc", new DocumentOptions
        {
            DisplayName = new LocalizationKey("doc-xml")
        });
        var adapter = builder.RegisteredDocuments[0].Adapter;
        var extSp = builder.Services.BuildServiceProvider();
        var origin = ContributionOrigin.Extension(owner, new LocalizationKey("xml-extension"));
        var xmlDocKey = new ScopedLocalizationKey(owner, "doc-xml");
        var xmlEditorKey = new ScopedLocalizationKey(owner, "editor-xml");
        var modelDescriptor = new DocumentModelDescriptor(modelId, xmlDocKey, origin);
        var editorDescriptor = new EditorDescriptor(modelId, editorId, xmlDocKey, xmlEditorKey, origin);

        wb.Get<ContributionRegistry>().Mount(owner, ExtensionContributionSet.Empty(owner) with
        {
            Documents =
            [
                new DocumentContributionItem(
                    modelDescriptor,
                    typeof(StubXmlDocument),
                    typeof(StubXmlFormat),
                    typeof(string),
                    adapter,
                    sp => new DocumentSessionFactory(adapter, extSp, sp.GetRequiredService<Workbench.Storage.VfsResourceStorage>(), xmlDocKey))
            ],
            Associations = [new EditorAssociationDescriptor(editorId, "*.xml", origin)],
            Editors =
            [
                new EditorContributionItem(
                    editorDescriptor,
                    typeof(StubXmlSession),
                    SessionFactory: (_, _, _) => new ViewActivation(new StubXmlSession(), static () => new Border()),
                    ServiceProviderSelector: static sp => sp,
                    OpenInvoker: (docs, editors, resource, ct) => EditorOpenHelper.OpenAsync(editorDescriptor, docs, editors, resource, ct))
            ]
        });
    }

    private sealed class StubXmlFormat : IDocumentFormat<string>
    {
        public async Task<DocumentReadResult<string>> ReadAsync(ResourceUri resource, Stream input, CancellationToken cancellationToken = default)
        {
            using var reader = new StreamReader(input, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            var text = await reader.ReadToEndAsync(cancellationToken);
            return new DocumentRead<string>(text);
        }

        public async Task WriteAsync(string content, ResourceUri destination, Stream output, CancellationToken cancellationToken = default)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(content);
            await output.WriteAsync(bytes, cancellationToken);
        }
    }

    private sealed class StubXmlDocument(IDocumentContext<string> context) : IDocument<string>
    {
        private readonly R3.ReactiveProperty<ContentVersion> _version = new(ContentVersion.Next());
        public string Text { get; } = context.InitialContent;
        public R3.ReadOnlyReactiveProperty<ContentVersion> Version => _version;
        public string ExportContent() => Text;
        public ValueTask DisposeAsync()
        {
            _version.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StubXmlSession : IEditorSession
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubFillSettingsPageViewModel : ISettingsPage;
    private sealed class StubFillSettingsPageView : Border;

    [AvaloniaFact]
    public async Task SettingsView_ReenteringFillPagesAfterScrollablePage_RendersContentEveryTime()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var fillOwner = new ExtensionId("test.fillsettings");
        var fillPageId = new SettingsPageId(fillOwner, "fill-page");
        wb.Get<ContributionRegistry>().Mount(fillOwner, ExtensionContributionSet.Empty(fillOwner) with
        {
            SettingsPages =
            [
                new SettingsPageContributionItem(
                    new SettingsPageEntry(fillPageId, new ScopedLocalizationKey(fillOwner, "fill-page"), new ScopedLocalizationKey(fillOwner, "fill-desc"), Order: 10, Layout: SettingsPageLayout.Fill),
                    typeof(StubFillSettingsPageViewModel),
                    (_, _) => new ViewActivation(new StubFillSettingsPageViewModel(), static () => new StubFillSettingsPageView()))
            ]
        });

        var launcher = wb.Get<SettingsDialogLauncher>();
        await launcher.ShowOrActivateAsync(cancellationToken: ct);
        wb.RunJobs();

        var settingsWindow = Assert.IsType<StandardDialogWindow>(launcher.OpenWindow);
        var settingsView = settingsWindow.GetVisualDescendants().OfType<SettingsView>().Single();
        var vm = Assert.IsType<SettingsViewModel>(settingsView.DataContext);

        // 1st visit to Fill layout page
        settingsView.SelectTarget("section:test.fillsettings/fill-page");
        wb.RunJobs();
        Assert.True(vm.IsFullHeightPage);
        Assert.NotNull(settingsView.FindDescendantOfType<StubFillSettingsPageView>());

        // Switch back to Appearance (Scrollable layout)
        settingsView.SelectTarget("section:noqaro.workbench/appearance");
        wb.RunJobs();
        Assert.False(vm.IsFullHeightPage);
        Assert.NotNull(settingsView.FindDescendantOfType<AppearanceSettingsView>());

        // 2nd visit to Fill layout page — must still render cleanly
        settingsView.SelectTarget("section:test.fillsettings/fill-page");
        wb.RunJobs();
        Assert.True(vm.IsFullHeightPage);
        var fillView2 = settingsView.FindDescendantOfType<StubFillSettingsPageView>();
        Assert.NotNull(fillView2);
        Assert.True(fillView2.IsEffectivelyVisible);

        // Switch back to Appearance, then 3rd visit to Fill layout page
        settingsView.SelectTarget("section:noqaro.workbench/appearance");
        wb.RunJobs();
        Assert.False(vm.IsFullHeightPage);
        settingsView.SelectTarget("section:test.fillsettings/fill-page");
        wb.RunJobs();
        Assert.True(vm.IsFullHeightPage);
        var fillView3 = settingsView.FindDescendantOfType<StubFillSettingsPageView>();
        Assert.NotNull(fillView3);
        Assert.True(fillView3.IsEffectivelyVisible);

        settingsWindow.Close();
        wb.RunJobs();
    }

    [AvaloniaFact]
    public async Task FileAssociationsViewTab_MultiFacetFilters_ConflictResolution_CreateRenameResetAndPathTester_EndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        // Mount two competing extensions claiming *.md so we exercise unresolved conflict + resolution without duplicate rows
        MountCompetingEditor(wb, "acme.md", "Markdown Preview", "Acme Markdown", "*.md");
        MountCompetingEditor(wb, "beta.mindmap", "MindMap Canvas", "Beta MindMap", "*.md");

        await wb.Get<CommandService>().ExecuteAsync(KnownWorkbenchIds.Commands.OpenFileAssociations, ct);
        wb.RunJobs();

        var view = wb.Window.GetVisualDescendants().OfType<FileAssociationsView>().Single();
        var vm = Assert.IsType<FileAssociationsViewModel>(view.DataContext);

        // Built-in rows never leak "Host"
        Assert.DoesNotContain(vm.FlatRows, static r => r.SourceSummary.Contains("Host", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(vm.SourceFilterOptions, static o => o.Label.Contains("Host", StringComparison.OrdinalIgnoreCase));

        // *.md appears once as an unresolved conflict at the top
        var mdConflictRow = Assert.Single(vm.FlatRows, static r => r.Pattern == "*.md");
        Assert.True(mdConflictRow.Entry.IsConflict);
        Assert.Equal("*.md", vm.Inspector.SelectedPattern);

        // Test Path strip reflects conflict for README.md and offers Locate
        vm.PathTester.TestPathText = "docs/README.md";
        Assert.True(vm.PathTester.ShowConflict);

        // Resolving *.md by picking Markdown Preview updates *.md in-place (still a single *.md row!)
        var previewChoice = vm.Inspector.FilteredEditorPickerItems.Single(static i => i.DisplayName == "Markdown Preview");
        vm.Inspector.SelectedAssignedEditor = previewChoice;
        await NoqaroTestWorkbench.WaitUntilAsync(
            () => vm.FlatRows.Single(r => r.Pattern == "*.md").Entry.State.Value is ModifiedPatternAssociation,
            ct);
        wb.RunJobs();

        Assert.Single(vm.FlatRows, static r => r.Pattern == "*.md");
        Assert.True(vm.PathTester.ShowMatched);
        Assert.Equal("Markdown Preview", vm.PathTester.MatchedEditorName);

        // Create a custom path-scoped rule via New Association mode with live OutlineAssist validation
        vm.StartCreateCommand.Execute(null);
        Assert.True(vm.Inspector.IsCreatingNew);

        vm.Inspector.NewPatternText = @"docs\bad:pattern";
        Assert.Equal(Noqaro.Jewel.OutlineKind.Error, vm.Inspector.NewPatternOutline);
        Assert.False(vm.Inspector.CanCommitCreate);

        vm.Inspector.NewPatternText = "docs/**/*.md";
        Assert.Equal(Noqaro.Jewel.OutlineKind.None, vm.Inspector.NewPatternOutline);
        vm.Inspector.NewSelectedEditor = vm.Inspector.FilteredEditorPickerItems.First(static i => i.Editor.IsBuiltIn);
        Assert.True(vm.Inspector.CanCommitCreate);
        await vm.Inspector.CommitCreateCommand.ExecuteAsync(null);
        wb.RunJobs();

        Assert.Contains(vm.FlatRows, static r => r.Pattern == "docs/**/*.md" && r.Entry.IsCustomPattern);
        Assert.Equal("docs/**/*.md", vm.PathTester.MatchedPattern);

        // Rename custom pattern in-place
        vm.Inspector.EditCustomPatternText = "notes/**/*.md";
        Assert.True(await vm.Inspector.CommitCustomPatternRenameAsync());
        wb.RunJobs();
        Assert.DoesNotContain(vm.FlatRows, static r => r.Pattern == "docs/**/*.md");
        Assert.Contains(vm.FlatRows, static r => r.Pattern == "notes/**/*.md");

        // Switch to Grouped-by-Editor mode and verify hierarchical groups
        vm.SetGroupedByEditorCommand.Execute(null);
        wb.RunJobs();
        Assert.True(vm.IsGroupedByEditor);
        Assert.NotEmpty(vm.GroupNodes);

        // Status filter (Customized) shows only customized rules
        vm.SetFlatModeCommand.Execute(null);
        vm.SelectedStatusFilter = AssociationStatusFilter.Customized;
        wb.RunJobs();
        Assert.Equal(2, vm.FlatRows.Count);

        // Reset single modified rule (*.md) returns it back to conflict without leaving orphan user rule
        vm.ClearFiltersCommand.Execute(null);
        vm.SelectedFlatRow = vm.FlatRows.Single(static r => r.Pattern == "*.md");
        await vm.Inspector.ResetSelectedCommand.ExecuteAsync(null);
        wb.RunJobs();
        Assert.True(vm.FlatRows.Single(static r => r.Pattern == "*.md").Entry.IsConflict);

        await wb.CloseWindowAsync(ct);
    }

    private static void MountCompetingEditor(
        NoqaroTestWorkbench wb,
        string extIdText,
        string editorDisplayName,
        string sourceDisplayName,
        string pattern)
    {
        var owner = new ExtensionId(extIdText);
        var modelId = new DocumentModelId(owner, "doc");
        var editorId = new EditorId(owner, "editor");
        var builder = new ExtensionBuilder(owner);
        builder.AddDocument<StubXmlDocument, StubXmlFormat, string>("doc", new DocumentOptions
        {
            DisplayName = new LocalizationKey("doc-name")
        });
        var adapter = builder.RegisteredDocuments[0].Adapter;
        var extSp = builder.Services.BuildServiceProvider();
        wb.Get<Noqaro.Workbench.Localization.LocalizationService>().MountResources(owner, new Dictionary<string, string>
        {
            ["en"] = $"source-name = {sourceDisplayName}\neditor-name = {editorDisplayName}\n"
        });
        var sourceKey = new ScopedLocalizationKey(owner, "source-name");
        var editorKey = new ScopedLocalizationKey(owner, "editor-name");
        var origin = ContributionOrigin.Extension(owner, sourceKey);
        var modelDescriptor = new DocumentModelDescriptor(modelId, sourceKey, origin);
        var editorDescriptor = new EditorDescriptor(modelId, editorId, sourceKey, editorKey, origin);

        wb.Get<ContributionRegistry>().Mount(owner, ExtensionContributionSet.Empty(owner) with
        {
            Documents =
            [
                new DocumentContributionItem(
                    modelDescriptor,
                    typeof(StubXmlDocument),
                    typeof(StubXmlFormat),
                    typeof(string),
                    adapter,
                    sp => new DocumentSessionFactory(adapter, extSp, sp.GetRequiredService<Workbench.Storage.VfsResourceStorage>(), sourceKey))
            ],
            Associations = [new EditorAssociationDescriptor(editorId, pattern, origin)],
            Editors =
            [
                new EditorContributionItem(
                    editorDescriptor,
                    typeof(StubXmlSession),
                    SessionFactory: (_, _, _) => new ViewActivation(new StubXmlSession(), static () => new Border()),
                    ServiceProviderSelector: static sp => sp,
                    OpenInvoker: (docs, editors, resource, ct) => EditorOpenHelper.OpenAsync(editorDescriptor, docs, editors, resource, ct))
            ]
        });
    }

    [AvaloniaFact]
    public async Task WorkspacesView_ArchiveRestoreSearchRescueAndPermanentDelete_FlowCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var wsService = wb.Get<WorkspaceService>();
        var activeWs = await wsService.CreateWorkspaceAsync("AlphaProject", activate: true, ct);
        var legacyWs = await wsService.CreateWorkspaceAsync("LegacyProto", activate: false, ct);

        await wb.Get<CommandService>().ExecuteAsync(KnownWorkbenchIds.Commands.ManageWorkspaces, ct);
        wb.RunJobs();

        var view = wb.Window.GetVisualDescendants().OfType<WorkspacesView>().Single();
        var vm = Assert.IsType<WorkspacesViewModel>(view.DataContext);
        Assert.NotNull(view.FindDescendantOfType<SegmentedControl>());
        Assert.Equal(0, vm.SelectedSegmentIndex);
        Assert.Equal(2, vm.Workspaces.Count);
        Assert.False(vm.ShowArchivedBanner);

        // Archive LegacyProto from Active segment (in-place update preserves AlphaProject row instance!)
        var alphaRowBefore = vm.Workspaces.Single(w => w.Id == activeWs.Id);
        var legacyRow = vm.Workspaces.Single(w => w.Id == legacyWs.Id);
        Assert.True(legacyRow.CanEdit);
        await legacyRow.ArchiveCommand.ExecuteAsync(null);
        wb.RunJobs();

        Assert.Single(vm.Workspaces);
        Assert.Same(alphaRowBefore, vm.Workspaces[0]);
        Assert.Equal(activeWs.Id, vm.Workspaces[0].Id);

        // Cross-segment search rescue: searching "Legacy" in Active offers action to jump to Archived
        vm.SearchText = "Legacy";
        wb.RunJobs();
        Assert.False(vm.HasWorkspaces);
        Assert.Same(vm.ViewArchivedCommand, vm.EmptyStateActionCommand);

        vm.EmptyStateActionCommand!.Execute(null);
        wb.RunJobs();
        Assert.Equal(1, vm.SelectedSegmentIndex);
        Assert.True(vm.ShowArchivedBanner);
        var archivedRow = Assert.Single(vm.Workspaces);
        Assert.Equal(legacyWs.Id, archivedRow.Id);
        Assert.True(archivedRow.IsArchived);
        Assert.False(archivedRow.CanEdit);

        // Inline rename is blocked on archived row
        archivedRow.BeginRename();
        Assert.False(archivedRow.IsEditingName);

        // Restore moves it back to Active without interrupting AlphaProject
        vm.SearchText = string.Empty;
        await archivedRow.RestoreCommand.ExecuteAsync(null);
        wb.RunJobs();
        Assert.False(vm.HasWorkspaces);
        Assert.Equal(activeWs.Id, wsService.Current.Id);

        // Re-archive active AlphaProject (auto-closes active workspace), then permanently delete it from Archived
        vm.SelectedSegmentIndex = 0;
        wb.RunJobs();
        var alphaRow = vm.Workspaces.Single(w => w.Id == activeWs.Id);
        await alphaRow.ArchiveCommand.ExecuteAsync(null);
        wb.RunJobs();
        Assert.True(wsService.Current.IsEmpty);

        vm.SelectedSegmentIndex = 1;
        wb.RunJobs();
        var archivedAlphaRow = Assert.Single(vm.Workspaces, w => w.Id == activeWs.Id);
        await archivedAlphaRow.DeleteCommand.ExecuteAsync(null);
        wb.RunJobs();

        Assert.Null(wsService.FindWorkspace(activeWs.Id));
        Assert.False(vm.HasWorkspaces);
    }

    private static ViewTabId MountStubViewTab(NoqaroTestWorkbench wb)
    {
        var owner = new ExtensionId("test.viewtab");
        var id = new ViewTabId(owner, "dashboard");
        wb.Get<ContributionRegistry>().Mount(owner, ExtensionContributionSet.Empty(owner) with
        {
            ViewTabs = [new ViewTabContributionItem(new ViewTabEntry(id, new ScopedLocalizationKey(owner, "dashboard")), typeof(Border), ViewFactory: (_, _) => new ViewActivation(new object(), static () => new Border()))]
        });
        return id;
    }

    private sealed class TestChromeToolViewModel : IToolWindow
    {
        public readonly R3.ReactiveProperty<bool> FilterState = new(false);
        public readonly R3.ReactiveProperty<bool> CanRunState = new(false);
        public int RunCount { get; private set; }
        public ToolWindowChrome Chrome { get; }

        public TestChromeToolViewModel(IToolWindowContext context)
        {
            Chrome = context.Chrome;
            Chrome.SetActions(
                ToolWindowAction.Toggle(new LocalizationKey("act-filter"), FilterState, IntellijIcons.General.Filter),
                ToolWindowAction.Command(new LocalizationKey("act-run"), () => RunCount++, IntellijIcons.General.RunAnything, canExecute: CanRunState));
            Chrome.SetSubtitle("initial");
        }
    }

    [AvaloniaFact]
    public async Task ToolWindowChrome_InPlaceBinding_AutoLocalization_EmptyTabsAdd_AndObserveOpen_WorkEndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var owner = new ExtensionId("acme.chrome");
        var toolId = new ToolWindowId(owner, "panel");
        var locService = wb.Get<Noqaro.Workbench.Localization.LocalizationService>();
        locService.MountResources(owner, new Dictionary<string, string>
        {
            ["en"] = "tw-title = Panel\nact-filter = Filter Items\nact-run = Run Task\nact-add = Add Session\n",
            ["zh-Hans"] = "tw-title = 面板\nact-filter = 筛选条目\nact-run = 执行任务\nact-add = 新建会话\n"
        });

        var settings = wb.Get<Noqaro.Workbench.Settings.SettingsService>();
        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("en"));
        wb.RunJobs();

        var contextResolver = wb.Get<IToolWindowContextResolver>();
        var vm = new TestChromeToolViewModel(contextResolver.ResolveToolWindow(toolId, ToolWindowLocation.Right));
        wb.Get<ContributionRegistry>().Mount(owner, ExtensionContributionSet.Empty(owner) with
        {
            ToolWindows =
            [
                new ToolWindowContributionItem(
                    new ToolWindowEntry(toolId, new ScopedLocalizationKey(owner, "tw-title"), ToolWindowLocation.Right),
                    typeof(TestChromeToolViewModel),
                    ViewFactory: _ => new ViewActivation(vm, () => new Border { DataContext = vm }, ownsViewModel: false))
            ]
        });
        wb.RunJobs();

        var toolWindows = wb.Get<IToolWindows>();
        var openState = toolWindows.ObserveOpen<TestChromeToolViewModel>();
        Assert.False(openState.CurrentValue);

        Assert.True(toolWindows.Show<TestChromeToolViewModel>());
        wb.RunJobs();
        Assert.True(openState.CurrentValue);

        var pane = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(wb.Window)
            .OfType<Noqaro.Workbench.Shell.Docking.JewelDockPane>()
            .Single(p => Equals(p.PaneKey, toolId));

        var actionsHost = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(pane)
            .OfType<StackPanel>()
            .Single(p => p.Name == "PART_ActionsHost");
        Assert.Equal(2, actionsHost.Children.Count);

        var filterBtn = Assert.IsType<Noqaro.Jewel.Controls.ToggleIconActionButton>(actionsHost.Children[0]);
        var runBtn = Assert.IsType<Noqaro.Jewel.Controls.IconActionButton>(actionsHost.Children[1]);
        Assert.Equal("Filter Items", ToolTip.GetTip(filterBtn));
        Assert.Equal("Run Task", ToolTip.GetTip(runBtn));
        Assert.False(runBtn.IsEnabled);

        // Subtitle and CanExecute updates keep existing toolbar button instances alive in-place
        vm.Chrome.SetSubtitle("42 items");
        vm.CanRunState.Value = true;
        vm.FilterState.Value = true;
        wb.RunJobs();

        Assert.Same(filterBtn, actionsHost.Children[0]);
        Assert.Same(runBtn, actionsHost.Children[1]);
        Assert.True(runBtn.IsEnabled);
        Assert.True(filterBtn.IsChecked);

        runBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, vm.RunCount);

        // Switching locale automatically re-translates LocalizationKey tooltips without VM locale subscription
        await settings.SetAsync(AppearanceSettings.Language, new LocalePreference("zh-Hans"));
        wb.RunJobs();

        var translatedFilterBtn = Assert.IsType<Noqaro.Jewel.Controls.ToggleIconActionButton>(actionsHost.Children[0]);
        Assert.Equal("筛选条目", ToolTip.GetTip(translatedFilterBtn));

        // Empty Tabs with AddTabAction keeps PART_TitleAddHost visible next to the pane title
        var addedCount = 0;
        vm.Chrome.SetTabs(
            [],
            addTabAction: ToolWindowAction.Command(new LocalizationKey("act-add"), () => addedCount++, IntellijIcons.General.Add));
        wb.RunJobs();

        var titleAddHost = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(pane)
            .OfType<Avalonia.Controls.Presenters.ContentPresenter>()
            .Single(p => p.Name == "PART_TitleAddHost");
        Assert.True(titleAddHost.IsVisible);
        var addBtn = Assert.IsType<Noqaro.Jewel.Controls.IconActionButton>(titleAddHost.Content);
        Assert.Equal("新建会话", ToolTip.GetTip(addBtn));
        addBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, addedCount);

        toolWindows.Hide<TestChromeToolViewModel>();
        wb.RunJobs();
        Assert.False(openState.CurrentValue);
    }

    private sealed class TestContextualViewModel : IContextualToolWindow
    {
        public readonly R3.ReactiveProperty<bool> Available = new(false);
        public R3.ReadOnlyReactiveProperty<bool> IsAvailable => Available;

        public TestContextualViewModel(IContextualToolWindowContext context)
        {
            context.Chrome.SetSubtitle("Context Ready");
        }
    }

    [AvaloniaFact]
    public async Task Docking_ContextualViewModelFirst_FocusRetentionOnReorder_AndSizeLayoutPersistence_WorkEndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        var sandboxRoot = Path.Combine(Path.GetTempPath(), $"noqaro-dock-e2e-{Guid.NewGuid():N}");
        var homeDir = Path.Combine(sandboxRoot, "home");

        try
        {
            var problemsId = KnownWorkbenchIds.ToolWindows.Problems;
            var logsId = KnownWorkbenchIds.ToolWindows.Logs;

            await using (var wb1 = await NoqaroTestWorkbench.StartAsync(sandboxRoot, homeDir, ct: ct))
            {
                var host1 = wb1.Get<ToolWindowHost>();
                var store1 = wb1.Get<WorkbenchStore>();
                var focus1 = wb1.Get<WindowFocusService>();

                // 1. ViewModel-First contextual tool window lazily instantiates View, gets standard chrome, and updates RightPane single-source-of-truth
                var ctxOwner = new ExtensionId("acme.ctx");
                var ctxId = new ContextualToolWindowId(ctxOwner, "helper");
                var ctxVm = new TestContextualViewModel(wb1.Get<IToolWindowContextResolver>().ResolveContextualToolWindow(ctxId));
                var viewCreatedCount = 0;

                wb1.Get<ContributionRegistry>().Mount(ctxOwner, ExtensionContributionSet.Empty(ctxOwner) with
                {
                    ContextualToolWindows =
                    [
                        new ContextualToolWindowContributionItem(
                            new ContextualToolWindowEntry(ctxId, new ScopedLocalizationKey(ctxOwner, "contextual-helper")),
                            ctxOwner,
                            typeof(TestContextualViewModel),
                            ViewModelFactory: _ => ctxVm,
                            ViewFactory: (_, vm) =>
                            {
                                viewCreatedCount++;
                                return new ViewActivation(vm, () => new TextBox { DataContext = vm }, ownsViewModel: false);
                            })
                    ]
                });
                wb1.RunJobs();
                Assert.Equal(0, viewCreatedCount);
                Assert.False(store1.Current.RightPane.IsVisible);

                ctxVm.Available.Value = true;
                wb1.RunJobs();

                // Stripe button is now available, while View remains uninstantiated until opened
                Assert.True(host1.HasRightStripe);
                Assert.Equal(0, viewCreatedCount);

                host1.ShowContextual(ctxId);
                wb1.RunJobs();

                Assert.Equal(1, viewCreatedCount);
                Assert.True(store1.Current.RightPane.IsVisible);
                Assert.Equal(ctxId, store1.Current.RightPane.ActiveContextualTool);

                var ctxPane = wb1.Window.GetVisualDescendants()
                    .OfType<Noqaro.Workbench.Shell.Docking.JewelDockPane>()
                    .Single(p => Equals(p.PaneKey, ctxId));
                Assert.False(ctxPane.IsChromeless);
                Assert.IsType<Noqaro.Workbench.Shell.Docking.DockPaneTitleHeader>(ctxPane.PaneHeader.Value);

                // Leaving and re-entering context auto-collapses and auto-restores RightPane in WorkbenchStore without re-creating View
                ctxVm.Available.Value = false;
                wb1.RunJobs();
                Assert.False(store1.Current.RightPane.IsVisible);

                ctxVm.Available.Value = true;
                wb1.RunJobs();
                Assert.True(store1.Current.RightPane.IsVisible);
                Assert.Equal(ctxId, store1.Current.RightPane.ActiveContextualTool);
                Assert.Equal(1, viewCreatedCount);

                // 2. Focus retention across stripe reordering (Panes.Move must NOT reset focused pane back to DocumentTabs)
                Assert.True(host1.Show(problemsId));
                wb1.RunJobs();

                var problemsPane = wb1.Window.GetVisualDescendants()
                    .OfType<Noqaro.Workbench.Shell.Docking.JewelDockPane>()
                    .Single(p => Equals(p.PaneKey, problemsId));
                focus1.FocusPane(problemsPane, isKeyboard: true);
                wb1.RunJobs();
                Assert.Same(problemsPane, focus1.FocusedPane);

                host1.Reorder(ToolWindowLocation.Bottom, [problemsId, logsId]);
                wb1.RunJobs();
                Assert.Same(problemsPane, focus1.FocusedPane);

                // 3. Resize bottom pane & collapse left pane, then verify persistence across restart
                problemsPane.Size = 336;
                host1.TogglePane(ToolWindowLocation.Left); // Collapse Explorer (was open by default)
                wb1.RunJobs();

                var uiState1 = wb1.Get<Noqaro.Workbench.Home.WorkbenchUiStateStore>();
                await NoqaroTestWorkbench.WaitUntilAsync(
                    () => uiState1.ToolWindowSizes.CurrentValue.TryGetValue(problemsId.Value, out var s) && Math.Abs(s - 336) < 0.5 &&
                          uiState1.DockLayout.CurrentValue is { Left.IsVisible: false, Bottom: { IsVisible: true, ActiveToolId: "noqaro.workbench/problems" } },
                    ct);

                await wb1.CloseWindowAsync(ct);
            }

            await using (var wb2 = await NoqaroTestWorkbench.StartAsync(sandboxRoot, homeDir, ct: ct))
            {
                var store2 = wb2.Get<WorkbenchStore>();
                Assert.False(store2.Current.LeftPane.IsVisible);
                Assert.True(store2.Current.BottomPane.IsVisible);
                Assert.Equal(problemsId, store2.Current.BottomPane.ActiveTool);

                var problemsPane2 = wb2.Window.GetVisualDescendants()
                    .OfType<Noqaro.Workbench.Shell.Docking.JewelDockPane>()
                    .Single(p => Equals(p.PaneKey, problemsId));
                Assert.Equal(336, problemsPane2.Size);

                await wb2.CloseWindowAsync(ct);
            }
        }
        finally
        {
            if (Directory.Exists(sandboxRoot))
            {
                try { Directory.Delete(sandboxRoot, recursive: true); } catch { }
            }
        }
    }

    [AvaloniaFact]
    public async Task CommandPaletteAndKeymapView_SupportGearMenu_ActiveScopeDiscoverability_MultiFacetFiltering_AndScopedConflictRules()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        // Verify top-right gear button replaces standalone ExtensionsToolbarButton and exposes Settings / Extensions / --- / Keymap / File Associations
        Assert.Null(wb.Window.FindControl<Button>("ExtensionsToolbarButton"));
        var gearButton = Assert.IsType<IconActionButton>(wb.Window.FindControl<IconActionButton>("SettingsGearButton"));
        var gearFlyout = Assert.IsType<MenuFlyout>(gearButton.Flyout);
        Assert.Equal(5, gearFlyout.Items.Count);
        Assert.IsType<MenuItem>(gearFlyout.Items[0]);
        Assert.IsType<MenuItem>(gearFlyout.Items[1]);
        Assert.IsType<Separator>(gearFlyout.Items[2]);
        Assert.IsType<MenuItem>(gearFlyout.Items[3]);
        Assert.IsType<MenuItem>(gearFlyout.Items[4]);

        var wsDir = wb.CreateWorkspaceDir("shortcuts-palette");
        var txtPath = Path.Combine(wsDir, "notes.txt");
        await File.WriteAllTextAsync(txtPath, "line 1\nline 2\n", ct);

        var workspace = wb.Get<WorkspaceService>();
        var fileSystems = wb.Get<FileSystemRegistry>();
        await workspace.CreateWorkspaceAsync("ShortcutsProj", activate: true, ct);
        await workspace.MountUriAsync(fileSystems.FromLocalPath(wsDir), ct: ct);

        var store = wb.Get<WorkbenchStore>();
        var paletteVm = wb.Get<CommandPaletteViewModel>();
        var localization = wb.Get<ILocalization>();
        var editors = wb.Get<IEditors>();
        var commands = wb.Get<CommandService>();

        // 1. Before opening any editor, editor-scoped commands are completely absent from Command Palette (even with ShowDisabledCommands).
        store.OpenCommandPalette(CommandPaletteScope.Commands);
        wb.RunJobs();
        paletteVm.ShowDisabledCommands = true;
        wb.RunJobs();
        Assert.DoesNotContain(paletteVm.Items, static i => i.Key == "cmd:noqaro.workbench/editor.select-next-match");
        store.CloseOverlay();
        wb.RunJobs();

        // 2. Open notes.txt -> active TextEditorSession commands appear at the top of Command Palette with localized view badge
        //    and match multi-token queries combining view name + command title.
        var txtUri = fileSystems.FromLocalPath(txtPath);
        Assert.IsType<ResourceOpened>((await editors.OpenAsync(txtUri, cancellationToken: ct)).Value);
        wb.RunJobs();

        store.OpenCommandPalette(CommandPaletteScope.Commands);
        wb.RunJobs();
        var textEditorLabel = localization[Noqaro.Workbench.L10n.EditorText];
        var nextMatchEntry = Assert.Single(paletteVm.Items, static i => i.Key == "cmd:noqaro.workbench/editor.select-next-match");
        Assert.True(nextMatchEntry.IsActiveViewScoped);
        Assert.Equal(textEditorLabel, nextMatchEntry.KindLabel);
        Assert.True(paletteVm.Items[0].IsActiveViewScoped);

        var selectNextTitle = nextMatchEntry.Title;
        paletteVm.SearchText = $"{textEditorLabel} {selectNextTitle}";
        wb.RunJobs();
        Assert.Contains(paletteVm.Items, static i => i.Key == "cmd:noqaro.workbench/editor.select-next-match");
        store.CloseOverlay();
        wb.RunJobs();

        // 3. Open Keymap standalone ViewTab -> hierarchical TreeDataGrid grouped by scope + MRU active editor pinned in Scope picker + 4-facet filtering.
        await commands.ExecuteAsync(KnownWorkbenchIds.Commands.OpenKeymap, ct);
        wb.RunJobs();

        var keymapView = wb.Window.GetVisualDescendants().OfType<KeymapView>().Single();
        var keymapVm = Assert.IsType<KeymapViewModel>(keymapView.DataContext);

        // Groups include Workbench and Text Editor
        Assert.Contains(keymapVm.RootNodes, static g => g.IsGroup && g.ScopeKey == KeymapViewModel.WorkbenchScopeKey);
        Assert.Contains(keymapVm.RootNodes, static g => g.IsGroup && g.ScopeKey == "editor:noqaro.workbench/text");

        // Scope picker options pin the open Text Editor view under Active View
        var pickerOptions = keymapVm.BuildScopePickerOptions();
        Assert.Contains(pickerOptions, o => o.ScopeKey == "editor:noqaro.workbench/text" && o.GroupHeader == localization[Noqaro.Workbench.L10n.ShortcutsScopeCurrent]);

        // Scope filter narrows to Text Editor only (including editor-scoped Undo/Redo)
        keymapVm.SelectScopeKey("editor:noqaro.workbench/text");
        wb.RunJobs();
        var singleGroup = Assert.Single(keymapVm.RootNodes);
        Assert.Equal("editor:noqaro.workbench/text", singleGroup.ScopeKey);
        Assert.Contains(keymapVm.Rows, static r => r.Id == KnownWorkbenchIds.Commands.EditorUndo);
        Assert.Contains(keymapVm.Rows, static r => r.Id == KnownWorkbenchIds.Commands.EditorRedo);

        // Focusing a ToolWindow pane switches ActiveScope to ToolWindowCommandScope and hides Editor-scoped commands from Command Palette
        var dock = wb.Window.FindControl<Noqaro.Workbench.Shell.Docking.JewelDock>("Dock")!;
        var explorerPane = dock.Panes.First(p => Equals(p.PaneKey, KnownWorkbenchIds.ToolWindows.Explorer));
        wb.Get<WindowFocusService>().FocusPane(explorerPane, isKeyboard: true);
        wb.RunJobs();

        var targetProvider = wb.Get<ICommandTargetProvider>();
        Assert.Equal(new Noqaro.Extensibility.Modules.ToolWindowCommandScope(KnownWorkbenchIds.ToolWindows.Explorer), targetProvider.ActiveScope);

        store.OpenCommandPalette(CommandPaletteScope.Commands);
        wb.RunJobs();
        Assert.DoesNotContain(paletteVm.Items, static i => i.Key == "cmd:noqaro.workbench/editor.undo");
        store.CloseOverlay();
        wb.RunJobs();

        // Key filter (Ctrl+D) matches editor.select-next-match
        keymapVm.SelectScopeKey(null);
        keymapVm.IsRecordingFilterKeys = true;
        Assert.True(keymapVm.HandleFilterChord(new KeyChord(InputModifiers.Control, InputKey.D)));
        wb.RunJobs();
        Assert.Contains(keymapVm.Rows, static r => r.Id == new CommandId("noqaro.workbench/editor.select-next-match"));

        // Clear all filters
        keymapVm.ClearFiltersCommand.Execute(null);
        wb.RunJobs();
        Assert.False(keymapVm.HasActiveFilters);

        // Scoped conflict vs cross-scope coexistence:
        // Recording Ctrl+F on editor.replace conflicts within Text Editor (already bound to editor.find in same scope -> ErrorMessage),
        // whereas recording Ctrl+S on editor.replace overrides Workbench Save without hard error (CoexistenceInfoMessage != null, SameKeyPeers populated)!
        var replaceRow = keymapVm.Rows.Single(static r => r.Id == new CommandId("noqaro.workbench/editor.replace"));
        keymapVm.BeginRecording(replaceRow);
        await keymapVm.HandleRecordingChordAsync(new KeyChord(InputModifiers.Control, InputKey.F));
        Assert.True(keymapVm.HasError);
        Assert.False(keymapVm.CanSavePendingChord);

        keymapVm.BeginRecording(replaceRow);
        await keymapVm.HandleRecordingChordAsync(new KeyChord(InputModifiers.Control, InputKey.S));
        Assert.False(keymapVm.HasError);
        Assert.True(keymapVm.HasCoexistenceInfo);
        Assert.True(keymapVm.CanSavePendingChord);
        Assert.Contains(keymapVm.SameKeyPeers, static p => p.CommandId == KnownWorkbenchIds.Commands.SaveDocument);

        // Navigating via a SameKeyPeer card jumps directly to that peer command in the tree
        var savePeer = keymapVm.SameKeyPeers.Single(static p => p.CommandId == KnownWorkbenchIds.Commands.SaveDocument);
        keymapVm.CancelRecording();
        savePeer.NavigateCommand.Execute(null);
        wb.RunJobs();
        Assert.Equal(KnownWorkbenchIds.Commands.SaveDocument, keymapVm.SelectedRow?.Id);

        await wb.CloseWindowAsync(ct);
    }
}
