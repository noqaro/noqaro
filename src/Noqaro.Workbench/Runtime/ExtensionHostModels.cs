using System.Collections.Immutable;
using System.Reflection;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.Accounts;
using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Features.Knowledge;
using Noqaro.Workbench.Features.Privacy;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Localization;
using Noqaro.Workbench.Notifications;
using Noqaro.Workbench.Platform;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Secrets;
using Noqaro.Workbench.Settings;
using R3;

namespace Noqaro.Workbench.Extensibility;

public sealed record BundledExtensionRegistration(
    Assembly Assembly,
    LoadedExtensionModule Module)
{
    public ExtensionManifest Manifest => Module.Manifest;
    public ExtensionContributions Contributions => Module.Contributions;
    public ImmutableHashSet<ResourceScheme> FileSystemSchemes { get; } =
        [.. Module.Contributions.FileSystems.Select(static fs => fs.Scheme)];
    public ExtensionId Id => Manifest.Id;

    public CatalogExtensionEntry ToCatalogEntry(bool isEnabled) => new(
        Manifest.Id,
        Manifest,
        new BundledExtensionOrigin(Assembly.GetName().Name ?? Manifest.Id.Value),
        isEnabled,
        DateTimeOffset.MinValue,
        FileSystemSchemes);
}

public sealed record ExtensionHostOptions(
    Assembly BuiltInAssembly,
    ExtensionContributions HostContributedIds,
    ImmutableArray<Assembly> BundledExtensions = default,
    TimeSpan ActivationTimeout = default)
{
    public static readonly TimeSpan DefaultActivationTimeout = TimeSpan.FromSeconds(10);

    public ImmutableArray<Assembly> BundledExtensions { get; init; } =
        BundledExtensions.IsDefault ? [] : BundledExtensions;

    public TimeSpan EffectiveActivationTimeout =>
        ActivationTimeout > TimeSpan.Zero ? ActivationTimeout : DefaultActivationTimeout;
}

internal sealed record ExtensionHostBridge(
    ContributionRegistry Contributions,
    FileSystemRegistry FileSystems,
    LocalizationService Localization,
    KnowledgeCatalog KnowledgeCatalog,
    SettingsService Settings,
    NotificationService Notifications,
    EnvelopeSecretVault Secrets,
    UriRouteTokenRegistry UriTokens,
    WorkbenchServiceBroker ServiceBroker,
    AccountService Accounts,
    IDocuments Documents,
    Workspace.WorkspaceService Workspace,
    IKnowledgeBase KnowledgeBase,
    ILoggerFactory LoggerFactory,
    Editors.WorkbenchEditorsService Editors,
    Editors.WorkbenchViewTabsService ViewTabs,
    IToolWindows ToolWindows,
    IDialogs Dialogs,
    IClipboard Clipboard,
    IFilePickerPort FilePickerPort,
    IRedactorProvider RedactorProvider,
    DeviceIdentityService DeviceIdentity,
    Noqaro.Extensibility.Modules.IToolWindowContextResolver ToolWindowContexts,
    IDiagnostics Diagnostics);

public sealed class RuntimeExtensionInfo(
    ExtensionId id,
    string version,
    bool isDevelopmentLink,
    ResourceUri? installUri,
    IExtensionStorage storage,
    ReadOnlyReactiveProperty<string> deviceId,
    ReadOnlyReactiveProperty<bool> globalPrivacyControl) : IExtensionInfo, IDisposable
{
    public ExtensionId Id { get; } = id;
    public string Version { get; } = version;
    public bool IsDevelopmentLink { get; } = isDevelopmentLink;
    public ResourceUri? InstallUri { get; } = installUri;
    public IExtensionStorage Storage { get; } = storage;
    public ReadOnlyReactiveProperty<string> DeviceId { get; } = deviceId;
    public ReadOnlyReactiveProperty<bool> GlobalPrivacyControl { get; } = globalPrivacyControl;

    public void Dispose() => DeviceId.Dispose();
}
