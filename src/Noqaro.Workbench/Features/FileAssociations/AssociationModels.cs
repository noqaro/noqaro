using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Shell.Collections;

namespace Noqaro.Workbench.Features.FileAssociations;

internal enum AssociationStatusFilter
{
    All = 0,
    Customized = 1,
    Conflicts = 2
}

internal readonly record struct AssociationSourceFilter(bool IsAll, bool IsBuiltIn, ExtensionId Owner)
{
    public static AssociationSourceFilter All => new(IsAll: true, IsBuiltIn: false, Owner: default);
    public static AssociationSourceFilter BuiltIn => new(IsAll: false, IsBuiltIn: true, Owner: default);
    public static AssociationSourceFilter Extension(ExtensionId owner) => new(IsAll: false, IsBuiltIn: false, owner);

    public bool Matches(ContributionOrigin origin) =>
        IsAll || (IsBuiltIn ? origin.IsBuiltIn : (!origin.IsBuiltIn && origin.Owner == Owner));
}

internal enum AssociationBadgeTone
{
    Plain,
    Accent,
    Warning
}

internal readonly record struct AssociationStatusBadge(string Text, AssociationBadgeTone Tone)
{
    public bool IsPlain => Tone == AssociationBadgeTone.Plain;
    public bool IsAccent => Tone == AssociationBadgeTone.Accent;
    public bool IsWarning => Tone == AssociationBadgeTone.Warning;

    public static AssociationStatusBadge FromState(PatternAssociationState state, ILocalization localization) =>
        state.Value switch
        {
            ModifiedPatternAssociation => new(localization[L10n.FileAssocBadgeModified], AssociationBadgeTone.Accent),
            CustomPatternAssociation => new(localization[L10n.FileAssocBadgeCustom], AssociationBadgeTone.Accent),
            ConflictingPatternAssociation => new(localization[L10n.FileAssocBadgeConflict], AssociationBadgeTone.Warning),
            UnavailablePatternAssociation => new(localization[L10n.FileAssocBadgeUnavailable], AssociationBadgeTone.Warning),
            _ => new(localization[L10n.FileAssocBadgeDefault], AssociationBadgeTone.Plain)
        };
}

internal sealed record EditorCatalogItem(
    EditorDescriptor Descriptor,
    string DisplayName,
    string FilterLabel,
    AssociationSourceFilter SourceFilter,
    string SourceDisplayName,
    bool IsBuiltIn,
    IconSource Icon)
{
    public EditorId EditorId => Descriptor.EditorId;
    public string ProviderSubtitle => IsBuiltIn ? string.Empty : SourceDisplayName;
    public bool HasProviderSubtitle => !string.IsNullOrEmpty(ProviderSubtitle);
}

internal sealed record EditorPickerItemViewModel(
    EditorCatalogItem Editor,
    bool IsNativeSupported,
    bool IsDefaultMatch,
    string SupportBadgeText)
{
    public EditorId EditorId => Editor.EditorId;
    public string DisplayName => Editor.DisplayName;
    public string ProviderSubtitle => Editor.ProviderSubtitle;
    public bool HasProviderSubtitle => Editor.HasProviderSubtitle;
    public IconSource Icon => Editor.Icon;
    public bool ShowDefaultBadge => IsNativeSupported && IsDefaultMatch;
    public bool ShowSupportedBadge => IsNativeSupported && !IsDefaultMatch;
}

internal sealed partial class PatternRowViewModel : ObservableObject
{
    public PatternRowViewModel(
        PatternAssociationEntry entry,
        IconSource icon,
        string editorSummary,
        string sourceSummary,
        AssociationStatusBadge statusBadge)
    {
        Entry = entry;
        Icon = icon;
        EditorSummary = editorSummary;
        SourceSummary = sourceSummary;
        StatusBadge = statusBadge;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Pattern), nameof(IsWarningEditorText))]
    public partial PatternAssociationEntry Entry { get; private set; }

    public string Pattern => Entry.Pattern;

    [ObservableProperty]
    public partial IconSource Icon { get; private set; }

    [ObservableProperty]
    public partial string EditorSummary { get; private set; }

    [ObservableProperty]
    public partial string SourceSummary { get; private set; }

    [ObservableProperty]
    public partial AssociationStatusBadge StatusBadge { get; private set; }

    public bool IsWarningEditorText => Entry.IsConflict || Entry.IsUnavailable;

    public void Update(
        PatternAssociationEntry entry,
        IconSource icon,
        string editorSummary,
        string sourceSummary,
        AssociationStatusBadge statusBadge)
    {
        Entry = entry;
        Icon = icon;
        EditorSummary = editorSummary;
        SourceSummary = sourceSummary;
        StatusBadge = statusBadge;
    }
}

internal sealed partial class AssociationTreeNodeViewModel : ObservableObject
{
    private readonly Action<string, bool>? _onExpansionChanged;
    private bool _suppressExpansionCallback;

    private AssociationTreeNodeViewModel(
        string groupKey,
        EditorId? groupEditorId,
        string title,
        string subtitle,
        IconSource icon,
        bool isWarningTitle,
        bool isExpanded,
        IReadOnlyList<AssociationTreeNodeViewModel> children,
        Action<string, bool> onExpansionChanged)
    {
        IsGroup = true;
        GroupKey = groupKey;
        GroupEditorId = groupEditorId;
        Title = title;
        Subtitle = subtitle;
        CountText = children.Count.ToString();
        Icon = icon;
        IsWarningTitle = isWarningTitle;
        _onExpansionChanged = onExpansionChanged;
        _suppressExpansionCallback = true;
        IsExpanded = isExpanded;
        _suppressExpansionCallback = false;
        Children = new ObservableCollection<AssociationTreeNodeViewModel>(children);
        Detail = string.Empty;
    }

    public AssociationTreeNodeViewModel(PatternRowViewModel leaf, string detail)
    {
        IsGroup = false;
        Leaf = leaf;
        GroupKey = string.Empty;
        Title = leaf.Pattern;
        Subtitle = string.Empty;
        CountText = string.Empty;
        Detail = detail;
        Icon = leaf.Icon;
        StatusBadge = leaf.StatusBadge;
        Children = [];
    }

    public static AssociationTreeNodeViewModel CreateGroup(
        string groupKey,
        EditorId? groupEditorId,
        string title,
        string subtitle,
        IconSource icon,
        bool isWarningTitle,
        bool isExpanded,
        IReadOnlyList<AssociationTreeNodeViewModel> children,
        Action<string, bool> onExpansionChanged) =>
        new(
            groupKey,
            groupEditorId,
            title,
            subtitle,
            icon,
            isWarningTitle,
            isExpanded,
            children,
            onExpansionChanged);

    public bool IsGroup { get; }
    public bool IsLeaf => !IsGroup;
    public string GroupKey { get; }
    public string LeafKey => Leaf?.Pattern ?? string.Empty;
    public EditorId? GroupEditorId { get; private set; }
    public PatternRowViewModel? Leaf { get; }

    [ObservableProperty]
    public partial string Title { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSubtitle))]
    public partial string Subtitle { get; private set; }

    public bool HasSubtitle => IsGroup && !string.IsNullOrEmpty(Subtitle);

    [ObservableProperty]
    public partial string CountText { get; private set; }

    [ObservableProperty]
    public partial string Detail { get; private set; }

    [ObservableProperty]
    public partial IconSource Icon { get; private set; }

    [ObservableProperty]
    public partial bool IsWarningTitle { get; private set; }

    [ObservableProperty]
    public partial AssociationStatusBadge StatusBadge { get; private set; }

    public ObservableCollection<AssociationTreeNodeViewModel> Children { get; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    public void UpdateGroup(
        EditorId? groupEditorId,
        string title,
        string subtitle,
        IconSource icon,
        bool isWarningTitle,
        bool isExpanded,
        IReadOnlyList<AssociationTreeNodeViewModel> desiredChildren)
    {
        GroupEditorId = groupEditorId;
        Title = title;
        Subtitle = subtitle;
        Icon = icon;
        IsWarningTitle = isWarningTitle;
        CollectionSync.Reconcile(Children, desiredChildren);
        CountText = Children.Count.ToString();

        _suppressExpansionCallback = true;
        IsExpanded = isExpanded;
        _suppressExpansionCallback = false;
    }

    public void UpdateLeaf(string detail)
    {
        Detail = detail;
        if (Leaf is not null)
        {
            Title = Leaf.Pattern;
            Icon = Leaf.Icon;
            StatusBadge = Leaf.StatusBadge;
        }
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (!_suppressExpansionCallback && IsGroup && !string.IsNullOrEmpty(GroupKey))
            _onExpansionChanged?.Invoke(GroupKey, value);
    }
}
