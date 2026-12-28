using Noqaro.Extensibility;
using Noqaro.Workbench.Extensibility;

namespace Noqaro.Workbench.Features.Extensions;

internal enum ExtensionStatusFilter
{
    All = 0,
    Enabled = 1,
    Disabled = 2
}

internal enum ExtensionOriginFilter
{
    All = 0,
    Installed = 1,
    Bundled = 2,
    DevelopmentLink = 3
}

internal enum ExtensionRowBadgeKind
{
    None,
    RestartRequired,
    Unavailable,
    Disabled
}

internal sealed record ExtensionRelationItemViewModel(
    string IdText,
    string DisplayName,
    string Reason)
{
    public bool HasDistinctId => !string.Equals(IdText, DisplayName, StringComparison.OrdinalIgnoreCase);
}

internal sealed partial class ExtensionItemViewModel : ViewModelBase
{
    private readonly Action<ExtensionItemViewModel>? _onToggle;

    internal ExtensionItemViewModel(
        ExtensionRecord model,
        ILocalization localization,
        IconSource icon = default,
        IReadOnlyList<ExtensionRelationItemViewModel>? dependencies = null,
        IReadOnlyList<ExtensionRelationItemViewModel>? recommendations = null,
        IReadOnlyList<ExtensionId>? unmetDependencies = null,
        Action<ExtensionItemViewModel>? onToggle = null)
    {
        _onToggle = onToggle;
        Model = model;
        Manifest = model.Manifest;
        Icon = icon.Or(IntellijIcons.Nodes.Plugin);
        DisplayName = localization[Manifest.DisplayName];
        Description = Manifest.Description is null ? null : localization[Manifest.Description];
        Dependencies = dependencies ?? [];
        Recommendations = recommendations ?? [];

        (ErrorSummary, ErrorDetails) = model.RuntimeState.Value switch
        {
            RuntimeIncompatible err => (
                localization[L10n.ExtensionsFailureIncompatibleMessage],
                string.IsNullOrWhiteSpace(err.Reason) ? null : err.Reason),
            RuntimeBlocked err => (
                localization[L10n.ExtensionsFailureBlockedSummary],
                string.IsNullOrWhiteSpace(err.Reason) ? null : err.Reason),
            RuntimeFaulted err => (
                localization[L10n.ExtensionsFailureStartSummary],
                string.IsNullOrWhiteSpace(err.Reason) ? null : err.Reason),
            _ => (null, null)
        };

        PendingNoticeText = BuildPendingNotice(model, unmetDependencies, localization);
        RevertActionLabel = model.PackageChange.Value switch
        {
            PackageStagedInstall => localization[L10n.ExtensionsActionCancelInstall],
            PackageStagedReplace => localization[L10n.ExtensionsActionUndoReplace],
            PackageStagedUninstall => localization[L10n.ExtensionsActionCancelUninstall],
            _ => null
        };

        (RowBadgeKind, RowBadgeText) = ResolveRowBadge(model, localization);
        SwitchLabel = model.IsEnabled
            ? localization[L10n.ExtensionsSwitchEnabled]
            : localization[L10n.ExtensionsSwitchDisabled];

        IsSupportHttpsUrl = IsValidHttpsUri(Manifest.Support);
    }

    public ExtensionRecord Model { get; }
    public ExtensionManifest Manifest { get; }
    public IconSource Icon { get; }
    public ExtensionId Id => Model.Id;
    public string IdText => Model.Id.Value;
    public string DisplayName { get; }
    public string Version => Manifest.Version;
    public string Publisher => Manifest.Publisher;
    public string License => Manifest.License;
    public string Support => Manifest.Support;
    public bool IsSupportHttpsUrl { get; }
    public bool IsSupportPlainText => !IsSupportHttpsUrl;
    public string? HomepageUrl => Manifest.HomepageUrl;
    public bool HasHomepageUrl => !string.IsNullOrWhiteSpace(HomepageUrl);
    public string? RuntimeIdentifier => Manifest.RuntimeIdentifier;
    public bool HasRuntimeIdentifier => !string.IsNullOrWhiteSpace(RuntimeIdentifier);
    public string? Description { get; }
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public IReadOnlyList<ExtensionRelationItemViewModel> Dependencies { get; }
    public bool HasDependencies => Dependencies.Count > 0;
    public IReadOnlyList<ExtensionRelationItemViewModel> Recommendations { get; }
    public bool HasRecommendations => Recommendations.Count > 0;

    public bool IsBundled => Model.IsBundled;
    public bool IsDevelopmentLink => Model.IsDevelopmentLink;
    public bool IsUninstalling => Model.IsUninstalling;
    public bool CanToggle => !IsUninstalling;
    public bool CanUninstall => Model.CanUninstall;
    public bool CanUnlink => Model.CanUnlink;
    public bool HasDestructiveActions => CanUninstall || CanUnlink;

    public string SwitchLabel { get; }

    public string? ErrorSummary { get; }
    public string? ErrorDetails { get; }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorSummary);
    public bool HasErrorDetails => !string.IsNullOrWhiteSpace(ErrorDetails);

    public bool RequiresRestart => Model.RequiresRestart;
    public string? PendingNoticeText { get; }
    public bool HasPendingNotice => !string.IsNullOrWhiteSpace(PendingNoticeText);

    public bool HasRevertiblePackageChange => Model.HasRevertiblePackageChange;
    public string? RevertActionLabel { get; }

    public ExtensionRowBadgeKind RowBadgeKind { get; }
    public string? RowBadgeText { get; }
    public bool HasRowBadge => RowBadgeKind != ExtensionRowBadgeKind.None;
    public bool IsRowBadgeWarning => RowBadgeKind == ExtensionRowBadgeKind.RestartRequired;
    public bool IsRowBadgeError => RowBadgeKind == ExtensionRowBadgeKind.Unavailable;
    public bool IsRowBadgeMuted => RowBadgeKind == ExtensionRowBadgeKind.Disabled;
    public bool IsRowMuted => !Model.IsEnabled || HasError || IsUninstalling;

    public bool IsTurnedOn
    {
        get => Model.IsEnabled;
        set
        {
            if (CanToggle && value != Model.IsEnabled)
                _onToggle?.Invoke(this);
        }
    }

    private static string? BuildPendingNotice(
        ExtensionRecord model,
        IReadOnlyList<ExtensionId>? unmetDependencies,
        ILocalization loc)
    {
        var baseNotice = model.PackageChange.Value switch
        {
            PackageStagedUninstall => loc[L10n.ExtensionsPendingUninstall],
            PackageStagedInstall => loc[model.IsEnabled
                ? L10n.ExtensionsPendingInstallEnabled
                : L10n.ExtensionsPendingInstallDisabled],
            PackageStagedReplace => loc.Format(L10n.ExtensionsPendingReplace, ("version", model.Version)),
            PackageUnchanged when model.IsEnabled != model.BootEnabled => loc[model.IsEnabled
                ? L10n.ExtensionsPendingEnable
                : L10n.ExtensionsPendingDisable],
            _ => null
        };

        if (model.IsEnabled &&
            !model.IsUninstalling &&
            model.RuntimeState.Value is not RuntimeBlocked &&
            unmetDependencies is { Count: > 0 })
        {
            var missingNotice = loc.Format(
                L10n.ExtensionsPendingMissingDeps,
                ("deps", string.Join(", ", unmetDependencies.Select(static d => d.Value))));
            return baseNotice is null ? missingNotice : $"{baseNotice} {missingNotice}";
        }

        return baseNotice;
    }

    private static (ExtensionRowBadgeKind Kind, string? Text) ResolveRowBadge(
        ExtensionRecord model,
        ILocalization loc)
    {
        if (model.RequiresRestart)
            return (ExtensionRowBadgeKind.RestartRequired, loc[L10n.ExtensionsBadgeRestart]);
        if (model.IsFaulted)
            return (ExtensionRowBadgeKind.Unavailable, loc[L10n.ExtensionsBadgeUnavailable]);
        if (!model.IsEnabled)
            return (ExtensionRowBadgeKind.Disabled, loc[L10n.ExtensionsBadgeDisabled]);
        return (ExtensionRowBadgeKind.None, null);
    }

    private static bool IsValidHttpsUri(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
}
