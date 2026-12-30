using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Jewel.Icons;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Workspace;
using R3;

namespace Noqaro.Workbench.Editors;

public abstract partial class WorkbenchTab(
    ILocalization localization,
    IUiDispatcher ui) : ViewModelBase(localization, ui)
{
    public abstract string Title { get; }
    public string Header => Title;
    public abstract string ResourceAddress { get; }
    public abstract IconSource Icon { get; }
    public abstract IconKey? IconKey { get; }
    public abstract Control View { get; }

    public virtual bool IsDirty => false;
    public virtual bool IsOutsideWorkspace => false;
    public virtual bool IsModifiedExternally => false;
    public virtual bool IsDeletedExternally => false;

    [ObservableProperty]
    public partial bool IsSelected { get; internal set; }

    partial void OnIsSelectedChanged(bool value) => OnActiveStateChanged(value);

    protected virtual void OnActiveStateChanged(bool isActive) { }

    internal abstract EditorContextFlags DeriveContextFlags();
    internal abstract Task<bool> CanCloseAsync();
    internal abstract Task CloseAsync();
}

public sealed partial class DocumentTab : WorkbenchTab
{
    private readonly EditorView _editorView;
    private readonly WorkspaceAccessPolicy _workspacePolicy;
    private readonly ILocalization _localization;
    private readonly Action<DocumentTab, bool>? _onMetadataChanged;
    private readonly Action<DocumentTab>? _onInstanceReplaced;
    private readonly IDisposable _infoSubscription;
    private readonly IDisposable _controlSubscription;
    private readonly IDisposable _instanceSubscription;
    private readonly IDisposable _workspaceSubscription;
    private readonly IconSource _icon;
    private readonly IconKey? _iconKey;
    private Control _currentControl;
    private DocumentInfo _info;

    internal DocumentTab(
        EditorView editorView,
        WorkspaceAccessPolicy workspacePolicy,
        IUiDispatcher ui,
        ILocalization localization,
        IconSource icon,
        Action<DocumentTab, bool>? onMetadataChanged = null,
        Action<DocumentTab>? onInstanceReplaced = null)
        : base(localization, ui)
    {
        _editorView = editorView;
        _workspacePolicy = workspacePolicy;
        _localization = localization;
        _onMetadataChanged = onMetadataChanged;
        _onInstanceReplaced = onInstanceReplaced;
        _currentControl = editorView.InitialControl;
        _info = editorView.InitialInfo;
        EditorId = editorView.EditorId;
        EditorNameKey = editorView.EditorNameKey;
        _icon = icon;
        _iconKey = WorkbenchIcons.ResolveIconKey(icon);

        _infoSubscription = editorView.DocumentLease.SubscribeInfo(ui.OnUi<DocumentInfo>(OnDocumentInfoChanged));
        _controlSubscription = editorView.ControlChanges.Subscribe(ui.OnUi<Control>(next =>
        {
            _currentControl = next;
            OnPropertyChanged(nameof(View));
        }));
        _instanceSubscription = editorView.InstanceChanges.Subscribe(
            ui.OnUi<(IDocument, IEditorSession)>(_ => _onInstanceReplaced?.Invoke(this)));
        _workspaceSubscription = workspacePolicy.Changed.Subscribe(
            ui.OnUi<Unit>(_ => OnPropertyChanged(nameof(IsOutsideWorkspace))));
    }

    internal EditorId EditorId { get; }
    internal ScopedLocalizationKey EditorNameKey { get; }
    internal DocumentModelId ModelId => _info.ModelId;
    internal DocumentId DocumentId => _info.Id;
    internal ResourceUri Resource => _info.Resource;
    internal DocumentInfo Info => _info;
    internal IDocument Document => _editorView.GetDocument();
    internal IEditorSession EditorSession => _editorView.GetSession();

    public override string Title => _info.Title;
    public override Control View => _currentControl;
    public override IconSource Icon => _icon;
    public override IconKey? IconKey => _iconKey;
    public override bool IsDirty => _info.IsDirty;
    public DocumentExternalStatus ExternalStatus => _info.ExternalStatus;
    public bool HasExternalConflict => _info.HasExternalConflict;
    public override bool IsModifiedExternally => _info.ExternalStatus == DocumentExternalStatus.ModifiedExternally;
    public override bool IsDeletedExternally => _info.ExternalStatus == DocumentExternalStatus.DeletedExternally;
    public override bool IsOutsideWorkspace => !_workspacePolicy.HostState.TryResolveWorkspacePath(Resource, out _);
    public bool IsEditorReadOnly => _info.IsReadOnly;

    public override string ResourceAddress => _info.ExternalStatus switch
    {
        DocumentExternalStatus.ModifiedExternally => _localization.Format(L10n.EditorExternalModifiedTooltip, ("resource", Resource.ToString())),
        DocumentExternalStatus.DeletedExternally => _localization.Format(L10n.EditorExternalDeletedTooltip, ("resource", Resource.ToString())),
        _ => Resource.ToString()
    };

    protected override void OnActiveStateChanged(bool isActive) =>
        _editorView.SetActive(isActive);

    internal override EditorContextFlags DeriveContextFlags()
    {
        var canReload = _info.Resource.Scheme != ResourceScheme.Untitled;
        return new EditorContextFlags(
            HasActiveDocument: true,
            CanReload: canReload);
    }

    internal override Task<bool> CanCloseAsync() =>
        _editorView.CanCloseAsync();

    internal override async Task CloseAsync()
    {
        _infoSubscription.Dispose();
        _controlSubscription.Dispose();
        _instanceSubscription.Dispose();
        _workspaceSubscription.Dispose();

        try
        {
            await _editorView.DisposeViewAsync();
        }
        finally
        {
            await _editorView.DocumentLease.DisposeAsync();
        }
    }

    internal Task<DocumentInfo> GetInfoAsync() => _editorView.DocumentLease.GetInfoAsync();

    internal async Task<DocumentSaveResult> SaveAsync(
        SaveConflictPolicy conflictPolicy = SaveConflictPolicy.Reject,
        CancellationToken cancellationToken = default)
    {
        var result = await _editorView.DocumentLease.SaveAsync(conflictPolicy, cancellationToken);
        if (result.Value is DocumentSaved(var savedInfo))
            OnDocumentInfoChanged(savedInfo);
        return result;
    }

    internal async Task<DocumentSaveResult> SaveAsAsync(
        ResourceUri destination,
        SaveAsMode mode,
        CancellationToken cancellationToken)
    {
        var result = await _editorView.DocumentLease.SaveAsAsync(destination, mode, cancellationToken);
        if (result.Value is DocumentSaved(var savedInfo))
            OnDocumentInfoChanged(savedInfo);
        return result;
    }

    internal async Task<DocumentReloadResult> ReloadAsync(CancellationToken cancellationToken = default)
    {
        var result = await _editorView.DocumentLease.ReloadAsync(cancellationToken);
        if (result.Value is DocumentReloaded(var reloadedInfo))
            OnDocumentInfoChanged(reloadedInfo);
        return result;
    }

    private void OnDocumentInfoChanged(DocumentInfo info)
    {
        var previous = _info;
        if (previous == info)
            return;

        _info = info;
        var resourceChanged = previous.Resource != info.Resource;

        if (previous.Title != info.Title)
            OnPropertyChanged(nameof(Title));

        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(ExternalStatus));
        OnPropertyChanged(nameof(HasExternalConflict));
        OnPropertyChanged(nameof(IsModifiedExternally));
        OnPropertyChanged(nameof(IsDeletedExternally));
        OnPropertyChanged(nameof(IsEditorReadOnly));
        OnPropertyChanged(nameof(IsOutsideWorkspace));
        OnPropertyChanged(nameof(ResourceAddress));

        _onMetadataChanged?.Invoke(this, resourceChanged);
    }
}

internal sealed class WorkbenchViewTabContext(
    ViewTabId id,
    string instanceKey,
    Func<ViewTabHeader> defaultHeader,
    Action<ViewTabHeader> setHeader,
    Action resetHeader,
    Action activate,
    Func<Task<bool>> closeAsync) : IViewTabContext, IDisposable
{
    private readonly ReactiveProperty<bool> _isActive = new(false);
    private readonly CancellationTokenSource _closedCts = new();
    private int _disposed;

    public ViewTabId Id { get; } = id;
    public string InstanceKey { get; } = instanceKey;
    public ReadOnlyReactiveProperty<bool> IsActive => _isActive;
    public CancellationToken Closed => _closedCts.Token;
    public ViewTabHeader DefaultHeader => defaultHeader();

    internal CancellationTokenSource ClosedCts => _closedCts;

    public void SetHeader(ViewTabHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (header.Title.IsEmpty)
            throw new ArgumentException("ViewTabHeader Title must not be empty.", nameof(header));
        setHeader(header);
    }

    public void ResetHeader() => resetHeader();
    public void Activate() => activate();
    public Task<bool> CloseAsync() => closeAsync();

    internal void SetActive(bool isActive)
    {
        if (Volatile.Read(ref _disposed) == 0)
            _isActive.Value = isActive;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _closedCts.Cancel();
        _closedCts.Dispose();
        _isActive.Dispose();
    }
}

public sealed partial class ViewTabItem : WorkbenchTab
{
    private readonly WorkbenchViewTabContext _context;
    private readonly ViewLifecycleSlot _lifecycleSlot;
    private readonly ScopedLocalizationKey _titleKey;
    private readonly IconSource _defaultIcon;
    private readonly IUiDispatcher _ui;
    private readonly ILocalization _localization;
    private readonly IDisposable _localeSubscription;
    private Control _currentControl;
    private ViewTabHeader? _customHeader;
    private string _title;
    private IconSource _icon;
    private IconKey? _iconKey;

    internal ViewTabItem(
        ViewTabId id,
        string instanceKey,
        ScopedLocalizationKey titleKey,
        ViewActivation viewActivation,
        WorkbenchViewTabContext context,
        IUiDispatcher ui,
        ILocalization localization,
        IconSource icon = default,
        ViewTabHeader? initialCustomHeader = null,
        ILogger? logger = null)
        : base(localization, ui)
    {
        Id = id;
        InstanceKey = instanceKey;
        _context = context;
        _titleKey = titleKey;
        _defaultIcon = ResourceIcons.ForViewTab(icon);
        _ui = ui;
        _localization = localization;
        _customHeader = initialCustomHeader;
        _title = initialCustomHeader is not null
            ? localization.Resolve(id.Owner, initialCustomHeader.Title)
            : localization[titleKey];
        _icon = initialCustomHeader is not null && !IsEmptyIcon(initialCustomHeader.Icon)
            ? initialCustomHeader.Icon
            : _defaultIcon;
        _iconKey = WorkbenchIcons.ResolveIconKey(_icon);

        _lifecycleSlot = new ViewLifecycleSlot(
            viewActivation,
            ownedCts: null,
            closedToken: context.Closed,
            ui: ui,
            onViewChanged: next =>
            {
                _currentControl = next;
                OnPropertyChanged(nameof(View));
            },
            slotId: string.IsNullOrEmpty(instanceKey) ? id.Value : $"{id.Value}:{instanceKey}",
            logger: logger);
        _currentControl = _lifecycleSlot.CurrentView;

        _localeSubscription = localization.Culture.Skip(1).Subscribe(
            ui.OnUi<System.Globalization.CultureInfo>(_ =>
            {
                if (_customHeader is null)
                {
                    UpdateTitle(_localization[_titleKey]);
                }
                else
                {
                    if (_customHeader.Title.Value is LocalizationKey)
                        UpdateTitle(_localization.Resolve(Id.Owner, _customHeader.Title));
                    if (_customHeader.Tooltip.Value is LocalizationKey)
                        OnPropertyChanged(nameof(ResourceAddress));
                }
            }));
    }

    public ViewTabId Id { get; }
    public string InstanceKey { get; }
    internal object ViewModel => _lifecycleSlot.ViewModel;

    public override string Title => _title;
    public override string ResourceAddress =>
        _customHeader is { Tooltip.IsEmpty: false } h
            ? _localization.Resolve(Id.Owner, h.Tooltip)
            : _title;
    public override IconSource Icon => _icon;
    public override IconKey? IconKey => _iconKey;
    public override Control View => _currentControl;

    protected override void OnActiveStateChanged(bool isActive) =>
        _context.SetActive(isActive);

    internal void ApplyHeader(ViewTabHeader header)
    {
        if (!_ui.CheckAccess())
        {
            _ui.Post(() => ApplyHeader(header));
            return;
        }

        _customHeader = header;
        var nextIcon = IsEmptyIcon(header.Icon) ? _defaultIcon : header.Icon;
        UpdateIcon(nextIcon);
        UpdateTitle(_localization.Resolve(Id.Owner, header.Title));
        OnPropertyChanged(nameof(ResourceAddress));
    }

    internal void ResetHeader()
    {
        if (!_ui.CheckAccess())
        {
            _ui.Post(ResetHeader);
            return;
        }

        if (_customHeader is null)
            return;

        _customHeader = null;
        UpdateIcon(_defaultIcon);
        UpdateTitle(_localization[_titleKey]);
        OnPropertyChanged(nameof(ResourceAddress));
    }

    internal override EditorContextFlags DeriveContextFlags() => default;

    internal override Task<bool> CanCloseAsync() =>
        _lifecycleSlot.CanCloseAsync();

    internal override async Task CloseAsync()
    {
        _localeSubscription.Dispose();
        try
        {
            _context.ClosedCts.Cancel();
            await _lifecycleSlot.DisposeAsync();
        }
        finally
        {
            _context.Dispose();
        }
    }

    private void UpdateTitle(string nextTitle)
    {
        if (string.Equals(_title, nextTitle, StringComparison.Ordinal))
            return;

        _title = nextTitle;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(ResourceAddress));
    }

    private void UpdateIcon(IconSource nextIcon)
    {
        if (_icon.Equals(nextIcon))
            return;

        _icon = nextIcon;
        _iconKey = WorkbenchIcons.ResolveIconKey(nextIcon);
        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(IconKey));
    }

    private static bool IsEmptyIcon(IconSource icon) => icon.Value is null or NoIcon;
}
