using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.Accounts;
using Noqaro.Workbench.Features.Terminal;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell.Chrome;
using Noqaro.Workbench.Shell.Notifications;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.ToolWindows;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Workspace;
using R3;

namespace Noqaro.Workbench.Shell;

internal sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly WorkbenchTabHost _editors;
    private readonly WorkspaceService _workspace;
    private readonly DocumentRegistry _documentRegistry;
    private readonly SettingsService _settings;
    private readonly ILocalization _localization;
    private DisposableBag _subscriptions;

    public MainViewModel(
        WorkbenchTabHost editors,
        ToolWindowHost toolWindows,
        WorkspaceService workspace,
        DocumentRegistry documentRegistry,
        SettingsService settings,
        WorkbenchSettingsWriteGuard settingsWriteGuard,
        VfsResourceStorage resourceStorage,
        FileSystemRegistry fileSystems,
        WorkbenchCommands commands,
        NotificationCenterViewModel notifications,
        AccountPopupViewModel accounts,
        StatusBarViewModel statusBar,
        DocumentTabsViewModel documentTabs,
        EditorSwitcherViewModel editorSwitcher,
        ExtensionManager extensions,
        ILocalization localization,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _editors = editors;
        ToolWindows = toolWindows;
        _workspace = workspace;
        _documentRegistry = documentRegistry;
        _settings = settings;
        _localization = localization;
        FileSystems = fileSystems;
        Commands = commands;
        Notifications = notifications;
        Accounts = accounts;
        StatusBar = statusBar;
        DocumentTabs = documentTabs;
        EditorSwitcher = editorSwitcher;

        _subscriptions.Add(settingsWriteGuard.Register(() => _editors.DocumentTabs.Any(tab =>
            tab.IsDirty && resourceStorage.IsSameResource(tab.Resource, _settings.Resource))));

        ShowStripeLabels = _settings.Get(AppearanceSettings.ToolStripeLabels) == ToolStripeLabelMode.IconAndText;
        _subscriptions.Add(_settings.Observe(AppearanceSettings.ToolStripeLabels)
            .Subscribe(ui.OnUi<ToolStripeLabelMode>(mode => ShowStripeLabels = mode == ToolStripeLabelMode.IconAndText)));

        BackgroundSettings = _settings.Get(AppearanceSettings.Background);
        _subscriptions.Add(_settings.Observe(AppearanceSettings.Background)
            .Subscribe(ui.OnUi<WorkbenchBackgroundSettings>(bg => BackgroundSettings = bg)));

        InterceptTerminalShortcuts = _settings.Get(TerminalSettings.InterceptWorkbenchShortcuts);
        _subscriptions.Add(_settings.Observe(TerminalSettings.InterceptWorkbenchShortcuts)
            .Subscribe(ui.OnUi<bool>(val => InterceptTerminalShortcuts = val)));

        RefreshWorkspaceSummary(workspace.Current);
        _subscriptions.Add(workspace.HostState.Subscribe(ui.OnUi<HostWorkspaceState>(RefreshWorkspaceSummary)));

        RefreshExtensionIndicators(extensions.Current);
        _subscriptions.Add(extensions.State.Subscribe(ui.OnUi<ExtensionSystemState>(RefreshExtensionIndicators)));

        _editors.Tabs.CollectionChanged += OnTabsCollectionChanged;
        _subscriptions.Add(Disposable.Create(() => _editors.Tabs.CollectionChanged -= OnTabsCollectionChanged));
        _subscriptions.Add(_editors.ActiveTab.Subscribe(_ => OnPropertyChanged(nameof(SelectedDocument))));
    }

    protected override void OnLocaleChanged() => RefreshWorkspaceSummary(_workspace.Current);

    internal ToolWindowHost ToolWindows { get; }
    internal WorkbenchCommands Commands { get; }
    internal NotificationCenterViewModel Notifications { get; }
    internal AccountPopupViewModel Accounts { get; }
    internal StatusBarViewModel StatusBar { get; }
    internal DocumentTabsViewModel DocumentTabs { get; }
    internal EditorSwitcherViewModel EditorSwitcher { get; }
    public FileSystemRegistry FileSystems { get; }

    public ObservableCollection<WorkbenchTab> Documents => _editors.Tabs;
    public WorkbenchTab? SelectedDocument => _editors.SelectedTab;
    public bool HasDocuments => Documents.Count > 0;

    [ObservableProperty]
    public partial string WorkspaceSummary { get; private set; } = "No Workspace";

    [ObservableProperty]
    public partial bool ShowStripeLabels { get; private set; }

    [ObservableProperty]
    public partial WorkbenchBackgroundSettings BackgroundSettings { get; private set; } = WorkbenchBackgroundSettings.Empty;

    [ObservableProperty]
    public partial bool InterceptTerminalShortcuts { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFaultedExtensionIndicator))]
    public partial bool HasPendingExtensionRestart { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFaultedExtensionIndicator))]
    public partial bool HasFaultedExtensions { get; private set; }

    public bool HasFaultedExtensionIndicator => HasFaultedExtensions && !HasPendingExtensionRestart;

    public void InitializeShell() => ToolWindows.InitializeDefaults();

    public void OnWindowActivated(CancellationToken ct)
    {
        _settings.ReloadAsync(ct).ObserveBackground();
        _documentRegistry.CheckExternalChangesAsync(ct).ObserveBackground();
    }

    private void OnTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        OnPropertyChanged(nameof(HasDocuments));

    private void RefreshWorkspaceSummary(HostWorkspaceState state)
    {
        WorkspaceSummary = state.Value switch
        {
            NoHostWorkspace => _localization[L10n.ShellWorkspaceNone],
            OpenHostWorkspace open => open.Mounts.Length > 1
                ? $"{open.Name} ({open.Mounts.Length})"
                : open.Name,
            _ => state.Name
        };
    }

    private void RefreshExtensionIndicators(ExtensionSystemState state)
    {
        var pending = false;
        var faulted = false;
        foreach (var rec in state.Records.Values)
        {
            if (rec.RequiresRestart)
                pending = true;
            if (rec.IsFaulted)
                faulted = true;
        }

        HasPendingExtensionRestart = pending;
        HasFaultedExtensions = faulted;
    }

    public void Dispose() => _subscriptions.Dispose();
}
