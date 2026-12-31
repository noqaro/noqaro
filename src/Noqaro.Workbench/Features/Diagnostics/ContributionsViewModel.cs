using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Collections;

namespace Noqaro.Workbench.Features.Diagnostics;

internal enum ContributionsGroupMode
{
    ByOrigin,
    ByKind
}

internal sealed partial class ContributionTreeNode : ObservableObject
{
    public ContributionTreeNode(
        string name,
        string identifier,
        string detailSummary,
        string sourceLabel,
        Jewel.Icons.IconKey? iconKey,
        ContributionDiagnosticEntry? entry = null,
        IEnumerable<ContributionTreeNode>? children = null,
        bool isExpanded = true)
    {
        Name = name;
        Identifier = identifier;
        DetailSummary = detailSummary;
        SourceLabel = sourceLabel;
        IconKey = iconKey;
        Entry = entry;
        IsExpanded = isExpanded;
        Children = children is null ? [] : new ObservableCollection<ContributionTreeNode>(children);
        IsGroup = entry is null;
        CountText = IsGroup ? CountLeafDescendents(this).ToString() : string.Empty;
    }

    public string Name { get; }
    public string Identifier { get; }
    public string DetailSummary { get; }
    public string SourceLabel { get; }
    public Jewel.Icons.IconKey? IconKey { get; }
    public ContributionDiagnosticEntry? Entry { get; }
    public bool IsGroup { get; }
    public string CountText { get; }
    public ObservableCollection<ContributionTreeNode> Children { get; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    private static int CountLeafDescendents(ContributionTreeNode node)
    {
        if (!node.IsGroup)
            return 1;

        var total = 0;
        foreach (var child in node.Children)
            total += CountLeafDescendents(child);
        return total;
    }
}

internal sealed partial class ContributionsViewModel : ViewModelBase, IViewTab, IDisposable
{
    private readonly ContributionRegistry _contributions;
    private readonly IUiDispatcher _ui;
    private readonly ILocalization _localization;
    private readonly ProductIdentity _product;
    private readonly IDisposable _catalogSubscription;

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial FilterOption<ContributionKind?> SelectedKind { get; set; }

    [ObservableProperty]
    public partial FilterOption<string?> SelectedSource { get; set; }

    [ObservableProperty]
    public partial ContributionsGroupMode GroupMode { get; set; } = ContributionsGroupMode.ByOrigin;

    [ObservableProperty]
    public partial ContributionTreeNode? SelectedNode { get; set; }

    [ObservableProperty]
    public partial ContributionDiagnosticEntry? SelectedEntry { get; private set; }

    [ObservableProperty]
    public partial bool HasSelection { get; private set; }

    [ObservableProperty]
    public partial string InspectorTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInspectorSubtitle))]
    public partial string InspectorSubtitle { get; private set; } = string.Empty;

    public bool HasInspectorSubtitle => !string.IsNullOrEmpty(InspectorSubtitle);

    public ObservableCollection<string> InspectorSummaryBadges { get; } = [];

    [ObservableProperty]
    public partial string InspectorKind { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string InspectorOrigin { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? SelectedIdentifier { get; private set; }

    public ContributionsViewModel(
        ContributionRegistry contributions,
        IUiDispatcher ui,
        ILocalization localization,
        ProductIdentity product)
        : base(localization, ui)
    {
        _contributions = contributions;
        _ui = ui;
        _localization = localization;
        _product = product;
        _isInitializing = true;
        try
        {
            KindOptions = BuildKindOptions();
            SelectedKind = KindOptions[0];
            RebuildSourceOptions(currentValue: null);
        }
        finally
        {
            _isInitializing = false;
        }
        Refresh();
        _catalogSubscription = _contributions.Subscribe(_ => _ui.Post(OnCatalogChanged), emitCurrent: false);
    }

    [ObservableProperty]
    public partial IReadOnlyList<FilterOption<ContributionKind?>> KindOptions { get; private set; }
    public ObservableCollection<FilterOption<string?>> SourceOptions { get; } = [];
    public ObservableCollection<ContributionTreeNode> RootNodes { get; } = [];
    public ObservableCollection<ContributionDetailProperty> InspectorProperties { get; } = [];

    private IReadOnlyList<FilterOption<ContributionKind?>> BuildKindOptions() =>
    [
        new FilterOption<ContributionKind?>(null, _localization[L10n.ContributionsFilterAllKinds]),
        .. Enum.GetValues<ContributionKind>().Select(k => new FilterOption<ContributionKind?>(k, LocalizeKind(k)))
    ];

    private string LocalizeKind(ContributionKind kind) => kind switch
    {
        ContributionKind.Command => _localization[L10n.ContributionsKindCommand],
        ContributionKind.ToolWindow => _localization[L10n.ContributionsKindToolWindow],
        ContributionKind.Document => _localization[L10n.ContributionsKindDocument],
        ContributionKind.Editor => _localization[L10n.ContributionsKindEditor],
        ContributionKind.DocumentAssociation => _localization[L10n.ContributionsKindAssociation],
        ContributionKind.FileSystem => _localization[L10n.ContributionsKindFileSystem],
        ContributionKind.SettingsPage => _localization[L10n.ContributionsKindSettingsPage],
        ContributionKind.Setting => _localization[L10n.ContributionsKindSetting],
        ContributionKind.UriHandler => _localization[L10n.ContributionsKindUriHandler],
        ContributionKind.AccountProvider => _localization[L10n.ContributionsKindAccountProvider],
        ContributionKind.ViewTab => _localization[L10n.ContributionsKindViewTab],
        ContributionKind.ContextualToolWindow => _localization[L10n.ContributionsKindContextualTools],
        ContributionKind.BrokeredService => _localization[L10n.ContributionsKindBrokeredService],
        _ => ContributionDiagnostics.GetKindLabel(kind)
    };

    private void RebuildSourceOptions(string? currentValue)
    {
        SourceOptions.Clear();
        SourceOptions.Add(new FilterOption<string?>(null, _localization[L10n.ContributionsFilterAllSources]));
        foreach (var s in _contributions.Current.DiagnosticSources)
            SourceOptions.Add(new FilterOption<string?>(s, FormatSource(s)));

        SelectedSource = SourceOptions.FirstOrDefault(o => string.Equals(o.Value, currentValue, StringComparison.Ordinal))
            ?? SourceOptions[0];
    }

    private void OnCatalogChanged()
    {
        RebuildSourceOptions(SelectedSource.Value);
        Refresh();
    }

    protected override void OnLocaleChanged()
    {
        var currentKind = SelectedKind.Value;
        KindOptions = BuildKindOptions();
        SelectedKind = KindOptions.FirstOrDefault(o => o.Value == currentKind) ?? KindOptions[0];
        RebuildSourceOptions(SelectedSource.Value);
        Refresh();
    }

    public void Dispose()
    {
        _catalogSubscription.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public bool IsGroupedByOrigin => GroupMode == ContributionsGroupMode.ByOrigin;
    public bool IsGroupedByKind => GroupMode == ContributionsGroupMode.ByKind;

    private bool _isInitializing;

    partial void OnFilterTextChanged(string value) { if (!_isInitializing) Refresh(); }
    partial void OnSelectedKindChanged(FilterOption<ContributionKind?> value) { if (!_isInitializing) Refresh(); }
    partial void OnSelectedSourceChanged(FilterOption<string?> value) { if (!_isInitializing) Refresh(); }

    partial void OnGroupModeChanged(ContributionsGroupMode value)
    {
        OnPropertyChanged(nameof(IsGroupedByOrigin));
        OnPropertyChanged(nameof(IsGroupedByKind));
        Refresh();
    }

    partial void OnSelectedNodeChanged(ContributionTreeNode? value) => UpdateInspector(value);

    [RelayCommand]
    private void SetGroupByOrigin() => GroupMode = ContributionsGroupMode.ByOrigin;

    [RelayCommand]
    private void SetGroupByKind() => GroupMode = ContributionsGroupMode.ByKind;

    [RelayCommand]
    private void ExpandAll() => SetExpansionRecursive(RootNodes, true);

    [RelayCommand]
    private void CollapseAll() => SetExpansionRecursive(RootNodes, false);

    private void Refresh()
    {
        var query = FilterText.Trim();
        var kind = SelectedKind.Value;
        var source = SelectedSource.Value;

        var filtered = _contributions.Current.Diagnostics
            .Where(entry =>
            {
                if (kind.HasValue && entry.Kind != kind.Value)
                    return false;

                if (!string.IsNullOrEmpty(source) &&
                    !string.Equals(entry.SourceLabel, source, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (!string.IsNullOrEmpty(query) &&
                    !entry.Id.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !Localize(entry.DisplayName).Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !entry.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !FormatSummary(entry).Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !entry.Summary.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                return true;
            })
            .ToArray();

        var previousId = SelectedEntry?.Id;

        RootNodes.Clear();
        if (GroupMode == ContributionsGroupMode.ByOrigin)
        {
            var sourceGroups = filtered
                .GroupBy(e => e.SourceLabel, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => string.Equals(g.Key, ContributionDiagnosticEntry.HostSourceKey, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

            foreach (var sourceGroup in sourceGroups)
            {
                var localizedSource = FormatSource(sourceGroup.Key);
                var kindNodes = sourceGroup
                    .GroupBy(e => e.Kind)
                    .OrderBy(g => (int)g.Key)
                    .Select(kindGroup => new ContributionTreeNode(
                        name: LocalizeKind(kindGroup.Key),
                        identifier: string.Empty,
                        detailSummary: _localization[L10n.ContributionsLabelKind],
                        sourceLabel: localizedSource,
                        iconKey: GetKindIconKey(kindGroup.Key),
                        children: kindGroup
                            .OrderBy(e => Localize(e.DisplayName), StringComparer.OrdinalIgnoreCase)
                            .Select(CreateLeafNode),
                        isExpanded: true));

                var firstVersion = sourceGroup.First().AssemblyVersion;
                RootNodes.Add(new ContributionTreeNode(
                    name: localizedSource,
                    identifier: sourceGroup.First().IsHost ? _localization[L10n.ContributionsHostOrigin] : $"v{firstVersion}",
                    detailSummary: _localization[L10n.ContributionsLabelOrigin],
                    sourceLabel: localizedSource,
                    iconKey: Jewel.Icons.AllIconsKeys.Nodes.Plugin,
                    children: kindNodes,
                    isExpanded: true));
            }
        }
        else
        {
            var kindGroups = filtered
                .GroupBy(e => e.Kind)
                .OrderBy(g => (int)g.Key);

            foreach (var kindGroup in kindGroups)
            {
                RootNodes.Add(new ContributionTreeNode(
                    name: LocalizeKind(kindGroup.Key),
                    identifier: string.Empty,
                    detailSummary: _localization[L10n.ContributionsLabelKind],
                    sourceLabel: _localization[L10n.ContributionsAllLabel],
                    iconKey: GetKindIconKey(kindGroup.Key),
                    children: kindGroup
                        .OrderBy(e => Localize(e.DisplayName), StringComparer.OrdinalIgnoreCase)
                        .Select(CreateLeafNode),
                    isExpanded: true));
            }
        }

        var nextSelection = (previousId is not null ? FindLeafById(RootNodes, previousId) : null)
                            ?? FindFirstLeaf(RootNodes)
                            ?? RootNodes.FirstOrDefault();
        SelectedNode = nextSelection;
        UpdateInspector(nextSelection);
    }

    private void UpdateInspector(ContributionTreeNode? node)
    {
        InspectorProperties.Clear();
        InspectorSummaryBadges.Clear();
        if (node is null)
        {
            HasSelection = false;
            SelectedEntry = null;
            SelectedIdentifier = null;
            InspectorTitle = _localization[L10n.ContributionsNoSelectionTitle];
            InspectorSubtitle = _localization[L10n.ContributionsNoSelectionSubtitle];
            InspectorKind = string.Empty;
            InspectorOrigin = string.Empty;
            return;
        }

        HasSelection = true;
        if (node.Entry is { } entry)
        {
            SelectedEntry = entry;
            SelectedIdentifier = entry.Id;
            InspectorTitle = LocalizeEntryDisplayName(entry);
            InspectorSubtitle = string.Empty;
            foreach (var segment in entry.SummarySegments)
            {
                var localized = Localize(segment);
                if (!string.IsNullOrWhiteSpace(localized))
                    InspectorSummaryBadges.Add(localized);
            }
            InspectorKind = LocalizeKind(entry.Kind);
            InspectorOrigin = FormatSource(entry.SourceLabel);
            foreach (var prop in entry.Properties)
            {
                var propValue = prop.ValueLocalizationKey is { IsInitialized: true } propKey
                    ? _localization[propKey]
                    : (IsLocalizableProperty(prop.Key) ? Localize(prop.Value) : prop.Value);
                InspectorProperties.Add(new ContributionDetailProperty(prop.Key, propValue));
            }
        }
        else
        {
            SelectedEntry = null;
            SelectedIdentifier = null;
            InspectorTitle = node.Name;
            var groupCount = int.TryParse(node.CountText, out var parsedCount) ? parsedCount : 0;
            InspectorSubtitle = _localization.Format(L10n.ContributionsGroupSubtitle, ("count", groupCount));
            InspectorKind = node.DetailSummary;
            InspectorOrigin = node.SourceLabel;
            InspectorProperties.Add(new ContributionDetailProperty(_localization[L10n.ContributionsPropContributions], node.CountText));
            InspectorProperties.Add(new ContributionDetailProperty(_localization[L10n.ContributionsPropScope], node.Identifier is { Length: > 0 } id ? id : node.SourceLabel));
        }
    }

    private ContributionTreeNode CreateLeafNode(ContributionDiagnosticEntry entry) =>
        new(
            name: LocalizeEntryDisplayName(entry),
            identifier: entry.Id,
            detailSummary: FormatSummary(entry),
            sourceLabel: FormatSource(entry.SourceLabel),
            iconKey: GetKindIconKey(entry.Kind),
            entry: entry,
            isExpanded: false);

    private string LocalizeEntryDisplayName(ContributionDiagnosticEntry entry) =>
        entry.DisplayNameKey is { IsInitialized: true } key
            ? _localization[key]
            : Localize(entry.DisplayName);

    private string FormatSummary(ContributionDiagnosticEntry entry) =>
        string.Join(", ", entry.SummarySegments.Select(Localize).Where(static segment => !string.IsNullOrWhiteSpace(segment)));

    private string FormatSource(string source) =>
        string.Equals(source, ContributionDiagnosticEntry.HostSourceKey, StringComparison.OrdinalIgnoreCase)
            ? _product.DisplayName
            : Localize(source);

    private string Localize(string text)
    {
        if (ScopedLocalizationKey.TryParse(text, out var scopedKey) &&
            _localization.TryFormat(scopedKey, [], out var scopedLocalized))
        {
            return scopedLocalized;
        }

        if (LocalizationKey.TryCreate(text, out var localKey) &&
            _localization.TryFormat(localKey, [], out var localLocalized))
        {
            return localLocalized;
        }

        return text;
    }

    private static bool IsLocalizableProperty(string propertyName) =>
        propertyName is "Display Name" or "Document" or "Title" or "Description" or "Editor Name";

    private static void SetExpansionRecursive(IEnumerable<ContributionTreeNode> nodes, bool expanded)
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

    private static ContributionTreeNode? FindLeafById(IEnumerable<ContributionTreeNode> nodes, string id)
    {
        foreach (var node in nodes)
        {
            if (node.Entry is { } e && string.Equals(e.Id, id, StringComparison.Ordinal))
                return node;

            if (FindLeafById(node.Children, id) is { } match)
                return match;
        }

        return null;
    }

    private static ContributionTreeNode? FindFirstLeaf(IEnumerable<ContributionTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Entry is not null)
                return node;

            if (FindFirstLeaf(node.Children) is { } leaf)
                return leaf;
        }

        return null;
    }

    private static Jewel.Icons.IconKey GetKindIconKey(ContributionKind kind) => kind switch
    {
        ContributionKind.Command => Jewel.Icons.AllIconsKeys.General.RunAnything,
        ContributionKind.ToolWindow => Jewel.Icons.AllIconsKeys.General.Layout,
        ContributionKind.ContextualToolWindow => Jewel.Icons.AllIconsKeys.General.Layout,
        ContributionKind.Document => Jewel.Icons.AllIconsKeys.FileTypes.AnyType,
        ContributionKind.Editor => Jewel.Icons.AllIconsKeys.General.Edit,
        ContributionKind.DocumentAssociation => Jewel.Icons.AllIconsKeys.General.ShowAsTree,
        ContributionKind.FileSystem => Jewel.Icons.AllIconsKeys.Nodes.Folder,
        ContributionKind.SettingsPage => Jewel.Icons.AllIconsKeys.General.Settings,
        ContributionKind.Setting => Jewel.Icons.AllIconsKeys.General.Settings,
        ContributionKind.UriHandler => Jewel.Icons.AllIconsKeys.Ide.ExternalLink,
        ContributionKind.BrokeredService => Jewel.Icons.AllIconsKeys.Nodes.Services,
        _ => Jewel.Icons.AllIconsKeys.Nodes.Plugin
    };
}
