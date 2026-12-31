using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Noqaro.Workbench.Accounts;
using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Platform;
using Noqaro.Workbench.Ports;
using Noqaro.Workbench.Secrets;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Features.Accounts;
using Noqaro.Workbench.Features.CommandPalette;
using Noqaro.Workbench.Features.Knowledge;
using Noqaro.Workbench.Features.Platform;
using Noqaro.Workbench.Features.Secrets;
using Noqaro.Workbench.Shell.Chrome;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Notifications;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.ToolWindows;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Shell;

public static class ShellServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        public void AddNoqaroWorkbenchShell()
        {
            services.TryAddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
            services.TryAddSingleton<WorkbenchWindowHost>();
            services.TryAddSingleton<WorkbenchRestartSignal>();
            services.TryAddSingleton<WorkbenchLifetime>();

            services.TryAddSingleton<WorkbenchSecretPromptPort>();
            services.TryAddSingleton<ISecretPromptPort>(sp => sp.GetRequiredService<WorkbenchSecretPromptPort>());

            services.TryAddSingleton<IAccountConsentPort, WorkbenchAccountConsentPort>();

            services.TryAddSingleton<WorkbenchFilePickerPort>();
            services.TryAddSingleton<IFilePickerPort>(sp => sp.GetRequiredService<WorkbenchFilePickerPort>());
            services.TryAddSingleton<WorkbenchClipboardPort>();
            services.TryAddSingleton<IClipboard>(sp => sp.GetRequiredService<WorkbenchClipboardPort>());

            services.TryAddSingleton<WorkbenchSettingsWriteGuard>();
            services.TryAddSingleton<ISettingsWriteGuard>(p => p.GetRequiredService<WorkbenchSettingsWriteGuard>());

            services.TryAddSingleton<IDialogHost, JewelDialogHost>();
            services.TryAddSingleton<IWorkbenchPrompts, JewelWorkbenchPrompts>();
            services.TryAddSingleton<IDialogs>(p => p.GetRequiredService<IWorkbenchPrompts>());
            services.TryAddSingleton<IPathPickerService, ManagedPathPickerService>();

            services.TryAddSingleton<WindowFocusService>();
            services.TryAddSingleton<IAppUriNavigationPort, WorkbenchUriNavigationAdapter>();
            services.TryAddSingleton<IAppUriConfirmationPort, WorkbenchUriConfirmationAdapter>();
            services.TryAddSingleton<KnowledgeWorkbenchActions>();

            services.TryAddSingleton<EditorViewFactory>();
            services.TryAddSingleton<OpenResourceWorkflow>();

            services.TryAddSingleton<ToolWindowContextRegistry>();
            services.TryAddSingleton<Noqaro.Extensibility.Modules.IToolWindowContextResolver>(p => p.GetRequiredService<ToolWindowContextRegistry>());
            services.TryAddSingleton<ToolWindowHost>();
            services.TryAddSingleton<IToolWindows>(p => p.GetRequiredService<ToolWindowHost>());

            services.TryAddSingleton<WorkbenchTabHost>();
            services.TryAddSingleton<WorkbenchCommandTargetProvider>();
            services.TryAddSingleton<ICommandTargetProvider>(p => p.GetRequiredService<WorkbenchCommandTargetProvider>());
            services.TryAddSingleton<DocumentSaveWorkflow>();
            services.TryAddSingleton<DocumentRecoveryTracker>();
            services.TryAddSingleton<WorkspaceTabSessionPersistence>();
            services.TryAddSingleton<DocumentCloseCoordinator>();
            services.TryAddSingleton<WorkbenchEditorsService>();
            services.TryAddSingleton<WorkbenchViewTabsService>();
            services.TryAddSingleton<DocumentSessionCoordinator>();
            services.TryAddSingleton<IEditors>(p => p.GetRequiredService<WorkbenchEditorsService>());
            services.TryAddSingleton<IViewTabs>(p => p.GetRequiredService<WorkbenchViewTabsService>());
            services.TryAddSingleton<IWorkspaceCloseGuard>(p => p.GetRequiredService<DocumentCloseCoordinator>());

            services.TryAddSingleton<WorkbenchCommands>();
            services.TryAddSingleton<NotificationCenterViewModel>();
            services.TryAddSingleton<AccountPopupViewModel>();
            services.TryAddSingleton<WorkspaceSelectionTracker>();
            services.TryAddSingleton<StatusBarViewModel>();
            services.TryAddSingleton<DocumentTabsViewModel>();
            services.TryAddSingleton<EditorSwitcherViewModel>();

            services.TryAddSingleton<IWorkbenchNavigator>(sp => new WorkbenchNavigator(
                sp.GetRequiredService<WorkbenchWindowHost>(),
                sp.GetRequiredService<IViewTabs>(),
                sp.GetRequiredService<IUiDispatcher>(),
                sp.GetRequiredService<ExtensionFocusRequestStore>(),
                sp.GetRequiredService<Noqaro.Workbench.Features.About.AboutDialogLauncher>()));

            services.TryAddSingleton<MainViewModel>();
            services.AddSingleton<IPaletteProvider, CommandPaletteProvider>();
            services.AddSingleton<IPaletteProvider, FilePaletteProvider>();
            services.AddSingleton<IPaletteProvider, ToolWindowPaletteProvider>();
            services.TryAddSingleton<CommandPaletteViewModel>();
            services.TryAddSingleton<Bootstrap.ActivationTargetDispatcher>();
            services.TryAddSingleton<WorkbenchDropHandler>();
            services.TryAddSingleton<MainWindowServices>();
            services.TryAddSingleton(sp => new MainWindow(
                sp.GetRequiredService<MainViewModel>(),
                sp.GetRequiredService<CommandPaletteViewModel>(),
                sp.GetRequiredService<MainWindowServices>()));
        }
    }
}

internal sealed class WorkbenchSettingsWriteGuard : ISettingsWriteGuard
{
    private readonly Lock _gate = new();
    private readonly List<Func<bool>> _checks = [];

    public IDisposable Register(Func<bool> hasUnsavedSettings)
    {
        lock (_gate)
            _checks.Add(hasUnsavedSettings);

        return new Registration(this, hasUnsavedSettings);
    }

    public bool HasUnsavedSettingsDocument()
    {
        Func<bool>[] snapshot;
        lock (_gate)
            snapshot = [.. _checks];

        foreach (var check in snapshot)
        {
            if (check())
                return true;
        }

        return false;
    }

    private void Unregister(Func<bool> check)
    {
        lock (_gate)
            _checks.Remove(check);
    }

    private sealed class Registration(WorkbenchSettingsWriteGuard owner, Func<bool> check) : IDisposable
    {
        private WorkbenchSettingsWriteGuard? _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Unregister(check);
    }
}
