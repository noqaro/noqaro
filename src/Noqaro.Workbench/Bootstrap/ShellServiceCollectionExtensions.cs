using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Kernel.Activation;
using Noqaro.Workbench.Features.Accounts;
using Noqaro.Workbench.Features.CommandPalette;
using Noqaro.Workbench.Features.Commands;
using Noqaro.Workbench.Features.Documents;
using Noqaro.Workbench.Features.Knowledge;
using Noqaro.Workbench.Features.Notifications;
using Noqaro.Workbench.Features.Secrets;
using Noqaro.Workbench.Shell.Chrome;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Shell.ToolWindows;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Bootstrap;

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
            services.TryAddSingleton<WorkbenchStore>();

            services.TryAddSingleton<SecretPrompts>();
            services.TryAddSingleton<ISecretPrompts>(sp => sp.GetRequiredService<SecretPrompts>());

            services.TryAddSingleton<IAccountPrompts, AccountPrompts>();

            services.TryAddSingleton<FilePickerPrompts>();
            services.TryAddSingleton<IFilePickerPrompts>(sp => sp.GetRequiredService<FilePickerPrompts>());
            services.TryAddSingleton<AvaloniaClipboard>();
            services.TryAddSingleton<IClipboard>(sp => sp.GetRequiredService<AvaloniaClipboard>());

            services.TryAddSingleton<IDialogHost, JewelDialogHost>();
            services.TryAddSingleton<IWorkbenchPrompts, JewelWorkbenchPrompts>();
            services.TryAddSingleton<IDialogs>(p => p.GetRequiredService<IWorkbenchPrompts>());
            services.TryAddSingleton<IPathPickerService, ManagedPathPickerService>();

            services.TryAddSingleton<WindowFocusService>();
            services.TryAddSingleton<IUriPrompts, UriPrompts>();
            services.TryAddSingleton<IKnowledgePrompts, KnowledgePrompts>();

            services.TryAddSingleton<EditorViewFactory>();
            services.TryAddSingleton<ResourceOpener>();

            services.TryAddSingleton<ToolWindowContextRegistry>();
            services.TryAddSingleton<IToolWindowContextResolver>(p => p.GetRequiredService<ToolWindowContextRegistry>());
            services.TryAddSingleton<ToolWindowHost>();
            services.TryAddSingleton<IToolWindows>(p => p.GetRequiredService<ToolWindowHost>());

            services.TryAddSingleton<TabSaver>();
            services.TryAddSingleton<TabHost>();
            services.TryAddSingleton<CommandTargetProvider>();
            services.TryAddSingleton<ICommandTargetProvider>(p => p.GetRequiredService<CommandTargetProvider>());
            services.TryAddSingleton<DocumentRecoveryTracker>();
            services.TryAddSingleton<TabSessionStore>();
            services.TryAddSingleton<TabCloser>();
            services.TryAddSingleton<EditorService>();
            services.TryAddSingleton<ViewTabService>();
            services.TryAddSingleton<TabSessionRestorer>();
            services.TryAddSingleton<IEditors>(p => p.GetRequiredService<EditorService>());
            services.TryAddSingleton<IViewTabs>(p => p.GetRequiredService<ViewTabService>());
            services.TryAddSingleton<IWorkspaceCloseGuard>(p => p.GetRequiredService<TabCloser>());
            services.TryAddSingleton<IExtensionUiHost, WorkbenchExtensionUiHost>();

            services.TryAddSingleton<WorkbenchCommands>();
            services.TryAddSingleton<NotificationCenterViewModel>();
            services.TryAddSingleton<AccountPopupViewModel>();
            services.TryAddSingleton<WorkspaceSelectionTracker>();
            services.TryAddSingleton<StatusBarViewModel>();
            services.TryAddSingleton<DocumentTabsViewModel>();
            services.TryAddSingleton<EditorSwitcherViewModel>();

            services.TryAddSingleton<WorkbenchNavigator>();
            services.TryAddSingleton<IWorkbenchNavigator>(sp => sp.GetRequiredService<WorkbenchNavigator>());
            services.TryAddSingleton<IHostNavigator>(sp => sp.GetRequiredService<WorkbenchNavigator>());

            services.TryAddSingleton<MainViewModel>();
            services.AddSingleton<IPaletteProvider, CommandPaletteProvider>();
            services.AddSingleton<IPaletteProvider, FilePaletteProvider>();
            services.AddSingleton<IPaletteProvider, ToolWindowPaletteProvider>();
            services.TryAddSingleton<CommandPaletteViewModel>();
            services.TryAddSingleton<ActivationTargetDispatcher>();
            services.TryAddSingleton<WorkbenchDropHandler>();
            services.TryAddSingleton<MainWindowServices>();
            services.TryAddSingleton(sp => new MainWindow(
                sp.GetRequiredService<MainViewModel>(),
                sp.GetRequiredService<CommandPaletteViewModel>(),
                sp.GetRequiredService<MainWindowServices>()));
        }
    }
}
