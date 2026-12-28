using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Controls.Editor;
using Noqaro.Extensibility;
using Noqaro.Jewel.Icons;
using Noqaro.Text;
using Noqaro.Workbench.Features.TextEditor;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Collections;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Shell.Threading;
using R3;
using StreamJsonRpc;
using Zio;

namespace Noqaro.Workbench.Features.Diagnostics;

internal enum ServiceRunStatus
{
    None,
    Ok,
    Streaming,
    Canceled,
    Error
}

internal sealed partial class ServiceFilterChoiceViewModel : ObservableObject
{
    public ServiceFilterChoiceViewModel(string label, Action onSelect, bool isSelected)
    {
        Label = label;
        IsSelected = isSelected;
        SelectCommand = new RelayCommand(onSelect);
    }

    public string Label { get; }
    public IRelayCommand SelectCommand { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

internal sealed class ServiceDocParameterViewModel(BrokeredParameterDescriptor parameter)
{
    public string Name => parameter.Name;
    public string TypeDisplayName => parameter.TypeDisplayName;
    public bool IsRequired => parameter.IsRequired;
    public string DefaultSuffix => parameter.IsRequired
        ? string.Empty
        : $" = {parameter.DefaultValue?.ToJsonString() ?? "null"}";
    public string Description => parameter.Description ?? string.Empty;
    public bool HasDescription => !string.IsNullOrWhiteSpace(parameter.Description);
}

internal sealed class ServiceDocMemberViewModel(BrokeredContractIntrospector.BrokeredMemberDoc member)
{
    public string Name => member.Name;
    public string TypeDisplayName => member.TypeDisplayName;
    public string Description => member.Description ?? string.Empty;
    public bool HasDescription => !string.IsNullOrWhiteSpace(member.Description);
}

internal sealed partial class ServiceTreeNode : ObservableObject
{
    public ServiceTreeNode(
        string name,
        string trailingText,
        IconKey iconKey,
        BrokeredServiceDescriptor service,
        BrokeredMethodDescriptor? method = null,
        IEnumerable<ServiceTreeNode>? children = null,
        bool isExpanded = true,
        bool isOwnerGroup = false)
    {
        Name = name;
        TrailingText = trailingText;
        IconKey = iconKey;
        Service = service;
        Method = method;
        IsOwnerGroup = isOwnerGroup;
        IsExpanded = isExpanded;
        Children = children is null ? [] : new ObservableCollection<ServiceTreeNode>(children);
        IsGroup = method is null;
    }

    public string Name { get; }
    public string TrailingText { get; }
    public IconKey IconKey { get; }
    public BrokeredServiceDescriptor Service { get; }
    public BrokeredMethodDescriptor? Method { get; }
    public bool IsOwnerGroup { get; }
    public bool IsGroup { get; }
    public bool IsMethod => Method is not null;
    public bool HasTrailingText => TrailingText.Length > 0;
    public bool HasChildren => Children.Count > 0;
    public ObservableCollection<ServiceTreeNode> Children { get; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    public override string ToString() => Name;
}

internal sealed class ServiceMethodEntryViewModel(
    BrokeredServiceId serviceId,
    BrokeredMethodDescriptor method,
    string signature)
{
    public BrokeredServiceId ServiceId { get; } = serviceId;
    public BrokeredMethodDescriptor Method { get; } = method;
    public string Name => Method.Name;
    public string Signature { get; } = signature;
    public string Description => Method.Description ?? string.Empty;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Method.Description);
    public IconKey IconKey => Method.Kind == BrokeredMethodKind.Stream
        ? AllIconsKeys.Actions.Lightning
        : AllIconsKeys.Nodes.Method;
}

internal sealed partial class ServiceParameterFieldViewModel : ObservableObject
{
    private readonly Action _onEdited;
    private bool _suppressSync;

    public ServiceParameterFieldViewModel(BrokeredParameterDescriptor descriptor, Action onEdited)
    {
        Descriptor = descriptor;
        _onEdited = onEdited;
        IsBoolean = descriptor.TypeDisplayName == "bool";
        IsPlainString = descriptor.TypeDisplayName is "string" or "string?";
    }

    public BrokeredParameterDescriptor Descriptor { get; }
    public string Name => Descriptor.Name;
    public string TypeDisplayName => Descriptor.TypeDisplayName;
    public bool IsRequired => Descriptor.IsRequired;
    public bool IsBoolean { get; }
    public bool IsPlainString { get; }

    [ObservableProperty]
    public partial string TextValue { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool BoolValue { get; set; }

    partial void OnTextValueChanged(string value)
    {
        if (!_suppressSync && !IsBoolean)
            _onEdited();
    }

    partial void OnBoolValueChanged(bool value)
    {
        if (!_suppressSync && IsBoolean)
            _onEdited();
    }

    public void LoadFromJsonNode(JsonNode? node)
    {
        _suppressSync = true;
        try
        {
            if (IsBoolean)
            {
                BoolValue = node is JsonValue jv && jv.TryGetValue<bool>(out var b) && b;
                TextValue = BoolValue ? "true" : "false";
                return;
            }

            if (node is null)
            {
                TextValue = IsPlainString && Descriptor.TypeDisplayName == "string" ? string.Empty : "null";
                return;
            }

            if (IsPlainString && node is JsonValue strVal && strVal.TryGetValue<string>(out var s))
            {
                TextValue = s;
                return;
            }

            TextValue = node.ToJsonString();
        }
        finally
        {
            _suppressSync = false;
        }
    }

    public JsonNode? ToJsonNode()
    {
        if (IsBoolean)
            return JsonValue.Create(BoolValue);

        if (IsPlainString)
        {
            if (Descriptor.TypeDisplayName == "string?" &&
                string.Equals(TextValue.Trim(), "null", StringComparison.Ordinal))
            {
                return null;
            }

            return JsonValue.Create(TextValue);
        }

        var trimmed = TextValue.Trim();
        if (trimmed.Length == 0 || string.Equals(trimmed, "null", StringComparison.Ordinal))
            return null;

        try
        {
            return JsonNode.Parse(trimmed);
        }
        catch (JsonException)
        {
            return JsonValue.Create(TextValue);
        }
    }
}

internal sealed partial class ServicesViewModel : ViewModelBase, IViewTab, IDisposable
{
    private readonly WorkbenchServiceBroker _broker;
    private readonly IUiDispatcher _ui;
    private readonly ILocalization _localization;
    private readonly IClipboard? _clipboard;
    private readonly IPathPickerService? _pathPicker;
    private readonly FileSystemRegistry? _fileSystems;
    private readonly INotifications? _notifications;
    private readonly IDisposable _brokerSubscription;

    private bool _isInitializing;
    private bool _hasUserSelectedNode;
    private bool _selectedIsServiceNode;
    private int _disposed;

    public EditorSession RequestEditorSession { get; }
    public EditorSession ResponseEditorSession { get; }
    public EditorSession SpecEditorSession { get; }

    public EditorViewOptions RequestEditorOptions { get; } = EditorViewOptions.Default with
    {
        FontSize = 12.5,
        ShowIndentGuides = false
    };

    public EditorViewOptions ReadOnlyEditorOptions { get; } = EditorViewOptions.Default with
    {
        FontSize = 12.5,
        HighlightActiveLine = false,
        ShowIndentGuides = false
    };

    public ObservableCollection<FilterOption<string?>> SourceOptions { get; } = [];
    public ObservableCollection<ServiceFilterChoiceViewModel> KindFilterItems { get; } = [];
    public ObservableCollection<ServiceFilterChoiceViewModel> SourceFilterItems { get; } = [];
    public ObservableCollection<ServiceTreeNode> RootNodes { get; } = [];
    public ObservableCollection<ServiceMethodEntryViewModel> ServiceOverviewMethods { get; } = [];
    public ObservableCollection<ServiceParameterFieldViewModel> ParameterFields { get; } = [];
    public ObservableCollection<ServiceDocParameterViewModel> DocParameters { get; } = [];
    public ObservableCollection<ServiceDocMemberViewModel> DocReturnMembers { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveFilterCount))]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    [NotifyPropertyChangedFor(nameof(ActiveFilterCountText))]
    public partial FilterOption<string?> SelectedSource { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveFilterCount))]
    [NotifyPropertyChangedFor(nameof(HasActiveFilters))]
    [NotifyPropertyChangedFor(nameof(ActiveFilterCountText))]
    public partial BrokeredMethodKind? SelectedKind { get; set; }

    public int ActiveFilterCount =>
        (SelectedSource?.Value is not null ? 1 : 0) +
        (SelectedKind.HasValue ? 1 : 0);

    public bool HasActiveFilters => ActiveFilterCount > 0;
    public string ActiveFilterCountText => ActiveFilterCount.ToString(CultureInfo.InvariantCulture);
    public bool HasMultipleSources => SourceFilterItems.Count > 1;

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsGroupedByOwner { get; set; }

    [ObservableProperty]
    public partial bool IsDocumentationVisible { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPipeBadge))]
    public partial bool ForceRpcPipe { get; set; }

    public bool ShowPipeBadge => ForceRpcPipe;

    [ObservableProperty]
    public partial ServiceTreeNode? SelectedNode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoFilterMatches))]
    public partial bool HasServices { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoFilterMatches))]
    public partial bool HasVisibleNodes { get; private set; }

    public bool NoFilterMatches => HasServices && !HasVisibleNodes;

    [ObservableProperty]
    public partial bool HasSelection { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInvokeMode))]
    [NotifyPropertyChangedFor(nameof(IsOpenRpcMode))]
    [NotifyPropertyChangedFor(nameof(IsServiceOverviewView))]
    [NotifyPropertyChangedFor(nameof(IsMethodInvokeView))]
    [NotifyPropertyChangedFor(nameof(ShowInvokeButton))]
    [NotifyPropertyChangedFor(nameof(ShowStopButton))]
    [NotifyPropertyChangedFor(nameof(ShowExecutionActions))]
    public partial int ModeIndex { get; set; }

    public bool IsInvokeMode => ModeIndex == 0;
    public bool IsOpenRpcMode => ModeIndex == 2;

    [ObservableProperty]
    public partial bool IsFormInputMode { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveService))]
    [NotifyPropertyChangedFor(nameof(ActiveServiceIdText))]
    [NotifyPropertyChangedFor(nameof(ActiveServiceVersionText))]
    [NotifyPropertyChangedFor(nameof(ActiveServiceDescription))]
    [NotifyPropertyChangedFor(nameof(HasActiveServiceDescription))]
    [NotifyPropertyChangedFor(nameof(IsServiceOverviewView))]
    [NotifyPropertyChangedFor(nameof(ActiveHeaderTitle))]
    [NotifyPropertyChangedFor(nameof(ActiveHeaderIcon))]
    [NotifyPropertyChangedFor(nameof(DocSignatureText))]
    [NotifyPropertyChangedFor(nameof(DocSummaryText))]
    [NotifyPropertyChangedFor(nameof(HasDocSummary))]
    public partial BrokeredServiceDescriptor? ActiveService { get; private set; }

    public bool HasActiveService => ActiveService is not null;
    public string ActiveServiceIdText => ActiveService?.Id.Value ?? string.Empty;
    public string ActiveServiceVersionText => ActiveService is { } svc ? $"v{svc.Version}" : string.Empty;
    public string ActiveServiceDescription => ActiveService?.Description ?? string.Empty;
    public bool HasActiveServiceDescription => !string.IsNullOrWhiteSpace(ActiveService?.Description);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InvokeCommand))]
    [NotifyPropertyChangedFor(nameof(HasActiveMethod))]
    [NotifyPropertyChangedFor(nameof(HasActiveParameters))]
    [NotifyPropertyChangedFor(nameof(HasDocParameters))]
    [NotifyPropertyChangedFor(nameof(HasDocReturnMembers))]
    [NotifyPropertyChangedFor(nameof(IsActiveMethodCall))]
    [NotifyPropertyChangedFor(nameof(IsActiveMethodVoid))]
    [NotifyPropertyChangedFor(nameof(IsActiveMethodStream))]
    [NotifyPropertyChangedFor(nameof(IsServiceOverviewView))]
    [NotifyPropertyChangedFor(nameof(IsMethodInvokeView))]
    [NotifyPropertyChangedFor(nameof(ShowInvokeButton))]
    [NotifyPropertyChangedFor(nameof(ShowStopButton))]
    [NotifyPropertyChangedFor(nameof(ShowExecutionActions))]
    [NotifyPropertyChangedFor(nameof(ActiveHeaderTitle))]
    [NotifyPropertyChangedFor(nameof(ActiveHeaderIcon))]
    [NotifyPropertyChangedFor(nameof(ActiveShortArgs))]
    [NotifyPropertyChangedFor(nameof(OutputSectionTitle))]
    [NotifyPropertyChangedFor(nameof(InvokeActionLabel))]
    [NotifyPropertyChangedFor(nameof(InvokeActionIcon))]
    [NotifyPropertyChangedFor(nameof(InvokeActionToolTip))]
    [NotifyPropertyChangedFor(nameof(StopActionToolTip))]
    [NotifyPropertyChangedFor(nameof(DocSignatureText))]
    [NotifyPropertyChangedFor(nameof(DocSummaryText))]
    [NotifyPropertyChangedFor(nameof(HasDocSummary))]
    [NotifyPropertyChangedFor(nameof(DocReturnTypeText))]
    [NotifyPropertyChangedFor(nameof(ShowVoidSuccessHint))]
    public partial BrokeredMethodDescriptor? ActiveMethod { get; private set; }

    public bool HasActiveMethod => ActiveMethod is not null;
    public bool HasActiveParameters => ActiveMethod is { Parameters.Length: > 0 };
    public bool HasDocParameters => DocParameters.Count > 0;
    public bool HasDocReturnMembers => DocReturnMembers.Count > 0;
    public bool IsActiveMethodCall => ActiveMethod?.Kind == BrokeredMethodKind.Call;
    public bool IsActiveMethodVoid => ActiveMethod?.Kind == BrokeredMethodKind.Void;
    public bool IsActiveMethodStream => ActiveMethod?.Kind == BrokeredMethodKind.Stream;

    public bool IsServiceOverviewView => IsInvokeMode && HasActiveService && !HasActiveMethod;
    public bool IsMethodInvokeView => IsInvokeMode && HasActiveMethod;
    public bool ShowExecutionActions => IsInvokeMode && HasActiveMethod;
    public bool ShowInvokeButton => ShowExecutionActions && !IsRunning;
    public bool ShowStopButton => ShowExecutionActions && IsRunning;

    public IconKey ActiveHeaderIcon => HasActiveMethod
        ? (IsActiveMethodStream ? AllIconsKeys.Actions.Lightning : AllIconsKeys.Nodes.Method)
        : AllIconsKeys.Nodes.Services;

    public string ActiveHeaderTitle =>
        ActiveMethod?.Name ?? ActiveService?.Id.Value ?? string.Empty;

    public string ActiveShortArgs =>
        ActiveMethod is { } m
            ? $"({string.Join(", ", m.Parameters.Select(static p => p.Name))})"
            : string.Empty;

    public string DocSignatureText =>
        ActiveMethod is { } m
            ? $"{m.Name}{FormatCompactSignature(m)}"
            : SelectedMonikerText;

    public string DocSummaryText =>
        ActiveMethod is { } m
            ? (m.Description ?? string.Empty)
            : (ActiveService?.Description ?? string.Empty);

    public bool HasDocSummary => !string.IsNullOrWhiteSpace(DocSummaryText);

    public string DocReturnTypeText => ActiveMethod switch
    {
        null => string.Empty,
        { Kind: BrokeredMethodKind.Void } => "void",
        { Kind: BrokeredMethodKind.Stream } m => $"IAsyncEnumerable<{m.ReturnTypeDisplayName}>",
        { } m => m.ReturnTypeDisplayName
    };

    public string OutputSectionTitle => IsActiveMethodStream
        ? _localization[L10n.ServicesSectionStream]
        : _localization[L10n.ServicesSectionResponse];

    public string InvokeActionLabel => IsActiveMethodStream
        ? _localization[L10n.ServicesActionSubscribe]
        : _localization[L10n.ServicesActionInvoke];

    public IconKey InvokeActionIcon => IsActiveMethodStream
        ? AllIconsKeys.Actions.Lightning
        : AllIconsKeys.Run.RunIcon;

    public string InvokeActionToolTip => $"{InvokeActionLabel} (Ctrl+Enter)";
    public string StopActionToolTip => $"{_localization[L10n.ServicesActionStop]} (Ctrl+Enter)";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocSignatureText))]
    public partial string SelectedMonikerText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ActiveDescription { get; private set; } = string.Empty;

    public bool HasActiveDescription => !string.IsNullOrWhiteSpace(ActiveDescription);

    [ObservableProperty]
    public partial string ActiveMethodSignature { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInvokeButton))]
    [NotifyPropertyChangedFor(nameof(ShowStopButton))]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStatusOk))]
    [NotifyPropertyChangedFor(nameof(IsStatusStreaming))]
    [NotifyPropertyChangedFor(nameof(IsStatusCanceled))]
    [NotifyPropertyChangedFor(nameof(IsStatusError))]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    [NotifyPropertyChangedFor(nameof(ShowVoidSuccessHint))]
    public partial ServiceRunStatus RunStatus { get; private set; }

    public bool IsStatusOk => RunStatus == ServiceRunStatus.Ok;
    public bool IsStatusStreaming => RunStatus == ServiceRunStatus.Streaming;
    public bool IsStatusCanceled => RunStatus == ServiceRunStatus.Canceled;
    public bool IsStatusError => RunStatus == ServiceRunStatus.Error;

    public string StatusLabel => RunStatus switch
    {
        ServiceRunStatus.Ok => _localization[L10n.ServicesStatusOk],
        ServiceRunStatus.Streaming => _localization[L10n.ServicesStatusStreaming],
        ServiceRunStatus.Canceled => _localization[L10n.ServicesStatusCanceled],
        ServiceRunStatus.Error => _localization[L10n.ServicesStatusError],
        _ => string.Empty
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRunMetric))]
    public partial string RunMetricText { get; private set; } = string.Empty;

    public bool HasRunMetric => !string.IsNullOrEmpty(RunMetricText);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(ShowVoidSuccessHint))]
    public partial string ErrorMessage { get; private set; } = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool ShowVoidSuccessHint => IsStatusOk && IsActiveMethodVoid && !HasError;

    [ObservableProperty]
    public partial bool FollowTail { get; set; } = true;

    public ServicesViewModel(
        WorkbenchServiceBroker broker,
        IUiDispatcher ui,
        ILocalization localization,
        IClipboard? clipboard = null,
        IPathPickerService? pathPicker = null,
        FileSystemRegistry? fileSystems = null,
        INotifications? notifications = null)
        : base(localization, ui)
    {
        _broker = broker;
        _ui = ui;
        _localization = localization;
        _clipboard = clipboard;
        _pathPicker = pathPicker;
        _fileSystems = fileSystems;
        _notifications = notifications;

        RequestEditorSession = EditorSession.Create(new ReplicaId(1), Rope.Empty, LineEnding.Lf);
        ResponseEditorSession = EditorSession.Create(new ReplicaId(2), Rope.Empty, LineEnding.Lf);
        ResponseEditorSession.IsReadOnly = true;
        SpecEditorSession = EditorSession.Create(new ReplicaId(3), Rope.Empty, LineEnding.Lf);
        SpecEditorSession.IsReadOnly = true;

        _isInitializing = true;
        try
        {
            ForceRpcPipe = _broker.ForceRpcPipe;
            SelectedSource = new FilterOption<string?>(null, _localization[L10n.ServicesFilterAllSources]);
            RebuildKindFilterItems();
            RebuildSourceOptions(currentOwner: null);
        }
        finally
        {
            _isInitializing = false;
        }

        Refresh();
        _brokerSubscription = _broker.Changed.Subscribe(_ => _ui.Post(OnBrokerChanged));
    }

    protected override void OnLocaleChanged()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _isInitializing = true;
        try
        {
            RebuildKindFilterItems();
            RebuildSourceOptions(SelectedSource?.Value);
        }
        finally
        {
            _isInitializing = false;
        }

        OnPropertyChanged(nameof(OutputSectionTitle));
        OnPropertyChanged(nameof(InvokeActionLabel));
        OnPropertyChanged(nameof(InvokeActionToolTip));
        OnPropertyChanged(nameof(StopActionToolTip));
        OnPropertyChanged(nameof(StatusLabel));
        Refresh();
    }

    private void OnBrokerChanged()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        RebuildSourceOptions(SelectedSource?.Value);
        Refresh();
    }

    private void RebuildKindFilterItems()
    {
        KindFilterItems.Clear();
        KindFilterItems.Add(new ServiceFilterChoiceViewModel(
            _localization[L10n.ServicesFilterAllKinds],
            () => SelectKindFilter(null),
            SelectedKind is null));
        KindFilterItems.Add(new ServiceFilterChoiceViewModel(
            "Call",
            () => SelectKindFilter(BrokeredMethodKind.Call),
            SelectedKind == BrokeredMethodKind.Call));
        KindFilterItems.Add(new ServiceFilterChoiceViewModel(
            "Stream",
            () => SelectKindFilter(BrokeredMethodKind.Stream),
            SelectedKind == BrokeredMethodKind.Stream));
        KindFilterItems.Add(new ServiceFilterChoiceViewModel(
            "Void",
            () => SelectKindFilter(BrokeredMethodKind.Void),
            SelectedKind == BrokeredMethodKind.Void));
    }

    private void SyncKindFilterSelection()
    {
        if (KindFilterItems.Count != 4)
            return;

        KindFilterItems[0].IsSelected = SelectedKind is null;
        KindFilterItems[1].IsSelected = SelectedKind == BrokeredMethodKind.Call;
        KindFilterItems[2].IsSelected = SelectedKind == BrokeredMethodKind.Stream;
        KindFilterItems[3].IsSelected = SelectedKind == BrokeredMethodKind.Void;
    }

    private void RebuildSourceOptions(string? currentOwner)
    {
        var owners = _broker.GetServices()
            .Select(static s => s.Owner.Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static o => o, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        SourceOptions.Clear();
        SourceOptions.Add(new FilterOption<string?>(null, _localization[L10n.ServicesFilterAllSources]));
        foreach (var owner in owners)
            SourceOptions.Add(new FilterOption<string?>(owner, owner));

        SelectedSource = SourceOptions.FirstOrDefault(o => string.Equals(o.Value, currentOwner, StringComparison.Ordinal))
            ?? SourceOptions[0];

        SourceFilterItems.Clear();
        foreach (var opt in SourceOptions)
        {
            var captured = opt;
            SourceFilterItems.Add(new ServiceFilterChoiceViewModel(
                captured.Label,
                () => SelectSourceFilter(captured),
                string.Equals(SelectedSource.Value, captured.Value, StringComparison.Ordinal)));
        }

        OnPropertyChanged(nameof(HasMultipleSources));
    }

    private void SyncSourceFilterSelection()
    {
        for (var i = 0; i < SourceFilterItems.Count && i < SourceOptions.Count; i++)
        {
            SourceFilterItems[i].IsSelected = string.Equals(
                SelectedSource?.Value,
                SourceOptions[i].Value,
                StringComparison.Ordinal);
        }
    }

    partial void OnFilterTextChanged(string value)
    {
        if (!_isInitializing)
            Refresh();
    }

    partial void OnSelectedSourceChanged(FilterOption<string?> value)
    {
        SyncSourceFilterSelection();
        if (!_isInitializing)
            Refresh();
    }

    partial void OnSelectedKindChanged(BrokeredMethodKind? value)
    {
        SyncKindFilterSelection();
        if (!_isInitializing)
            Refresh();
    }

    partial void OnIsGroupedByOwnerChanged(bool value)
    {
        if (!_isInitializing)
            Refresh();
    }

    partial void OnForceRpcPipeChanged(bool value)
    {
        if (!_isInitializing)
            _broker.ForceRpcPipe = value;
    }

    partial void OnSelectedNodeChanged(ServiceTreeNode? value)
    {
        if (_isInitializing)
            return;

        if (value is not null)
        {
            _hasUserSelectedNode = true;
            _selectedIsServiceNode = value.Method is null;
        }

        ApplySelection(value);
    }

    partial void OnModeIndexChanged(int value) => RefreshSpecBuffer();

    partial void OnFollowTailChanged(bool value)
    {
        if (value)
            ScrollToEnd(ResponseEditorSession);
    }

    public void SelectKindFilter(BrokeredMethodKind? kind) => SelectedKind = kind;

    public void SelectSourceFilter(FilterOption<string?> option) => SelectedSource = option;

    [RelayCommand]
    private void ClearFilters()
    {
        _isInitializing = true;
        try
        {
            FilterText = string.Empty;
            SelectedKind = null;
            SyncKindFilterSelection();
            if (SourceOptions.Count > 0)
            {
                SelectedSource = SourceOptions[0];
                SyncSourceFilterSelection();
            }
        }
        finally
        {
            _isInitializing = false;
        }

        Refresh();
    }

    [RelayCommand]
    private void SelectOverviewMethod(ServiceMethodEntryViewModel? entry)
    {
        if (entry is null)
            return;

        if (FindMethodNode(RootNodes, entry.ServiceId, entry.Method.Name, expandAncestors: true) is { } target)
            SelectedNode = target;
    }

    [RelayCommand]
    private void SetFormInputMode()
    {
        if (IsFormInputMode)
            return;

        SyncFormFieldsFromJson();
        IsFormInputMode = true;
    }

    [RelayCommand]
    private void SetJsonInputMode() => IsFormInputMode = false;

    [RelayCommand]
    private void RefreshCatalog()
    {
        RebuildSourceOptions(SelectedSource?.Value);
        Refresh();
    }

    [RelayCommand]
    private void ExpandAll() => SetExpansionRecursive(RootNodes, expanded: true);

    [RelayCommand]
    private void CollapseAll() => SetExpansionRecursive(RootNodes, expanded: false);

    [RelayCommand]
    private void ResetParameters()
    {
        if (ActiveService is { } svc && ActiveMethod is { } method)
        {
            SetEditorText(RequestEditorSession, _broker.BuildDefaultParametersJson(svc.Id, method.Name));
            if (IsFormInputMode)
                SyncFormFieldsFromJson();
        }
    }

    [RelayCommand]
    private void ClearResponse()
    {
        ErrorMessage = string.Empty;
        if (!IsRunning)
        {
            RunStatus = ServiceRunStatus.None;
            RunMetricText = string.Empty;
        }
        SetEditorText(ResponseEditorSession, string.Empty);
    }

    [RelayCommand]
    private Task CopyMonikerAsync() =>
        _clipboard is not null && !string.IsNullOrEmpty(SelectedMonikerText)
            ? _clipboard.WriteTextAsync(SelectedMonikerText)
            : Task.CompletedTask;

    [RelayCommand]
    private Task CopyResponseAsync()
    {
        if (_clipboard is null)
            return Task.CompletedTask;

        var text = ResponseEditorSession.Document.Current.Text.ToString();
        return text.Length > 0 ? _clipboard.WriteTextAsync(text) : Task.CompletedTask;
    }

    [RelayCommand]
    private Task CopySpecAsync()
    {
        if (_clipboard is null)
            return Task.CompletedTask;

        var text = SpecEditorSession.Document.Current.Text.ToString();
        return text.Length > 0 ? _clipboard.WriteTextAsync(text) : Task.CompletedTask;
    }

    [RelayCommand]
    private async Task ExportOpenRpcAsync(CancellationToken ct)
    {
        if (ActiveService is not { } svc || _pathPicker is null || _fileSystems is null)
            return;

        var openRpc = _broker.ExportOpenRpcDocument(svc.Id);
        if (openRpc is null)
            return;

        var defaultFileName = $"{svc.Id.LocalName}.openrpc.json";
        var picked = await _pathPicker.PickAsync(new PathPickerRequest(
            _localization[L10n.ServicesExportOpenrpc],
            new SaveFile(ResourceUri.File(UPath.Root / defaultFileName)),
            ConfirmText: _localization[L10n.CommonSave]));

        if (picked is not { } destination || _fileSystems.TryGet(destination.Scheme) is not { } fs)
            return;

        try
        {
            var payload = Encoding.UTF8.GetBytes(openRpc.ToJsonString(BrokeredContractIntrospector.JsonOptions));
            await using var stream = await fs.OpenFileAsync(destination.Path, FileMode.Create, FileAccess.Write, FileShare.Read, ct).ConfigureAwait(false);
            await stream.WriteAsync(payload, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _notifications?.Post(_localization[L10n.ServicesExportOpenrpc], ex.Message, NotificationSeverity.Error);
        }
    }

    [RelayCommand]
    private void InvokeOrStopShortcut()
    {
        if (!ShowExecutionActions)
            return;

        if (InvokeCommand.IsRunning)
        {
            if (InvokeCancelCommand.CanExecute(null))
                InvokeCancelCommand.Execute(null);
        }
        else if (InvokeCommand.CanExecute(null))
        {
            InvokeCommand.Execute(null);
        }
    }

    [RelayCommand(CanExecute = nameof(HasActiveMethod), IncludeCancelCommand = true)]
    private async Task InvokeAsync(CancellationToken ct)
    {
        if (ActiveService is not { } service || ActiveMethod is not { } method)
            return;

        ErrorMessage = string.Empty;
        RunMetricText = string.Empty;

        object?[] boundArgs;
        try
        {
            var rawJson = RequestEditorSession.Document.Current.Text.ToString();
            boundArgs = BrokeredContractIntrospector.BindJsonArguments(method, rawJson);
        }
        catch (JsonException ex)
        {
            RunStatus = ServiceRunStatus.Error;
            ErrorMessage = ex.Message;
            return;
        }

        IsRunning = true;
        var sw = Stopwatch.StartNew();

        try
        {
            var rent = await _broker.RentJsonRpcAsync(service.Moniker, ct).ConfigureAwait(true);
            switch (rent.Value)
            {
                case ServiceUnavailable unavailable:
                    RunStatus = ServiceRunStatus.Error;
                    ErrorMessage = $"Service '{unavailable.Moniker}' is unavailable.";
                    return;

                case ServiceVersionIncompatible incompatible:
                    RunStatus = ServiceRunStatus.Error;
                    ErrorMessage = $"Version incompatible (requested {incompatible.Requested.Version}, offered {incompatible.Offered}).";
                    return;

                case ServiceRented<JsonRpc>(var lease):
                    await using (lease.ConfigureAwait(true))
                    {
                        if (method.Kind == BrokeredMethodKind.Void)
                        {
                            await lease.Client.InvokeWithCancellationAsync(method.Name, boundArgs, ct).ConfigureAwait(true);
                            sw.Stop();
                            RunStatus = ServiceRunStatus.Ok;
                            RunMetricText = FormatElapsed(sw.Elapsed);
                            SetEditorText(ResponseEditorSession, string.Empty);
                        }
                        else if (method.Kind == BrokeredMethodKind.Call)
                        {
                            var result = await lease.Client.InvokeWithCancellationAsync<JsonElement>(method.Name, boundArgs, ct).ConfigureAwait(true);
                            sw.Stop();
                            RunStatus = ServiceRunStatus.Ok;
                            RunMetricText = FormatElapsed(sw.Elapsed);
                            SetEditorText(ResponseEditorSession, JsonSerializer.Serialize(result, BrokeredContractIntrospector.JsonOptions));
                        }
                        else
                        {
                            RunStatus = ServiceRunStatus.Streaming;
                            RunMetricText = _localization.Format(L10n.ServicesStreamItems, ("count", 0));
                            SetEditorText(ResponseEditorSession, string.Empty);

                            var stream = await lease.Client.InvokeWithCancellationAsync<IAsyncEnumerable<JsonElement>>(
                                method.Name,
                                boundArgs,
                                ct).ConfigureAwait(true);

                            var sb = new StringBuilder();
                            var itemCount = 0;
                            await foreach (var item in stream.WithCancellation(ct).ConfigureAwait(true))
                            {
                                itemCount++;
                                if (sb.Length > 0)
                                    sb.Append('\n');
                                var timestamp = DateTimeOffset.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
                                sb.Append(timestamp)
                                  .Append("  ")
                                  .Append(JsonSerializer.Serialize(item));

                                SetEditorText(ResponseEditorSession, sb.ToString());
                                RunMetricText = _localization.Format(L10n.ServicesStreamItems, ("count", itemCount));
                                if (FollowTail)
                                    ScrollToEnd(ResponseEditorSession);
                            }

                            RunStatus = ServiceRunStatus.Ok;
                        }
                    }
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            RunStatus = ServiceRunStatus.Canceled;
        }
        catch (Exception ex)
        {
            sw.Stop();
            RunStatus = ServiceRunStatus.Error;
            RunMetricText = FormatElapsed(sw.Elapsed);
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsRunning = false;
        }
    }

    private void Refresh()
    {
        var allServices = _broker.GetServices();
        HasServices = allServices.Count > 0;

        var query = FilterText.Trim();
        var sourceOwner = SelectedSource?.Value;
        var kindFilter = SelectedKind;
        var prevServiceId = ActiveService?.Id;
        var prevMethodName = ActiveMethod?.Name;
        var preserveServiceNode = _hasUserSelectedNode && _selectedIsServiceNode;

        var serviceNodesByOwner = new List<(ExtensionId Owner, ServiceTreeNode Node)>();

        foreach (var svc in allServices)
        {
            if (!string.IsNullOrEmpty(sourceOwner) &&
                !string.Equals(svc.Owner.Value, sourceOwner, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var serviceMatchesQuery = string.IsNullOrEmpty(query) ||
                                      svc.Id.Value.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                      (svc.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);

            var matchingMethods = svc.Methods
                .Where(m =>
                    (!kindFilter.HasValue || m.Kind == kindFilter.Value) &&
                    (serviceMatchesQuery ||
                     m.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                     m.ReturnTypeDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .ToArray();

            if (matchingMethods.Length == 0 && (!serviceMatchesQuery || kindFilter.HasValue))
                continue;

            var methodNodes = matchingMethods.Select(m =>
            {
                var icon = m.Kind == BrokeredMethodKind.Stream
                    ? AllIconsKeys.Actions.Lightning
                    : AllIconsKeys.Nodes.Method;

                return new ServiceTreeNode(
                    name: m.Name,
                    trailingText: string.Empty,
                    iconKey: icon,
                    service: svc,
                    method: m,
                    isExpanded: false);
            });

            var svcNode = new ServiceTreeNode(
                name: IsGroupedByOwner ? svc.Id.LocalName : svc.Id.Value,
                trailingText: svc.Version.ToString(),
                iconKey: AllIconsKeys.Nodes.Services,
                service: svc,
                children: methodNodes,
                isExpanded: true);

            serviceNodesByOwner.Add((svc.Owner, svcNode));
        }

        ServiceTreeNode? nextSelection = null;
        _isInitializing = true;
        try
        {
            RootNodes.Clear();
            if (IsGroupedByOwner)
            {
                foreach (var group in serviceNodesByOwner
                             .GroupBy(static item => item.Owner)
                             .OrderBy(static g => g.Key.Value, StringComparer.OrdinalIgnoreCase))
                {
                    var children = group.Select(static item => item.Node).ToArray();
                    RootNodes.Add(new ServiceTreeNode(
                        name: group.Key.Value,
                        trailingText: string.Empty,
                        iconKey: AllIconsKeys.Nodes.Plugin,
                        service: children[0].Service,
                        children: children,
                        isExpanded: true,
                        isOwnerGroup: true));
                }
            }
            else
            {
                foreach (var (_, node) in serviceNodesByOwner)
                    RootNodes.Add(node);
            }

            HasVisibleNodes = RootNodes.Count > 0;

            if (preserveServiceNode && prevServiceId is { } svcId)
                nextSelection = FindServiceNode(RootNodes, svcId);

            nextSelection ??= FindMethodNode(RootNodes, prevServiceId, prevMethodName, expandAncestors: false)
                              ?? FindFirstMethodNode(RootNodes)
                              ?? RootNodes.FirstOrDefault();

            SelectedNode = nextSelection;
        }
        finally
        {
            _isInitializing = false;
        }

        ApplySelection(nextSelection);
    }

    private void ApplySelection(ServiceTreeNode? node)
    {
        CancelRunningInvocation();

        if (node is null)
        {
            HasSelection = false;
            ActiveService = null;
            ActiveMethod = null;
            SelectedMonikerText = string.Empty;
            ActiveDescription = string.Empty;
            OnPropertyChanged(nameof(HasActiveDescription));
            ActiveMethodSignature = string.Empty;
            ErrorMessage = string.Empty;
            RunStatus = ServiceRunStatus.None;
            RunMetricText = string.Empty;
            ServiceOverviewMethods.Clear();
            ParameterFields.Clear();
            DocParameters.Clear();
            DocReturnMembers.Clear();
            OnPropertyChanged(nameof(HasDocParameters));
            OnPropertyChanged(nameof(HasDocReturnMembers));
            SetEditorText(RequestEditorSession, string.Empty);
            SetEditorText(ResponseEditorSession, string.Empty);
            SetEditorText(SpecEditorSession, string.Empty);
            return;
        }

        HasSelection = true;
        var svc = node.Service;
        var method = node.Method;

        var serviceChanged = ActiveService?.Id != svc.Id;
        var methodChanged = serviceChanged || !string.Equals(ActiveMethod?.Name, method?.Name, StringComparison.Ordinal);

        ActiveService = svc;
        ActiveMethod = method;
        SelectedMonikerText = svc.Moniker.ToString();
        ActiveDescription = method?.Description ?? svc.Description ?? string.Empty;
        OnPropertyChanged(nameof(HasActiveDescription));
        ActiveMethodSignature = method is not null ? FormatCompactSignature(method) : string.Empty;

        if (serviceChanged || ServiceOverviewMethods.Count != svc.Methods.Length)
        {
            ServiceOverviewMethods.Clear();
            foreach (var m in svc.Methods)
                ServiceOverviewMethods.Add(new ServiceMethodEntryViewModel(svc.Id, m, FormatCompactSignature(m)));
        }

        if (methodChanged)
        {
            ErrorMessage = string.Empty;
            RunStatus = ServiceRunStatus.None;
            RunMetricText = string.Empty;

            var defaultJson = method is not null ? _broker.BuildDefaultParametersJson(svc.Id, method.Name) : "{}";
            SetEditorText(RequestEditorSession, defaultJson);
            SetEditorText(ResponseEditorSession, string.Empty);
            RebuildParameterFields(method);
            RebuildDocumentationModel(svc, method);
        }

        RefreshSpecBuffer();
    }

    private void RebuildDocumentationModel(BrokeredServiceDescriptor svc, BrokeredMethodDescriptor? method)
    {
        DocParameters.Clear();
        DocReturnMembers.Clear();

        if (method is not null)
        {
            foreach (var p in method.Parameters)
                DocParameters.Add(new ServiceDocParameterViewModel(p));

            foreach (var member in _broker.InspectReturnMembers(svc.Id, method.Name))
                DocReturnMembers.Add(new ServiceDocMemberViewModel(member));
        }

        OnPropertyChanged(nameof(HasDocParameters));
        OnPropertyChanged(nameof(HasDocReturnMembers));
    }

    private void RebuildParameterFields(BrokeredMethodDescriptor? method)
    {
        ParameterFields.Clear();
        if (method is null || method.Parameters.Length == 0)
            return;

        foreach (var param in method.Parameters)
            ParameterFields.Add(new ServiceParameterFieldViewModel(param, WriteFormFieldsToJson));

        SyncFormFieldsFromJson();
    }

    private void SyncFormFieldsFromJson()
    {
        if (ParameterFields.Count == 0)
            return;

        JsonObject? rootObj = null;
        try
        {
            var raw = RequestEditorSession.Document.Current.Text.ToString();
            if (!string.IsNullOrWhiteSpace(raw))
                rootObj = JsonNode.Parse(raw) as JsonObject;
        }
        catch (JsonException)
        {
        }

        foreach (var field in ParameterFields)
        {
            JsonNode? matched = null;
            if (rootObj is not null)
            {
                if (!rootObj.TryGetPropertyValue(field.Name, out matched))
                {
                    foreach (var (k, v) in rootObj)
                    {
                        if (string.Equals(k, field.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            matched = v;
                            break;
                        }
                    }
                }
            }
            else
            {
                matched = field.Descriptor.DefaultValue;
            }

            field.LoadFromJsonNode(matched);
        }
    }

    private void WriteFormFieldsToJson()
    {
        if (ParameterFields.Count == 0)
            return;

        var obj = new JsonObject();
        foreach (var field in ParameterFields)
            obj[field.Name] = field.ToJsonNode();

        SetEditorText(RequestEditorSession, obj.ToJsonString(BrokeredContractIntrospector.JsonOptions));
    }

    private void RefreshSpecBuffer()
    {
        if (ActiveService is not { } svc)
        {
            SetEditorText(SpecEditorSession, string.Empty);
            return;
        }

        if (ModeIndex == 1)
        {
            SetEditorText(SpecEditorSession, _broker.GenerateCSharpContractSource(svc.Id) ?? string.Empty);
        }
        else if (ModeIndex == 2)
        {
            var doc = _broker.ExportOpenRpcDocument(svc.Id);
            SetEditorText(SpecEditorSession, doc?.ToJsonString(BrokeredContractIntrospector.JsonOptions) ?? string.Empty);
        }
    }

    internal static string FormatCompactSignature(BrokeredMethodDescriptor method)
    {
        var args = string.Join(", ", method.Parameters.Select(static p =>
            p.IsRequired
                ? $"{p.TypeDisplayName} {p.Name}"
                : $"{p.TypeDisplayName} {p.Name} = {p.DefaultValue?.ToJsonString() ?? "null"}"));

        var ret = method.Kind switch
        {
            BrokeredMethodKind.Void => "void",
            BrokeredMethodKind.Stream => $"IAsyncEnumerable<{method.ReturnTypeDisplayName}>",
            _ => method.ReturnTypeDisplayName
        };

        return $"({args}) → {ret}";
    }

    private static string FormatElapsed(TimeSpan elapsed) =>
        elapsed.TotalSeconds >= 1
            ? $"{elapsed.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture)} s"
            : $"{elapsed.TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture)} ms";

    private static void SetEditorText(EditorSession session, string text)
    {
        var targetRope = Rope.FromChars(text);
        session.Document.Edit(snap => ChangeSet.Minimal(snap.Text, targetRope));
    }

    private static void ScrollToEnd(EditorSession session)
    {
        var primary = session.State.CurrentValue.Selections.Primary;
        if (primary.Anchor != primary.Head)
            return;

        var text = session.Document.Current.Text;
        var lastLineStart = text.ToByteOffset(new TextPosition(Math.Max(0, text.LineCount - 1), 0));
        session.Execute(new SetSelections(SelectionSet.Single(new SelectionRange(lastLineStart, lastLineStart))));
    }

    private static void SetExpansionRecursive(IEnumerable<ServiceTreeNode> nodes, bool expanded)
    {
        foreach (var node in nodes)
        {
            if (node.IsGroup)
            {
                node.IsExpanded = expanded;
                SetExpansionRecursive(node.Children, expanded);
            }
        }
    }

    private static ServiceTreeNode? FindServiceNode(
        IEnumerable<ServiceTreeNode> nodes,
        BrokeredServiceId serviceId)
    {
        foreach (var node in nodes)
        {
            if (!node.IsOwnerGroup && node.Method is null && node.Service.Id == serviceId)
                return node;

            if (FindServiceNode(node.Children, serviceId) is { } childMatch)
                return childMatch;
        }

        return null;
    }

    private static ServiceTreeNode? FindMethodNode(
        IEnumerable<ServiceTreeNode> nodes,
        BrokeredServiceId? serviceId,
        string? methodName,
        bool expandAncestors)
    {
        if (serviceId is not { } id)
            return null;

        foreach (var node in nodes)
        {
            if (node.IsOwnerGroup)
            {
                if (FindMethodNode(node.Children, serviceId, methodName, expandAncestors) is { } groupedMatch)
                {
                    if (expandAncestors)
                        node.IsExpanded = true;
                    return groupedMatch;
                }
                continue;
            }

            if (node.Service.Id != id)
                continue;

            if (methodName is not null)
            {
                foreach (var child in node.Children)
                {
                    if (string.Equals(child.Method?.Name, methodName, StringComparison.Ordinal))
                    {
                        if (expandAncestors)
                            node.IsExpanded = true;
                        return child;
                    }
                }
            }

            return node.Children.FirstOrDefault() ?? node;
        }

        return null;
    }

    private static ServiceTreeNode? FindFirstMethodNode(IEnumerable<ServiceTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.IsMethod)
                return node;

            if (FindFirstMethodNode(node.Children) is { } firstMethod)
                return firstMethod;
        }

        return null;
    }

    private void CancelRunningInvocation()
    {
        if (InvokeCommand.IsRunning && InvokeCancelCommand.CanExecute(null))
            InvokeCancelCommand.Execute(null);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        CancelRunningInvocation();
        _brokerSubscription.Dispose();
        RequestEditorSession.Dispose();
        ResponseEditorSession.Dispose();
        SpecEditorSession.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
