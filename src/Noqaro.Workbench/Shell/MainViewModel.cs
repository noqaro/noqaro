using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Accounts;
using Noqaro.Workbench.Features.Documents;
using Noqaro.Workbench.Features.Notifications;
using Noqaro.Workbench.Features.Terminal;
using Noqaro.Workbench.Shell.Chrome;
using Noqaro.Workbench.Shell.ToolWindows;
using R3;

namespace Noqaro.Workbench.Shell;

internal sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly TabHost _editors;
    private readonly WorkspaceService _workspace;
    private readonly DocumentService _documents;
    private readonly SettingsService _settings;
    private readonly ILocalization _localization;
    private readonly LifetimeDefinition _lifetime = new();

    public MainViewModel(
        TabHost editors,
        ToolWindowHost toolWindows,
        WorkspaceService workspace,
        DocumentService documents,
        SettingsService settings,
        FileSystemRegistry fileSystems,
        WorkbenchCommands commands,
        NotificationCenterViewModel notifications,
        AccountPopupViewModel accounts,
        StatusBarViewModel statusBar,
        DocumentTabsViewModel documentTabs,
        EditorSwitcherViewModel editorSwitcher,
        ExtensionRegistry extensions,
        ILocalization localization,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _editors = editors;
        ToolWindows = toolWindows;
        _workspace = workspace;
        _documents = documents;
        _settings = settings;
        _localization = localization;
        FileSystems = fileSystems;
        Commands = commands;
        Notifications = notifications;
        Accounts = accounts;
        StatusBar = statusBar;
        DocumentTabs = documentTabs;
        EditorSwitcher = editorSwitcher;

        ShowStripeLabels = _settings.Get(AppearanceSettings.ToolStripeLabels) == ToolStripeLabelMode.IconAndText;
        _settings.Observe(AppearanceSettings.ToolStripeLabels)
            .Subscribe(ui.OnUi<ToolStripeLabelMode>(mode => ShowStripeLabels = mode == ToolStripeLabelMode.IconAndText))
            .AttachTo(_lifetime.Lifetime);

        BackgroundSettings = _settings.Get(AppearanceSettings.Background);
        _settings.Observe(AppearanceSettings.Background)
            .Subscribe(ui.OnUi<WorkbenchBackgroundSettings>(bg => BackgroundSettings = bg))
            .AttachTo(_lifetime.Lifetime);

        InterceptTerminalShortcuts = _settings.Get(TerminalSettings.InterceptWorkbenchShortcuts);
        _settings.Observe(TerminalSettings.InterceptWorkbenchShortcuts)
            .Subscribe(ui.OnUi<bool>(val => InterceptTerminalShortcuts = val))
            .AttachTo(_lifetime.Lifetime);

        RefreshWorkspaceSummary(workspace.Current);
        workspace.HostState.Subscribe(ui.OnUi<HostWorkspaceState>(RefreshWorkspaceSummary)).AttachTo(_lifetime.Lifetime);

        RefreshExtensionIndicators(extensions.Current);
        extensions.State.Subscribe(ui.OnUi<ExtensionSystemState>(RefreshExtensionIndicators)).AttachTo(_lifetime.Lifetime);

        _editors.Tabs.CollectionChanged += OnTabsCollectionChanged;
        _lifetime.Lifetime.OnTermination(() => _editors.Tabs.CollectionChanged -= OnTabsCollectionChanged);
        _editors.ActiveTab.Subscribe(_ => OnPropertyChanged(nameof(SelectedDocument))).AttachTo(_lifetime.Lifetime);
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
        _lifetime.Lifetime.RunBackground(token =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
            return _settings.ReloadAsync(linked.Token);
        });
        _lifetime.Lifetime.RunBackground(token =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
            return _documents.CheckExternalChangesAsync(linked.Token);
        });
    }

    private void OnTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        OnPropertyChanged(nameof(HasDocuments));

    private void RefreshWorkspaceSummary(HostWorkspaceState state)
    {
        WorkspaceSummary = state switch
        {
            NoHostWorkspace => _localization[L10n.ShellWorkspaceNone],
            OpenHostWorkspace open => open.Mounts.Length > 1
                ? $"{open.Name} ({open.Mounts.Length})"
                : open.Name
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

    public void Dispose() => _lifetime.Dispose();
}
