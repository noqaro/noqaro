using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Controls.Markdown;
using Noqaro.Controls.Markdown.Markdig;
using Noqaro.Extensibility;
using Noqaro.Workbench.Extensibility;
using Zio;

namespace Noqaro.Workbench.Features.Extensions;

internal sealed partial class ExtensionOverviewViewModel : ViewModelBase
{
    private readonly ExtensionManager _manager;
    private readonly IDialogs _dialogs;
    private readonly ILocalization _localization;
    private readonly IClipboard? _clipboard;

    internal ExtensionOverviewViewModel(
        ExtensionManager manager,
        IDialogs dialogs,
        ILocalization localization,
        IClipboard? clipboard = null)
    {
        _manager = manager;
        _dialogs = dialogs;
        _localization = localization;
        _clipboard = clipboard;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedReadme))]
    [NotifyPropertyChangedFor(nameof(ActiveDocument))]
    [NotifyPropertyChangedFor(nameof(HasActiveDocument))]
    public partial MdDocument SelectedReadmeDocument { get; private set; } = MdDocument.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedChangelog))]
    [NotifyPropertyChangedFor(nameof(HasSecondaryTabs))]
    [NotifyPropertyChangedFor(nameof(IsOverviewTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsChangelogTabSelected))]
    [NotifyPropertyChangedFor(nameof(ActiveDocument))]
    [NotifyPropertyChangedFor(nameof(HasActiveDocument))]
    public partial MdDocument SelectedChangelogDocument { get; private set; } = MdDocument.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedTerms))]
    [NotifyPropertyChangedFor(nameof(HasSecondaryTabs))]
    [NotifyPropertyChangedFor(nameof(IsOverviewTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsTermsTabSelected))]
    [NotifyPropertyChangedFor(nameof(ActiveDocument))]
    [NotifyPropertyChangedFor(nameof(HasActiveDocument))]
    public partial MdDocument SelectedTermsDocument { get; private set; } = MdDocument.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverviewTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsChangelogTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsTermsTabSelected))]
    [NotifyPropertyChangedFor(nameof(ActiveDocument))]
    [NotifyPropertyChangedFor(nameof(HasActiveDocument))]
    public partial int SelectedTabIndex { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial bool IsSupportCopied { get; private set; }

    [ObservableProperty]
    public partial bool IsIdCopied { get; private set; }

    public bool HasSelectedReadme => !SelectedReadmeDocument.Blocks.IsEmpty;
    public bool HasSelectedChangelog => !SelectedChangelogDocument.Blocks.IsEmpty;
    public bool HasSelectedTerms => !SelectedTermsDocument.Blocks.IsEmpty;
    public bool HasSecondaryTabs => HasSelectedChangelog || HasSelectedTerms;
    public bool IsChangelogTabSelected => SelectedTabIndex == 1 && HasSelectedChangelog;
    public bool IsTermsTabSelected => SelectedTabIndex == 2 && HasSelectedTerms;
    public bool IsOverviewTabSelected => !IsChangelogTabSelected && !IsTermsTabSelected;

    public MdDocument ActiveDocument =>
        IsChangelogTabSelected ? SelectedChangelogDocument
        : IsTermsTabSelected ? SelectedTermsDocument
        : SelectedReadmeDocument;

    public bool HasActiveDocument => !ActiveDocument.Blocks.IsEmpty;

    internal void SetSelectedExtension(ExtensionItemViewModel? item)
    {
        IsSupportCopied = false;
        IsIdCopied = false;
        if (item is null)
        {
            SelectedReadmeDocument = MdDocument.Empty;
            SelectedChangelogDocument = MdDocument.Empty;
            SelectedTermsDocument = MdDocument.Empty;
            SelectedTabIndex = 0;
            return;
        }

        var rawReadme = _manager.TryReadReadme(item.Model);
        var rawChangelog = _manager.TryReadChangelog(item.Model);
        var rawTerms = _manager.TryReadTerms(item.Model);

        SelectedReadmeDocument = string.IsNullOrWhiteSpace(rawReadme)
            ? MdDocument.Empty
            : MarkdigMarkdownParser.Parse(rawReadme);
        SelectedChangelogDocument = string.IsNullOrWhiteSpace(rawChangelog)
            ? MdDocument.Empty
            : MarkdigMarkdownParser.Parse(rawChangelog);
        SelectedTermsDocument = string.IsNullOrWhiteSpace(rawTerms)
            ? MdDocument.Empty
            : MarkdigMarkdownParser.Parse(rawTerms);

        if ((SelectedTabIndex == 1 && !HasSelectedChangelog) ||
            (SelectedTabIndex == 2 && !HasSelectedTerms))
        {
            SelectedTabIndex = 0;
        }
    }

    [RelayCommand]
    private void SelectOverviewTab() => SelectedTabIndex = 0;

    [RelayCommand]
    private void SelectChangelogTab()
    {
        if (HasSelectedChangelog)
            SelectedTabIndex = 1;
    }

    [RelayCommand]
    private void SelectTermsTab()
    {
        if (HasSelectedTerms)
            SelectedTabIndex = 2;
    }

    internal async Task<ExtensionId?> InstallPackageAsync(IFileSystemAsync fileSystem, UPath packagePath)
    {
        IsBusy = true;
        try
        {
            var result = await _manager.InstallPackageAsync(fileSystem, packagePath, overwrite: false);
            if (result.Value is ExtensionAlreadyExists exists)
            {
                if (!await ConfirmReplaceAsync(exists.Existing, exists.Incoming))
                    return null;

                result = await _manager.InstallPackageAsync(fileSystem, packagePath, overwrite: true);
            }

            return await HandleInstallResultAsync(result);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowMessageAsync(ex.Message, _localization[L10n.ExtensionsErrorInstallTitle], MessageKind.Error);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal async Task<ExtensionId?> InstallPackagePathAsync(string packageFilePath)
    {
        IsBusy = true;
        try
        {
            var result = await _manager.InstallPackageAsync(packageFilePath, overwrite: false);
            if (result.Value is ExtensionAlreadyExists exists)
            {
                if (!await ConfirmReplaceAsync(exists.Existing, exists.Incoming))
                    return null;

                result = await _manager.InstallPackageAsync(packageFilePath, overwrite: true);
            }

            return await HandleInstallResultAsync(result);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowMessageAsync(ex.Message, _localization[L10n.ExtensionsErrorInstallTitle], MessageKind.Error);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal async Task<ExtensionId?> LinkDirectoryAsync(string directoryPath)
    {
        IsBusy = true;
        try
        {
            var result = await _manager.LinkDirectoryAsync(directoryPath, overwrite: false);
            if (result.Value is ExtensionAlreadyExists exists)
            {
                if (!await ConfirmReplaceAsync(exists.Existing, exists.Incoming))
                    return null;

                result = await _manager.LinkDirectoryAsync(directoryPath, overwrite: true);
            }

            return await HandleInstallResultAsync(result);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowMessageAsync(ex.Message, _localization[L10n.ExtensionsErrorLinkTitle], MessageKind.Error);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private Task<bool> ConfirmReplaceAsync(ExtensionManifest existing, ExtensionManifest incoming)
    {
        var displayName = _localization[existing.DisplayName];
        var title = _localization.Format(L10n.ExtensionsReplaceTitle, ("name", displayName));
        var message = _localization.Format(
            L10n.ExtensionsReplaceMessage,
            ("name", displayName),
            ("currentVersion", existing.Version),
            ("newVersion", incoming.Version));
        return _dialogs.ConfirmAsync(
            message,
            title,
            _localization[L10n.ExtensionsReplaceConfirm],
            _localization[L10n.CommonCancel]);
    }

    private async Task<ExtensionId?> HandleInstallResultAsync(ExtensionInstallResult result)
    {
        switch (result.Value)
        {
            case ExtensionStaged staged:
                return staged.Entry.Id;

            case ExtensionInstallRejected rejected:
                var title = rejected.ExtensionId.IsInitialized
                    ? _localization.Format(L10n.ExtensionsErrorInstallIdTitle, ("id", rejected.ExtensionId.Value))
                    : _localization[L10n.ExtensionsErrorInstallTitle];
                await _dialogs.ShowMessageAsync(rejected.Reason, title, MessageKind.Warning);
                return null;

            default:
                return null;
        }
    }

    [RelayCommand]
    internal async Task ToggleEnabledAsync(ExtensionItemViewModel? item)
    {
        if (item is null || !item.CanToggle)
            return;

        var next = !item.Model.IsEnabled;
        var result = await _manager.SetEnabledAsync(item.Id, next);
        if (result.Value is ExtensionBlockedByDependents blocked)
        {
            var dependentsText = FormatDependentNames(blocked.Dependents);
            var confirmed = await _dialogs.ConfirmAsync(
                _localization.Format(
                    L10n.ExtensionsCascadeDisableMessage,
                    ("name", item.DisplayName),
                    ("dependents", dependentsText)),
                _localization[L10n.ExtensionsCascadeDisableTitle],
                _localization[L10n.ExtensionsCascadeDisableConfirm],
                _localization[L10n.CommonCancel]);
            if (!confirmed)
                return;

            result = await _manager.SetEnabledAsync(item.Id, next, cascade: true);
        }

        if (result.Value is ExtensionToggleRejected rejected)
        {
            await _dialogs.ShowMessageAsync(
                rejected.Reason,
                _localization.Format(L10n.ExtensionsErrorEnableTitle, ("name", item.DisplayName)),
                MessageKind.Warning);
        }
    }

    [RelayCommand]
    internal async Task RevertPackageChangeAsync(ExtensionItemViewModel? item)
    {
        if (item is null || !item.HasRevertiblePackageChange)
            return;

        await _manager.RevertPackageChangeAsync(item.Id);
    }

    [RelayCommand]
    private async Task UnlinkAsync(ExtensionItemViewModel? item)
    {
        if (item is null || !item.CanUnlink)
            return;

        var confirmed = await _dialogs.ConfirmAsync(
            _localization.Format(L10n.ExtensionsUnlinkMessage, ("name", item.DisplayName)),
            _localization.Format(L10n.ExtensionsUnlinkTitle, ("name", item.DisplayName)),
            _localization[L10n.ExtensionsUnlinkConfirm],
            _localization[L10n.CommonCancel]);
        if (!confirmed)
            return;

        var result = await _manager.UnlinkAsync(item.Id);
        if (result.Value is ExtensionBlockedByDependents blocked)
        {
            var cascadeConfirmed = await _dialogs.ConfirmAsync(
                _localization.Format(
                    L10n.ExtensionsCascadeUninstallMessage,
                    ("name", item.DisplayName),
                    ("dependents", FormatDependentNames(blocked.Dependents))),
                _localization[L10n.ExtensionsCascadeDisableTitle],
                _localization[L10n.ExtensionsCascadeUninstallConfirm],
                _localization[L10n.CommonCancel]);
            if (!cascadeConfirmed)
                return;

            result = await _manager.UnlinkAsync(item.Id, cascade: true);
        }

        if (result.Value is ExtensionUninstallRejected rejected)
            await _dialogs.ShowMessageAsync(rejected.Reason, _localization[L10n.ViewExtensionsTitle], MessageKind.Warning);
    }

    [RelayCommand]
    private Task UninstallAsync(ExtensionItemViewModel? item) =>
        item is null ? Task.CompletedTask : UninstallExtensionAsync(item, purgeData: false);

    [RelayCommand]
    private Task UninstallAndPurgeAsync(ExtensionItemViewModel? item) =>
        item is null ? Task.CompletedTask : UninstallExtensionAsync(item, purgeData: true);

    private async Task UninstallExtensionAsync(ExtensionItemViewModel item, bool purgeData)
    {
        if (!item.CanUninstall)
            return;

        var prompt = _localization.Format(
            purgeData ? L10n.ExtensionsUninstallPurgeMessage : L10n.ExtensionsUninstallKeepMessage,
            ("name", item.DisplayName));
        var title = purgeData
            ? _localization[L10n.ExtensionsUninstallPurgeTitle]
            : _localization.Format(L10n.ExtensionsUninstallTitle, ("name", item.DisplayName));
        var confirmText = _localization[purgeData
            ? L10n.ExtensionsUninstallPurgeConfirm
            : L10n.ExtensionsUninstallConfirm];

        var confirmed = await _dialogs.ConfirmAsync(
            prompt,
            title,
            confirmText,
            _localization[L10n.CommonCancel]);
        if (!confirmed)
            return;

        var result = await _manager.UninstallAsync(item.Id, purgeData);
        if (result.Value is ExtensionBlockedByDependents blocked)
        {
            var cascadeConfirmed = await _dialogs.ConfirmAsync(
                _localization.Format(
                    L10n.ExtensionsCascadeUninstallMessage,
                    ("name", item.DisplayName),
                    ("dependents", FormatDependentNames(blocked.Dependents))),
                _localization[L10n.ExtensionsCascadeDisableTitle],
                _localization[L10n.ExtensionsCascadeUninstallConfirm],
                _localization[L10n.CommonCancel]);
            if (!cascadeConfirmed)
                return;

            result = await _manager.UninstallAsync(item.Id, purgeData, cascade: true);
        }

        if (result.Value is ExtensionUninstallRejected rejected)
            await _dialogs.ShowMessageAsync(rejected.Reason, _localization[L10n.ViewExtensionsTitle], MessageKind.Warning);
    }

    private string FormatDependentNames(System.Collections.Immutable.ImmutableArray<ExtensionId> dependents) =>
        string.Join(", ", dependents.Select(id =>
            _manager.TryGetRecord(id) is { } rec
                ? _localization[rec.DisplayName]
                : id.Value));

    [RelayCommand]
    private void OpenDataFolder(ExtensionItemViewModel? item)
    {
        if (item is null || _manager.GetExtensionDataDirectory(item.Id) is not { Length: > 0 } dir)
            return;

        Directory.CreateDirectory(dir);
        TryOpenWithShell(dir);
    }

    [RelayCommand]
    private void OpenBuildFolder(ExtensionItemViewModel? item)
    {
        if (item?.Model.Origin is LinkedDirectoryOrigin link && Directory.Exists(link.DirectoryPath))
            TryOpenWithShell(link.DirectoryPath);
    }

    [RelayCommand]
    private void OpenHomepage(ExtensionItemViewModel? item) =>
        TryOpenHttpsUrl(item?.HomepageUrl);

    [RelayCommand]
    private void OpenSupportLink(ExtensionItemViewModel? item)
    {
        if (item is { IsSupportHttpsUrl: true })
            TryOpenHttpsUrl(item.Support);
    }

    [RelayCommand]
    private async Task CopySupportAsync(ExtensionItemViewModel? item)
    {
        if (item is null || _clipboard is null || string.IsNullOrWhiteSpace(item.Support))
            return;

        await _clipboard.WriteTextAsync(item.Support);
        IsSupportCopied = true;
    }

    [RelayCommand]
    private async Task CopyIdAsync(ExtensionItemViewModel? item)
    {
        if (item is null || _clipboard is null || string.IsNullOrWhiteSpace(item.IdText))
            return;

        await _clipboard.WriteTextAsync(item.IdText);
        IsIdCopied = true;
    }

    internal static void TryOpenHttpsUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) ||
            !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        TryOpenWithShell(uri.AbsoluteUri);
    }

    private static void TryOpenWithShell(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch
        {
            // Headless or restricted shell environment.
        }
    }
}
