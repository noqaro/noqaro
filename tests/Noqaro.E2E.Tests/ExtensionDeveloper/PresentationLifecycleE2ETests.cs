using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Runtime;
using Xunit;

namespace Noqaro.E2E.Tests.ExtensionDeveloper;

public sealed class PresentationLifecycleE2ETests
{
    private sealed class LifecycleRecorder
    {
        public List<string> Events { get; } = [];
        public TaskCompletionSource InitGate { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DrainGate { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool HoldDrainOnCancel { get; set; }
        public bool AllowClose { get; set; } = true;
        public int ViewConstructedCount { get; set; }

        public void ResetGates()
        {
            InitGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            DrainGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private sealed class AsyncLifecycleViewTabVm : IViewTab, IInitialize, IGuardClose
    {
        private readonly LifecycleRecorder _recorder;
        private readonly IViewTabContext _context;

        public AsyncLifecycleViewTabVm(IViewTabContext context, LifecycleRecorder recorder)
        {
            _context = context;
            _recorder = recorder;
            _recorder.Events.Add($"ctor:{context.InstanceKey}:closed={context.Closed.IsCancellationRequested}");
        }

        public IViewTabContext Context => _context;

        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            _recorder.Events.Add($"init-start:{_context.InstanceKey}");
            try
            {
                await _recorder.InitGate.Task.WaitAsync(cancellationToken);
                _recorder.Events.Add($"init-end:{_context.InstanceKey}");
            }
            catch (OperationCanceledException)
            {
                _recorder.Events.Add($"init-canceled:{_context.InstanceKey}:ctxClosed={_context.Closed.IsCancellationRequested}");
                if (_recorder.HoldDrainOnCancel)
                    await _recorder.DrainGate.Task;
                _recorder.Events.Add($"init-drained:{_context.InstanceKey}");
                throw;
            }
        }

        public Task<bool> CanCloseAsync()
        {
            _recorder.Events.Add($"can-close:{_context.InstanceKey}:{_recorder.AllowClose}");
            return Task.FromResult(_recorder.AllowClose);
        }

        public ValueTask DisposeAsync()
        {
            _recorder.Events.Add($"dispose:{_context.InstanceKey}:ctxClosed={_context.Closed.IsCancellationRequested}");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class AsyncLifecycleView : Border
    {
        public AsyncLifecycleView(AsyncLifecycleViewTabVm vm, LifecycleRecorder recorder)
        {
            recorder.ViewConstructedCount++;
            recorder.Events.Add($"view-ctor:{vm.Context.InstanceKey}");
        }
    }

    [AvaloniaFact]
    public async Task ViewTab_LifecycleOrder_Spinner_EarlyCloseSkipsViewAndDrainsBeforeDispose_AndMruCtrlW()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var recorder = new LifecycleRecorder();
        var owner = new ExtensionId("acme.lifecycle");
        var extBuilder = new ExtensionBuilder(owner);
        extBuilder.Services.AddSingleton(recorder);
        extBuilder.AddViewTab<AsyncLifecycleViewTabVm, AsyncLifecycleView>(
            "inspector",
            new ViewTabOptions { Title = new LocalizationKey("tab-inspector") });

        var extServices = new ServiceCollection();
        extBuilder.CopyServicesTo(extServices);
        await using var extSp = extServices.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var vtReg = Assert.Single(extBuilder.RegisteredViewTabs);
        wb.Get<ContributionRegistry>().Mount(owner, ExtensionContributionSet.Empty(owner) with
        {
            ViewTabs =
            [
                new ViewTabContributionItem(
                    new ViewTabEntry(vtReg.Id, new ScopedLocalizationKey(owner, vtReg.Title), vtReg.Icon),
                    vtReg.ViewModelType,
                    (_, ctx) => vtReg.Factory(extSp, ctx))
            ]
        });

        var viewTabs = wb.Get<IViewTabs>();
        var tabHost = wb.Get<WorkbenchTabHost>();

        // 1. Open "first": while InitializeAsync is pending, CircularProgressSpinner is mounted and View is NOT constructed yet
        Assert.True(await viewTabs.OpenAsync(vtReg.Id, "first"));
        wb.RunJobs();

        var firstTab = Assert.Single(tabHost.Tabs);
        var firstVm = Assert.IsType<AsyncLifecycleViewTabVm>(((ViewTabItem)firstTab).ViewModel);
        Assert.True(firstVm.Context.IsActive.CurrentValue);
        Assert.Equal(0, recorder.ViewConstructedCount);
        var spinnerBorder = Assert.IsType<Border>(firstTab.View);
        Assert.IsType<CircularProgressSpinner>(spinnerBorder.Child);

        // Complete InitializeAsync -> View is constructed and replaces CircularProgressSpinner
        recorder.InitGate.TrySetResult();
        await NoqaroTestWorkbench.WaitUntilAsync(() => firstTab.View is AsyncLifecycleView, ct);
        wb.RunJobs();
        Assert.Equal(1, recorder.ViewConstructedCount);

        // 2. Open "early-cancel": close while InitializeAsync is still awaiting -> cancels Closed token, skips View .ctor, drains before DisposeAsync
        recorder.ResetGates();
        recorder.HoldDrainOnCancel = true;
        Assert.True(await viewTabs.OpenAsync(vtReg.Id, "early-cancel"));
        wb.RunJobs();
        Assert.False(firstVm.Context.IsActive.CurrentValue);

        var closeTask = viewTabs.CloseAsync(vtReg.Id, "early-cancel");
        await NoqaroTestWorkbench.WaitUntilAsync(
            () => recorder.Events.Any(static e => e.StartsWith("init-canceled:early-cancel", StringComparison.Ordinal)),
            ct);

        // DisposeAsync MUST NOT have run before InitializeAsync finishes draining!
        Assert.DoesNotContain(recorder.Events, static e => e.StartsWith("dispose:early-cancel", StringComparison.Ordinal));
        Assert.Equal(1, recorder.ViewConstructedCount);

        recorder.DrainGate.TrySetResult();
        Assert.True(await closeTask);
        wb.RunJobs();

        var cancelIdx = recorder.Events.FindIndex(static e => e.StartsWith("init-canceled:early-cancel", StringComparison.Ordinal));
        var drainIdx = recorder.Events.FindIndex(static e => e == "init-drained:early-cancel");
        var disposeIdx = recorder.Events.FindIndex(static e => e.StartsWith("dispose:early-cancel:ctxClosed=True", StringComparison.Ordinal));
        Assert.True(cancelIdx >= 0 && drainIdx > cancelIdx && disposeIdx > drainIdx);
        Assert.DoesNotContain(recorder.Events, static e => e == "view-ctor:early-cancel");

        // 3. MRU Focus Fallback + Built-in Ctrl+W (noqaro.workbench/tab.close):
        // Open "second" and "third", re-focus "first", then open "fourth" -> MRU is [fourth, first, third, second].
        // Closing "fourth" via tab.close command must fall back to "first" (MRU), NOT adjacent "third"!
        recorder.HoldDrainOnCancel = false;
        recorder.ResetGates();
        recorder.InitGate.TrySetResult();

        Assert.True(await viewTabs.OpenAsync(vtReg.Id, "second"));
        Assert.True(await viewTabs.OpenAsync(vtReg.Id, "third"));
        firstVm.Context.Activate();
        wb.RunJobs();
        Assert.True(firstVm.Context.IsActive.CurrentValue);

        Assert.True(await viewTabs.OpenAsync(vtReg.Id, "fourth"));
        wb.RunJobs();
        Assert.Equal("fourth", ((ViewTabItem)tabHost.SelectedTab!).InstanceKey);

        var commands = wb.Get<CommandService>();
        var closeTabCmd = new CommandId($"{HostContract.WorkbenchOwnerId}/tab.close");
        Assert.True(commands.CanExecute(closeTabCmd));
        await commands.ExecuteAsync(closeTabCmd, ct);
        wb.RunJobs();

        Assert.Equal("first", ((ViewTabItem)tabHost.SelectedTab!).InstanceKey);
        Assert.True(firstVm.Context.IsActive.CurrentValue);
    }

    private sealed class GuardedAsyncSettingsPageVm(
        ISettingsPageContext context,
        LifecycleRecorder recorder) : ISettingsPage, IInitialize, IGuardClose
    {
        public SettingsPageId Id => context.Id;

        public async Task InitializeAsync(CancellationToken cancellationToken)
        {
            recorder.Events.Add($"settings-init-start:{context.Id.Value}");
            await recorder.InitGate.Task.WaitAsync(cancellationToken);
            recorder.Events.Add($"settings-init-end:{context.Id.Value}");
        }

        public Task<bool> CanCloseAsync()
        {
            recorder.Events.Add($"settings-can-close:{recorder.AllowClose}");
            return Task.FromResult(recorder.AllowClose);
        }
    }

    [AvaloniaFact]
    public async Task SettingsPage_SupportsAsyncSpinnerAndIGuardCloseOnNodeSwitchAndDialogClose()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wb = await NoqaroTestWorkbench.StartAsync(ct: ct);

        var recorder = new LifecycleRecorder();
        var owner = new ExtensionId("acme.settingsguard");
        var extBuilder = new ExtensionBuilder(owner);
        extBuilder.Services.AddSingleton(recorder);
        extBuilder.AddSettingsPage<GuardedAsyncSettingsPageVm, Border>(
            "custom",
            new SettingsPageOptions
            {
                Title = new LocalizationKey("page-custom"),
                Description = new LocalizationKey("page-custom-desc")
            });

        var extServices = new ServiceCollection();
        extBuilder.CopyServicesTo(extServices);
        await using var extSp = extServices.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var pageReg = Assert.Single(extBuilder.RegisteredSettingsPages);
        wb.Get<ContributionRegistry>().Mount(owner, ExtensionContributionSet.Empty(owner) with
        {
            SettingsPages =
            [
                new SettingsPageContributionItem(
                    new SettingsPageEntry(pageReg.Id, new ScopedLocalizationKey(owner, pageReg.Title), new ScopedLocalizationKey(owner, pageReg.Description), pageReg.Layout, pageReg.Order),
                    pageReg.ViewModelType,
                    (_, ctx) => pageReg.Factory(extSp, ctx))
            ]
        });

        var launcher = wb.Get<SettingsDialogLauncher>();
        await launcher.ShowOrActivateAsync($"section:{pageReg.Id.Value}", ct);
        wb.RunJobs();

        var dialog = launcher.OpenWindow!;
        Assert.NotNull(dialog);

        // Spinner shown while InitializeAsync is pending
        Assert.NotNull(dialog.GetVisualDescendants().OfType<CircularProgressSpinner>().FirstOrDefault());

        recorder.InitGate.TrySetResult();
        await NoqaroTestWorkbench.WaitUntilAsync(
            () => recorder.Events.Contains($"settings-init-end:{pageReg.Id.Value}"),
            ct);
        wb.RunJobs();

        // Guard blocks closing the Settings dialog when AllowClose = false
        recorder.AllowClose = false;
        Assert.NotNull(dialog.ClosingGuard);
        Assert.False(await dialog.ClosingGuard!());

        // Guard blocks switching to another settings node in the tree
        var settingsView = dialog.GetVisualDescendants().OfType<SettingsView>().Single();
        var settingsVm = (SettingsViewModel)settingsView.DataContext!;
        var currentLeaf = settingsVm.SelectedNode;
        var otherLeaf = settingsVm.FilteredRootNodes.SelectMany(static g => g.Children).First(n => !ReferenceEquals(n, currentLeaf));
        settingsVm.SelectedNode = otherLeaf;
        wb.RunJobs();
        Assert.Same(currentLeaf, settingsVm.SelectedNode);

        // Once AllowClose = true, both node switching and dialog close succeed
        recorder.AllowClose = true;
        Assert.True(await dialog.ClosingGuard!());
        dialog.Close();
        wb.RunJobs();
    }
}
