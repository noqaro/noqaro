using System.Collections.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Jewel;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Workspace;
using Zio;

namespace Noqaro.Workbench.Features.Workspace;

internal sealed record AvailableVariableChip(string Name, string Value, bool IsGlobal, string Tooltip)
{
    public string Token => $"${{{Name}}}";
}

internal sealed partial class MountEditorDialogViewModel : ObservableObject, IDialogValidatable
{
    public const string MountPathFieldTarget = "MountPathBox";
    public const string SourceFieldTarget = "SourceBox";

    private readonly ManagedWorkspaceRecord _record;
    private readonly int _editingMountIndex;
    private readonly ResourceUri? _originalResolvedUri;
    private readonly PathVariableService _pathVariables;
    private readonly FileSystemRegistry _fileSystems;
    private readonly IPathPickerService _pathPicker;
    private readonly ILocalization _localization;
    private bool _mountPathTouchedByUser;
    private bool _updatingMountPathAuto;

    public MountEditorDialogViewModel(
        ManagedWorkspaceRecord record,
        bool isWorkspaceActive,
        int editingMountIndex,
        PathVariableService pathVariables,
        FileSystemRegistry fileSystems,
        IPathPickerService pathPicker,
        ILocalization localization)
    {
        _record = record;
        _editingMountIndex = editingMountIndex;
        _pathVariables = pathVariables;
        _fileSystems = fileSystems;
        _pathPicker = pathPicker;
        _localization = localization;

        IsEditMode = editingMountIndex >= 0;
        IsAddMode = !IsEditMode;
        IsWorkspaceActive = isWorkspaceActive;
        IsEditActive = IsEditMode && isWorkspaceActive;
        IsMountPathReadOnly = IsEditActive;
        CanToggleReadOnly = !IsEditActive;
        CanBrowseSource = !IsEditActive;

        var globalScopeLabel = localization[L10n.WorkspacesGlobalBadge];
        var localScopeLabel = localization[L10n.WorkspacesVarScopeLocal];
        var effective = new Dictionary<string, (string Value, bool IsGlobal)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in pathVariables.GlobalEntries.CurrentValue)
            effective[k] = (v, true);
        foreach (var (k, v) in record.LocalVariables)
            effective[k] = (v, false);

        AvailableVariables = [.. effective
            .OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new AvailableVariableChip(
                kv.Key,
                kv.Value.Value,
                kv.Value.IsGlobal,
                $"[{ (kv.Value.IsGlobal ? globalScopeLabel : localScopeLabel) }] {kv.Value.Value}"))];
        HasAvailableVariables = AvailableVariables.Length > 0;

        if (IsEditMode)
        {
            var existing = record.Mounts[editingMountIndex];
            _mountPathTouchedByUser = true;
            _updatingMountPathAuto = true;
            MountPathText = existing.MountPath.FullName;
            _updatingMountPathAuto = false;
            SourceText = existing.Source.ToString();
            IsReadOnly = existing.Mode == MountMode.ReadOnly;

            if (pathVariables.Expand(existing.Source, record.LocalVariables).Value is PathVariableResolved orig)
                _originalResolvedUri = orig.Uri;
        }
        else
        {
            MountPathText = string.Empty;
            SourceText = string.Empty;
            IsReadOnly = false;
        }

        BrowseCommand = new AsyncRelayCommand(BrowseAsync);
        ApplyVariableSuggestionCommand = new RelayCommand(ApplyVariableSuggestion);
        ExpandToLiteralCommand = new RelayCommand(ExpandToLiteral);
        UseVariableCommand = new RelayCommand<AvailableVariableChip>(UseVariable);
        RefreshPreview();
    }

    public bool IsEditMode { get; }
    public bool IsAddMode { get; }
    public bool IsWorkspaceActive { get; }
    public bool IsEditActive { get; }
    public bool IsMountPathReadOnly { get; }
    public bool CanToggleReadOnly { get; }
    public bool CanBrowseSource { get; }
    public ImmutableArray<AvailableVariableChip> AvailableVariables { get; }
    public bool HasAvailableVariables { get; }

    [ObservableProperty]
    public partial string MountPathText { get; set; }

    [ObservableProperty]
    public partial string SourceText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessModeIndex))]
    public partial bool IsReadOnly { get; set; }

    public int AccessModeIndex
    {
        get => IsReadOnly ? 1 : 0;
        set => IsReadOnly = value == 1;
    }

    [ObservableProperty]
    public partial bool HasStatusRow { get; private set; }

    [ObservableProperty]
    public partial IconKey StatusIconKey { get; private set; } = AllIconsKeys.Status.Success;

    [ObservableProperty]
    public partial string StatusLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusPath))]
    public partial string StatusPathText { get; private set; } = string.Empty;

    public bool HasStatusPath => !string.IsNullOrEmpty(StatusPathText);

    [ObservableProperty]
    public partial bool IsEquivalentTarget { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExpandToLiteral))]
    public partial string ResolvedLiteralUri { get; private set; } = string.Empty;

    public bool CanExpandToLiteral => !string.IsNullOrEmpty(ResolvedLiteralUri);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVariableSuggestion))]
    public partial string SuggestedVariableExpression { get; private set; } = string.Empty;

    public bool HasVariableSuggestion => !string.IsNullOrEmpty(SuggestedVariableExpression);

    public IAsyncRelayCommand BrowseCommand { get; }
    public IRelayCommand ApplyVariableSuggestionCommand { get; }
    public IRelayCommand ExpandToLiteralCommand { get; }
    public IRelayCommand<AvailableVariableChip> UseVariableCommand { get; }

    public bool TryBuildResult(out UPath mountPath, out ResourceLocation sourceLocation, out MountMode mode)
    {
        mountPath = UPath.Empty;
        sourceLocation = default;
        mode = IsReadOnly ? MountMode.ReadOnly : MountMode.ReadWrite;

        if (IsEditActive)
        {
            mountPath = _record.Mounts[_editingMountIndex].MountPath;
            mode = _record.Mounts[_editingMountIndex].Mode;
        }
        else if (!MountPath.TryNormalize(MountPathText, out mountPath))
        {
            return false;
        }

        return ResourceLocation.TryParse(SourceText.Trim(), out sourceLocation);
    }

    partial void OnMountPathTextChanged(string value)
    {
        if (!_updatingMountPathAuto)
            _mountPathTouchedByUser = !string.IsNullOrWhiteSpace(value);
    }

    partial void OnSourceTextChanged(string value)
    {
        if (IsAddMode && !_mountPathTouchedByUser)
        {
            var raw = value.Trim();
            if (ResourceLocation.TryParse(raw, out var parsed))
            {
                _updatingMountPathAuto = true;
                MountPathText = $"/{MountPath.DeriveMountName(parsed)}";
                _updatingMountPathAuto = false;
            }
        }

        RefreshPreview();
    }

    private void ApplyVariableSuggestion()
    {
        if (!string.IsNullOrEmpty(SuggestedVariableExpression))
            SourceText = SuggestedVariableExpression;
    }

    private void ExpandToLiteral()
    {
        if (!string.IsNullOrEmpty(ResolvedLiteralUri))
            SourceText = ResolvedLiteralUri;
    }

    private void UseVariable(AvailableVariableChip? chip)
    {
        if (chip is null)
            return;

        var raw = SourceText.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            SourceText = $"{chip.Token}/";
            return;
        }

        if (TrySplitLeadingVariable(raw, out var leadingVarName, out var remainder))
        {
            if (string.Equals(leadingVarName, chip.Name, StringComparison.OrdinalIgnoreCase))
            {
                if (ResourceLocation.TryParse(raw, out var currentLoc) &&
                    _pathVariables.Expand(currentLoc, _record.LocalVariables).Value is PathVariableResolved resolved)
                {
                    SourceText = resolved.Uri.ToString();
                }
                return;
            }

            SourceText = string.Concat(chip.Token, remainder);
            return;
        }

        if (ResourceUri.TryParse(raw, out var literalUri) &&
            _pathVariables.TryCollapseWithVariable(literalUri, chip.Name, chip.Value, out var collapsed))
        {
            SourceText = collapsed.ToString();
            return;
        }

        SourceText = $"{chip.Token}/";
    }

    private static bool TrySplitLeadingVariable(string raw, out string variableName, out string remainder)
    {
        variableName = string.Empty;
        remainder = string.Empty;

        if (!raw.StartsWith("${", StringComparison.Ordinal))
            return false;

        var closeIdx = raw.IndexOf('}');
        if (closeIdx <= 2)
            return false;

        var candidate = raw[2..closeIdx];
        if (!TemplateVariableName.IsValid(candidate))
            return false;

        var nextIdx = closeIdx + 1;
        if (nextIdx < raw.Length && raw[nextIdx] != '/')
            return false;

        variableName = candidate;
        remainder = raw[nextIdx..];
        return true;
    }

    public DialogValidationIssue? Validate()
    {
        var rawSource = SourceText.Trim();
        if (string.IsNullOrEmpty(rawSource) || !ResourceLocation.TryParse(rawSource, out var parsedSource))
            return new DialogValidationIssue(_localization[L10n.WorkspaceMountInvalidSource], SourceFieldTarget, OutlineKind.Error);

        if (!IsMountPathReadOnly)
        {
            if (!MountPath.TryNormalize(MountPathText, out var normalized))
                return new DialogValidationIssue(_localization[L10n.WorkspaceMountInvalidName], MountPathFieldTarget, OutlineKind.Error);

            for (var i = 0; i < _record.Mounts.Length; i++)
            {
                if (i != _editingMountIndex &&
                    string.Equals(_record.Mounts[i].MountPath.FullName, normalized.FullName, StringComparison.OrdinalIgnoreCase))
                {
                    return new DialogValidationIssue(
                        _localization.Format(L10n.MountDialogPathOccupied, ("path", normalized.FullName)),
                        MountPathFieldTarget,
                        OutlineKind.Error);
                }
            }
        }

        var expanded = _pathVariables.Expand(parsedSource, _record.LocalVariables);
        switch (expanded.Value)
        {
            case PathVariableInvalidResult invalid:
                return new DialogValidationIssue(invalid.Reason, SourceFieldTarget, OutlineKind.Error);

            case PathVariableMissing missing:
                var tokens = string.Join(", ", missing.VariableNames.Select(static v => $"${{{v}}}"));
                if (IsEditActive && _originalResolvedUri is not null)
                {
                    return new DialogValidationIssue(
                        _localization[L10n.WorkspacesNonEquivalentSourceMessage],
                        SourceFieldTarget,
                        OutlineKind.Error);
                }
                return new DialogValidationIssue(
                    _localization.Format(L10n.MountDialogUndefinedVarWarning, ("tokens", tokens)),
                    SourceFieldTarget,
                    OutlineKind.Warning);

            case PathVariableResolved resolved:
                if (IsEditActive && _originalResolvedUri is { } orig)
                {
                    if (!_fileSystems.AreSameResource(orig, resolved.Uri))
                    {
                        return new DialogValidationIssue(
                            _localization[L10n.WorkspacesNonEquivalentSourceMessage],
                            SourceFieldTarget,
                            OutlineKind.Error);
                    }
                    return null;
                }

                for (var i = 0; i < _record.Mounts.Length; i++)
                {
                    if (i == _editingMountIndex)
                        continue;

                    if (_pathVariables.Expand(_record.Mounts[i].Source, _record.LocalVariables).Value is PathVariableResolved sibling &&
                        _fileSystems.AreSameResource(sibling.Uri, resolved.Uri))
                    {
                        return new DialogValidationIssue(
                            _localization.Format(
                                L10n.WorkspaceAlreadyMountedMessage,
                                ("root", resolved.Uri.ToString()),
                                ("mountPath", _record.Mounts[i].MountPath.FullName)),
                            SourceFieldTarget,
                            OutlineKind.Error);
                    }
                }
                return null;

            default:
                return new DialogValidationIssue(_localization[L10n.WorkspaceMountInvalidSource], SourceFieldTarget, OutlineKind.Error);
        }
    }

    private void RefreshPreview()
    {
        IsEquivalentTarget = false;
        ResolvedLiteralUri = string.Empty;
        StatusPathText = string.Empty;

        var rawSource = SourceText.Trim();
        if (string.IsNullOrEmpty(rawSource))
        {
            SuggestedVariableExpression = string.Empty;
            StatusLabel = string.Empty;
            HasStatusRow = false;
            return;
        }

        if (!ResourceLocation.TryParse(rawSource, out var parsed))
        {
            SuggestedVariableExpression = string.Empty;
            StatusIconKey = AllIconsKeys.Status.ErrorOutline;
            StatusLabel = _localization[L10n.MountDialogPreviewInvalid];
            HasStatusRow = true;
            return;
        }

        if (!parsed.HasVariables)
        {
            if (ResourceUri.TryParse(rawSource, out var literalUri))
            {
                SuggestedVariableExpression =
                    _pathVariables.TrySuggestVariableLocation(literalUri, _record.LocalVariables, out var suggested) &&
                    suggested.HasVariables
                        ? suggested.ToString()
                        : string.Empty;

                if (IsEditActive && _originalResolvedUri is { } orig)
                {
                    var same = _fileSystems.AreSameResource(orig, literalUri);
                    StatusIconKey = same ? AllIconsKeys.Status.Success : AllIconsKeys.Status.WarningOutline;
                    StatusLabel = _localization[same ? L10n.MountDialogEquivalentLiteral : L10n.WorkspacesNonEquivalentSourceMessage];
                    HasStatusRow = true;
                }
                else
                {
                    StatusLabel = string.Empty;
                    HasStatusRow = false;
                }
            }
            else
            {
                SuggestedVariableExpression = string.Empty;
                StatusIconKey = AllIconsKeys.Status.ErrorOutline;
                StatusLabel = _localization[L10n.MountDialogPreviewInvalid];
                HasStatusRow = true;
            }
            return;
        }

        SuggestedVariableExpression = string.Empty;

        switch (_pathVariables.Expand(parsed, _record.LocalVariables).Value)
        {
            case PathVariableResolved resolved:
                var resolvedText = resolved.Uri.ToString();
                ResolvedLiteralUri = resolvedText;
                StatusPathText = resolvedText;
                StatusLabel = _localization[L10n.MountDialogPreviewLabel];

                if (IsEditActive && _originalResolvedUri is { } orig)
                {
                    var same = _fileSystems.AreSameResource(orig, resolved.Uri);
                    IsEquivalentTarget = same;
                    StatusIconKey = same ? AllIconsKeys.Status.Success : AllIconsKeys.Status.WarningOutline;
                }
                else
                {
                    StatusIconKey = AllIconsKeys.Status.Success;
                }
                HasStatusRow = true;
                break;

            case PathVariableMissing missing:
                var tokens = string.Join(", ", missing.VariableNames.Select(static v => $"${{{v}}}"));
                StatusIconKey = AllIconsKeys.Status.WarningOutline;
                StatusLabel = _localization.Format(L10n.MountDialogUndefinedVarWarning, ("tokens", tokens));
                HasStatusRow = true;
                break;

            case PathVariableInvalidResult invalid:
                StatusIconKey = AllIconsKeys.Status.ErrorOutline;
                StatusLabel = invalid.Reason;
                HasStatusRow = true;
                break;
        }
    }

    private async Task BrowseAsync()
    {
        var raw = SourceText.Trim();
        ResourceUri? initial = null;
        if (ResourceUri.TryParse(raw, out var literalUri))
        {
            initial = literalUri;
        }
        else if (ResourceLocation.TryParse(raw, out var loc) &&
                 _pathVariables.Expand(loc, _record.LocalVariables).Value is PathVariableResolved resolved)
        {
            initial = resolved.Uri;
        }

        var picked = await _pathPicker.PickAsync(new PathPickerRequest(
            _localization[L10n.WorkspacePickerMountFolder],
            new PickDirectory(),
            InitialScheme: initial?.Scheme,
            InitialDirectory: initial?.Path,
            ConfirmText: _localization[L10n.PathPickerConfirmSelectFolder]));

        if (picked is { } uri)
            SourceText = uri.ToString();
    }
}
