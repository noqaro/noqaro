using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Kernel.Commands;
using Noqaro.Kernel.Documents;

using R3;
using Zio;

namespace Noqaro.Kernel.Extensibility;

public enum ContributionKind
{
    Command,
    ToolWindow,
    ViewTab,
    ContextualToolWindow,
    Document,
    Editor,
    DocumentAssociation,
    FileSystem,
    SettingsPage,
    Setting,
    UriHandler,
    AccountProvider,
    BrokeredService
}

public sealed record ContributionDetailProperty(
    string Key,
    string Value,
    ScopedLocalizationKey? ValueLocalizationKey = null)
{
    public ContributionDetailProperty(string key, ScopedLocalizationKey valueKey)
        : this(key, valueKey.ToString(), valueKey)
    {
    }
}

public sealed record ContributionDiagnosticEntry(
    ContributionKind Kind,
    string KindLabel,
    string Id,
    string DisplayName,
    ImmutableArray<string> SummarySegments,
    string AssemblyName,
    string AssemblyVersion,
    bool IsHost,
    string ImplementationType,
    string Contract,
    ImmutableArray<ContributionDetailProperty> Properties,
    ScopedLocalizationKey? DisplayNameKey = null)
{
    public const string HostSourceKey = "Host";

    public string SourceLabel => IsHost ? HostSourceKey : AssemblyName;
    public string Summary => string.Join(", ", SummarySegments);
}

public static class ContributionDiagnostics
{
    public static string GetKindLabel(ContributionKind kind) => kind switch
    {
        ContributionKind.Command => "Commands",
        ContributionKind.ToolWindow => "Tool Windows",
        ContributionKind.ViewTab => "View Tabs",
        ContributionKind.ContextualToolWindow => "Contextual Tool Windows",
        ContributionKind.Document => "Documents",
        ContributionKind.Editor => "Editors",
        ContributionKind.DocumentAssociation => "Associations",
        ContributionKind.FileSystem => "File Systems",
        ContributionKind.SettingsPage => "Settings Pages",
        ContributionKind.Setting => "Settings",
        ContributionKind.UriHandler => "URI Handlers",
        ContributionKind.AccountProvider => "Account Providers",
        ContributionKind.BrokeredService => "Brokered Services",
        _ => kind.ToString()
    };

    private static bool IsBuiltInHostAssembly(Assembly assembly, Assembly builtInAssembly) =>
        assembly == builtInAssembly ||
        assembly == typeof(ContributionDiagnostics).Assembly ||
        assembly == typeof(NoqaroExtension).Assembly;

    public static ContributionDiagnosticEntry Create(
        ContributionKind kind,
        string id,
        ScopedLocalizationKey displayNameKey,
        IEnumerable<string> summarySegments,
        Assembly assembly,
        Assembly builtInAssembly,
        string implementationType,
        string contract,
        IEnumerable<ContributionDetailProperty> properties) =>
        Create(
            kind,
            id,
            displayNameKey.ToString(),
            summarySegments,
            assembly,
            builtInAssembly,
            implementationType,
            contract,
            properties,
            displayNameKey);

    public static ContributionDiagnosticEntry Create(
        ContributionKind kind,
        string id,
        string displayName,
        IEnumerable<string> summarySegments,
        Assembly assembly,
        Assembly builtInAssembly,
        string implementationType,
        string contract,
        IEnumerable<ContributionDetailProperty> properties,
        ScopedLocalizationKey? displayNameKey = null)
    {
        var assemblyName = assembly.GetName().Name ?? assembly.FullName ?? "Unknown";
        var assemblyVersion = assembly.GetName().Version?.ToString() ?? "0.0.0.0";
        var isHost = IsBuiltInHostAssembly(assembly, builtInAssembly);

        var detailList = ImmutableArray.CreateBuilder<ContributionDetailProperty>();
        detailList.AddRange(properties.Where(property => !string.IsNullOrWhiteSpace(property.Value)));
        detailList.Add(new ContributionDetailProperty("Contract", contract));
        detailList.Add(new ContributionDetailProperty("Implementation", implementationType));
        detailList.Add(new ContributionDetailProperty("Source", isHost ? $"Host ({assemblyName})" : assemblyName));
        detailList.Add(new ContributionDetailProperty("Version", assemblyVersion));

        return new ContributionDiagnosticEntry(
            kind,
            GetKindLabel(kind),
            id,
            displayName,
            [.. summarySegments.Where(segment => !string.IsNullOrWhiteSpace(segment))],
            assemblyName,
            assemblyVersion,
            isHost,
            implementationType,
            contract,
            detailList.ToImmutable(),
            displayNameKey);
    }

    public static string FormatTypeName(Type type)
    {
        if (!type.IsGenericType)
            return type.Name;

        var backtick = type.Name.IndexOf('`');
        var name = backtick >= 0 ? type.Name[..backtick] : type.Name;
        var args = string.Join(", ", type.GetGenericArguments().Select(FormatTypeName));
        return $"{name}<{args}>";
    }
}

public sealed record CommandContributionItem(
    CommandDescriptor Descriptor,
    CommandAccessor? Accessor = null,
    Func<IServiceProvider, IServiceProvider>? ServiceProviderSelector = null,
    KeySequence? DefaultKeyBinding = null);

public sealed record ToolWindowContributionItem(
    ToolWindowDescriptor Descriptor,
    Type? ViewModelType,
    Func<IServiceProvider, ViewActivation> ViewFactory);

public sealed record ViewTabContributionItem(
    ViewTabDescriptor Descriptor,
    Type? ViewModelType,
    Func<IServiceProvider, IViewTabContext, ViewActivation> ViewFactory);

public sealed record ContextualToolWindowContributionItem(
    ContextualToolWindowDescriptor Descriptor,
    ExtensionId Owner,
    Type? ViewModelType,
    Func<IServiceProvider, IContextualToolWindow> ViewModelFactory,
    Func<IServiceProvider, IContextualToolWindow, ViewActivation> ViewFactory);

public sealed record SettingContributionItem(
    SettingDefinition Definition);

public sealed record SettingsPageContributionItem(
    SettingsPageDescriptor Descriptor,
    Type? ViewModelType,
    Func<IServiceProvider, ISettingsPageContext, ViewActivation> ViewFactory);

public sealed record DocumentContributionItem(
    RegisteredDocumentModel Model,
    Type DocumentType,
    Type FormatType,
    Type ContentType,
    IDocumentRuntimeAdapter Adapter,
    Func<IServiceProvider, OpenDocumentFactory> Factory);

public sealed record EditorContributionItem(
    RegisteredEditor Editor,
    Type SessionType,
    Func<IServiceProvider, IDocument, IEditorContext, ViewActivation>? SessionFactory = null,
    Func<IServiceProvider, IServiceProvider>? ServiceProviderSelector = null,
    Func<IDocuments, IEditors, ResourceUri, CancellationToken, Task<EditorOpenResult>>? OpenInvoker = null);

public sealed record FileSystemContributionItem(
    FileSystemDescriptor Descriptor,
    ExtensionId Owner,
    Func<IServiceProvider, CancellationToken, Task<IFileSystemAsync>> Factory);

public sealed record UriHandlerContributionItem(
    ExtensionId ExtensionId,
    Func<IServiceProvider, IUriHandler> HandlerFactory);

public sealed record AccountProviderContributionItem(
    AccountProviderDescriptor Descriptor,
    ExtensionId Owner,
    Func<IServiceProvider, IAccountProvider> Factory);

public sealed record ExtensionContributionSet(
    ExtensionId Owner,
    ImmutableArray<CommandContributionItem> Commands,
    ImmutableArray<ToolWindowContributionItem> ToolWindows,
    ImmutableArray<SettingContributionItem> Settings,
    ImmutableArray<SettingsPageContributionItem> SettingsPages,
    ImmutableArray<DocumentContributionItem> Documents,
    ImmutableArray<RegisteredEditorAssociation> Associations,
    ImmutableArray<EditorContributionItem> Editors,
    ImmutableArray<ContributionDiagnosticEntry> Diagnostics,
    ImmutableArray<FileSystemContributionItem> FileSystems = default,
    UriHandlerContributionItem? UriHandler = null,
    ImmutableArray<ViewTabContributionItem> ViewTabs = default,
    ImmutableArray<AccountProviderContributionItem> AccountProviders = default,
    ImmutableArray<ContextualToolWindowContributionItem> ContextualToolWindows = default)
{
    public ImmutableArray<FileSystemContributionItem> FileSystems { get; init; } =
        FileSystems.IsDefault ? [] : FileSystems;

    public ImmutableArray<ViewTabContributionItem> ViewTabs { get; init; } =
        ViewTabs.IsDefault ? [] : ViewTabs;

    public ImmutableArray<AccountProviderContributionItem> AccountProviders { get; init; } =
        AccountProviders.IsDefault ? [] : AccountProviders;

    public ImmutableArray<ContextualToolWindowContributionItem> ContextualToolWindows { get; init; } =
        ContextualToolWindows.IsDefault ? [] : ContextualToolWindows;

    public static ExtensionContributionSet Empty(ExtensionId owner) =>
        new(owner, [], [], [], [], [], [], [], [], [], null, [], []);
}

public sealed class ContributionIndex<TKey, TItem>
    where TKey : notnull
{
    public static ContributionIndex<TKey, TItem> Empty { get; } =
        new([], FrozenDictionary<TKey, TItem>.Empty);

    private ContributionIndex(ImmutableArray<TItem> items, FrozenDictionary<TKey, TItem> byKey)
    {
        Items = items;
        ByKey = byKey;
    }

    public ImmutableArray<TItem> Items { get; }
    public FrozenDictionary<TKey, TItem> ByKey { get; }

    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TItem item) => ByKey.TryGetValue(key, out item);

    public static ContributionIndex<TKey, TItem> Build(
        IEnumerable<TItem> items,
        Func<TItem, TKey> keySelector,
        Func<TItem, TItem, string> duplicateErrorFactory,
        Func<IEnumerable<TItem>, ImmutableArray<TItem>>? order = null)
    {
        var byKey = new Dictionary<TKey, TItem>();
        var list = ImmutableArray.CreateBuilder<TItem>();

        foreach (var item in items)
        {
            var key = keySelector(item);
            if (!byKey.TryAdd(key, item))
                throw new InvalidOperationException(duplicateErrorFactory(byKey[key], item));

            list.Add(item);
        }

        var ordered = order is not null ? order(list) : list.ToImmutable();
        return new ContributionIndex<TKey, TItem>(ordered, byKey.ToFrozenDictionary());
    }
}

public sealed class ContributionSnapshot
{
    public static ContributionSnapshot Empty { get; } = Build(ImmutableDictionary<ExtensionId, ExtensionContributionSet>.Empty);

    private readonly ContributionIndex<ToolWindowId, ToolWindowContributionItem> _toolWindows;
    private readonly ContributionIndex<ViewTabId, ViewTabContributionItem> _viewTabs;
    private readonly ContributionIndex<ContextualToolWindowId, ContextualToolWindowContributionItem> _contextualToolWindows;
    private readonly ContributionIndex<SettingId, SettingContributionItem> _settings;
    private readonly ContributionIndex<SettingsPageId, SettingsPageContributionItem> _settingsPages;
    private readonly ContributionIndex<DocumentModelId, DocumentContributionItem> _documents;
    private readonly ContributionIndex<EditorId, EditorContributionItem> _editors;
    private readonly ImmutableArray<FileSystemContributionItem> _fileSystems;
    private readonly FrozenDictionary<ResourceScheme, ImmutableArray<FileSystemContributionItem>> _fileSystemProvidersByScheme;
    private readonly FrozenDictionary<ResourceScheme, FileSystemContributionItem> _fileSystemsByScheme;
    private readonly ContributionIndex<AccountProviderId, AccountProviderContributionItem> _accountProviders;

    private ContributionSnapshot(
        ImmutableDictionary<ExtensionId, ExtensionContributionSet> byOwner,
        ImmutableArray<CommandDescriptor> commands,
        FrozenDictionary<CommandId, CommandContributionItem> commandsById,
        FrozenDictionary<CommandId, KeySequence> defaultKeyBindings,
        ContributionIndex<ToolWindowId, ToolWindowContributionItem> toolWindows,
        ContributionIndex<ViewTabId, ViewTabContributionItem> viewTabs,
        ContributionIndex<ContextualToolWindowId, ContextualToolWindowContributionItem> contextualToolWindows,
        ContributionIndex<SettingId, SettingContributionItem> settings,
        ContributionIndex<SettingsPageId, SettingsPageContributionItem> settingsPages,
        ContributionIndex<DocumentModelId, DocumentContributionItem> documents,
        ImmutableArray<RegisteredEditorAssociation> associations,
        ContributionIndex<EditorId, EditorContributionItem> editors,
        ImmutableArray<FileSystemContributionItem> fileSystems,
        FrozenDictionary<ResourceScheme, ImmutableArray<FileSystemContributionItem>> fileSystemProvidersByScheme,
        FrozenDictionary<ResourceScheme, FileSystemContributionItem> fileSystemsByScheme,
        FrozenDictionary<ExtensionId, UriHandlerContributionItem> uriHandlersByExtension,
        ContributionIndex<AccountProviderId, AccountProviderContributionItem> accountProviders,
        ImmutableArray<ContributionDiagnosticEntry> diagnostics,
        ImmutableArray<string> diagnosticSources)
    {
        ByOwner = byOwner;
        Commands = commands;
        CommandsById = commandsById;
        DefaultKeyBindings = defaultKeyBindings;
        _toolWindows = toolWindows;
        _viewTabs = viewTabs;
        _contextualToolWindows = contextualToolWindows;
        _settings = settings;
        SettingDefinitions = [.. settings.Items.Select(static s => s.Definition)];
        _settingsPages = settingsPages;
        SettingsPages = [.. settingsPages.Items.Select(static p => p.Descriptor)];
        _documents = documents;
        Associations = associations;
        _editors = editors;
        RegisteredEditors = [.. editors.Items.Select(static e => e.Editor)];
        _fileSystems = fileSystems;
        _fileSystemProvidersByScheme = fileSystemProvidersByScheme;
        _fileSystemsByScheme = fileSystemsByScheme;
        UriHandlersByExtension = uriHandlersByExtension;
        _accountProviders = accountProviders;
        Diagnostics = diagnostics;
        DiagnosticSources = diagnosticSources;
    }

    public ImmutableDictionary<ExtensionId, ExtensionContributionSet> ByOwner { get; }
    public ImmutableArray<CommandDescriptor> Commands { get; }
    public FrozenDictionary<CommandId, CommandContributionItem> CommandsById { get; }
    public FrozenDictionary<CommandId, KeySequence> DefaultKeyBindings { get; }
    public ImmutableArray<ToolWindowContributionItem> ToolWindows => _toolWindows.Items;
    public FrozenDictionary<ToolWindowId, ToolWindowContributionItem> ToolWindowsById => _toolWindows.ByKey;
    public ImmutableArray<ViewTabContributionItem> ViewTabs => _viewTabs.Items;
    public FrozenDictionary<ViewTabId, ViewTabContributionItem> ViewTabsById => _viewTabs.ByKey;
    public ImmutableArray<ContextualToolWindowContributionItem> ContextualToolWindows => _contextualToolWindows.Items;
    public FrozenDictionary<ContextualToolWindowId, ContextualToolWindowContributionItem> ContextualToolWindowsById => _contextualToolWindows.ByKey;
    public ImmutableArray<SettingContributionItem> Settings => _settings.Items;
    public ImmutableArray<SettingDefinition> SettingDefinitions { get; }
    public FrozenDictionary<SettingId, SettingContributionItem> SettingsById => _settings.ByKey;
    public ImmutableArray<SettingsPageContributionItem> SettingsPageItems => _settingsPages.Items;
    public ImmutableArray<SettingsPageDescriptor> SettingsPages { get; }
    public FrozenDictionary<SettingsPageId, SettingsPageContributionItem> SettingsPagesById => _settingsPages.ByKey;
    public ImmutableArray<DocumentContributionItem> Documents => _documents.Items;
    public FrozenDictionary<DocumentModelId, DocumentContributionItem> DocumentsByModelId => _documents.ByKey;
    public ImmutableArray<RegisteredEditorAssociation> Associations { get; }
    public ImmutableArray<EditorContributionItem> Editors => _editors.Items;
    public ImmutableArray<RegisteredEditor> RegisteredEditors { get; }
    public FrozenDictionary<EditorId, EditorContributionItem> EditorsById => _editors.ByKey;
    public ImmutableArray<FileSystemContributionItem> FileSystems => _fileSystems;
    public FrozenDictionary<ResourceScheme, FileSystemContributionItem> FileSystemsByScheme => _fileSystemsByScheme;
    public FrozenDictionary<ResourceScheme, ImmutableArray<FileSystemContributionItem>> FileSystemProvidersByScheme => _fileSystemProvidersByScheme;
    public FrozenDictionary<ExtensionId, UriHandlerContributionItem> UriHandlersByExtension { get; }
    public ImmutableArray<AccountProviderContributionItem> AccountProviders => _accountProviders.Items;
    public FrozenDictionary<AccountProviderId, AccountProviderContributionItem> AccountProvidersById => _accountProviders.ByKey;
    public ImmutableArray<ContributionDiagnosticEntry> Diagnostics { get; }
    public ImmutableArray<string> DiagnosticSources { get; }

    public bool TryGetCommand(CommandId id, [NotNullWhen(true)] out CommandContributionItem? item) =>
        CommandsById.TryGetValue(id, out item);

    public bool TryGetToolWindow(ToolWindowId id, [NotNullWhen(true)] out ToolWindowContributionItem? item) =>
        _toolWindows.TryGet(id, out item);

    public bool TryGetContextualToolWindow(ContextualToolWindowId id, [NotNullWhen(true)] out ContextualToolWindowContributionItem? item) =>
        _contextualToolWindows.TryGet(id, out item);

    public bool TryGetToolWindowByViewModel(Type viewModelType, [NotNullWhen(true)] out ToolWindowContributionItem? item)
    {
        foreach (var tw in _toolWindows.Items)
        {
            if (tw.ViewModelType == viewModelType)
            {
                item = tw;
                return true;
            }
        }

        item = null;
        return false;
    }

    public bool TryGetViewTab(ViewTabId id, [NotNullWhen(true)] out ViewTabContributionItem? item) =>
        _viewTabs.TryGet(id, out item);

    public bool TryGetViewTabByViewModel(Type viewModelType, [NotNullWhen(true)] out ViewTabContributionItem? item)
    {
        foreach (var vt in _viewTabs.Items)
        {
            if (vt.ViewModelType == viewModelType)
            {
                item = vt;
                return true;
            }
        }

        item = null;
        return false;
    }

    public bool TryGetSetting(SettingId id, [NotNullWhen(true)] out SettingContributionItem? item) =>
        _settings.TryGet(id, out item);

    public bool TryGetSettingsPage(SettingsPageId id, [NotNullWhen(true)] out SettingsPageContributionItem? item) =>
        _settingsPages.TryGet(id, out item);

    public bool TryGetDocument(DocumentModelId modelId, [NotNullWhen(true)] out DocumentContributionItem? item) =>
        _documents.TryGet(modelId, out item);

    public bool TryGetDocumentByType(Type documentType, [NotNullWhen(true)] out DocumentContributionItem? item)
    {
        foreach (var doc in _documents.Items)
        {
            if (doc.DocumentType == documentType)
            {
                item = doc;
                return true;
            }
        }

        item = null;
        return false;
    }

    public bool TryGetEditor(EditorId id, [NotNullWhen(true)] out EditorContributionItem? item) =>
        _editors.TryGet(id, out item);

    public bool TryGetEditorBySession(Type sessionType, [NotNullWhen(true)] out EditorContributionItem? item)
    {
        foreach (var ed in _editors.Items)
        {
            if (ed.SessionType == sessionType)
            {
                item = ed;
                return true;
            }
        }

        item = null;
        return false;
    }

    public bool TryGetFileSystem(ResourceScheme scheme, [NotNullWhen(true)] out FileSystemContributionItem? item) =>
        _fileSystemsByScheme.TryGetValue(scheme, out item);

    public bool TryGetUriHandler(ExtensionId extensionId, [NotNullWhen(true)] out UriHandlerContributionItem? item) =>
        UriHandlersByExtension.TryGetValue(extensionId, out item);

    public bool TryGetAccountProvider(AccountProviderId id, [NotNullWhen(true)] out AccountProviderContributionItem? item) =>
        _accountProviders.TryGet(id, out item);

    public OpenDocumentFactory? TryCreateOpenDocumentFactory(
        DocumentModelId modelId,
        IServiceProvider services) =>
        _documents.TryGet(modelId, out var item)
            ? item.Factory(services)
            : null;

    internal static ContributionSnapshot Build(ImmutableDictionary<ExtensionId, ExtensionContributionSet> byOwner)
    {
        var orderedSets = byOwner
            .OrderBy(static kv => kv.Key == HostContract.WorkbenchOwner ? 0 : 1)
            .ThenBy(static kv => kv.Key.Value, StringComparer.Ordinal)
            .ToArray();

        var commandsById = ImmutableDictionary.CreateBuilder<CommandId, CommandContributionItem>();
        var commandOwners = new Dictionary<CommandId, ExtensionId>();
        var defaultKeyBindings = ImmutableDictionary.CreateBuilder<CommandId, KeySequence>();
        var claimsByScope = new Dictionary<CommandScope, ScopeBindingClaims>();
        var associationsList = ImmutableArray.CreateBuilder<RegisteredEditorAssociation>();
        var uriHandlersByExtension = ImmutableDictionary.CreateBuilder<ExtensionId, UriHandlerContributionItem>();
        var diagnosticsList = ImmutableArray.CreateBuilder<ContributionDiagnosticEntry>();

        foreach (var (owner, set) in orderedSets)
        {
            foreach (var cmd in set.Commands)
            {
                if (!commandsById.TryAdd(cmd.Descriptor.Id, cmd))
                {
                    throw new InvalidOperationException(
                        $"Duplicate command ID '{cmd.Descriptor.Id}' contributed by '{commandOwners[cmd.Descriptor.Id]}' and '{owner}'.");
                }

                commandOwners[cmd.Descriptor.Id] = owner;

                KeySequence? candidateSeq = cmd.DefaultKeyBinding;
                if (candidateSeq is null &&
                    cmd.Descriptor.KeyBindings.Length > 0 &&
                    KeySequence.TryParse(cmd.Descriptor.KeyBindings[0], out var entrySeq))
                {
                    candidateSeq = entrySeq;
                }

                if (candidateSeq is { IsValid: true } seq)
                {
                    var scope = cmd.Descriptor.Scope;
                    if (!claimsByScope.TryGetValue(scope, out var scopeClaims))
                    {
                        scopeClaims = new ScopeBindingClaims();
                        claimsByScope[scope] = scopeClaims;
                    }

                    if (TryClaimDefaultBinding(seq, scopeClaims.Sequences, scopeClaims.SingleChords, scopeClaims.Prefixes))
                        defaultKeyBindings[cmd.Descriptor.Id] = seq;
                }
            }

            associationsList.AddRange(set.Associations);

            if (set.UriHandler is { } uriHandler && !uriHandlersByExtension.TryAdd(owner, uriHandler))
                throw new InvalidOperationException($"Duplicate URI handler contributed by '{owner}'.");

            diagnosticsList.AddRange(set.Diagnostics);
        }

        var toolWindows = ContributionIndex<ToolWindowId, ToolWindowContributionItem>.Build(
            orderedSets.SelectMany(static kv => kv.Value.ToolWindows),
            static tw => tw.Descriptor.Id,
            static (_, tw) => $"Duplicate tool window ID '{tw.Descriptor.Id}'.",
            static items => [.. items.OrderBy(static t => t.Descriptor.Order).ThenBy(static t => t.Descriptor.Id.Value, StringComparer.Ordinal)]);

        var viewTabs = ContributionIndex<ViewTabId, ViewTabContributionItem>.Build(
            orderedSets.SelectMany(static kv => kv.Value.ViewTabs),
            static vt => vt.Descriptor.Id,
            static (_, vt) => $"Duplicate view tab ID '{vt.Descriptor.Id}'.");

        var contextualToolWindows = ContributionIndex<ContextualToolWindowId, ContextualToolWindowContributionItem>.Build(
            orderedSets.SelectMany(static kv => kv.Value.ContextualToolWindows),
            static tab => tab.Descriptor.Id,
            static (_, tab) => $"Duplicate contextual tools ID '{tab.Descriptor.Id}'.",
            static items => [.. items
                .OrderBy(static t => t.Descriptor.Order)
                .ThenBy(static t => t.Descriptor.Id.Value, StringComparer.Ordinal)]);

        var settings = ContributionIndex<SettingId, SettingContributionItem>.Build(
            orderedSets.SelectMany(static kv => kv.Value.Settings),
            static s => s.Definition.Id,
            static (existing, incoming) =>
                $"Duplicate setting '{incoming.Definition.Id}' in '{existing.Definition.Id.Owner}' and '{incoming.Definition.Id.Owner}'.",
            static items => [.. items.OrderBy(static s => s.Definition.Id.Value, StringComparer.Ordinal)]);

        var settingsPages = ContributionIndex<SettingsPageId, SettingsPageContributionItem>.Build(
            orderedSets.SelectMany(static kv => kv.Value.SettingsPages),
            static p => p.Descriptor.Id,
            static (_, p) => $"Duplicate settings page ID '{p.Descriptor.Id}'.");

        var documents = ContributionIndex<DocumentModelId, DocumentContributionItem>.Build(
            orderedSets.SelectMany(static kv => kv.Value.Documents),
            static d => d.Model.ModelId,
            static (existing, incoming) =>
                $"Duplicate document model '{incoming.Model.ModelId}' registered by '{existing.Model.Origin.Owner}' and '{incoming.Model.Origin.Owner}'.");

        var editors = ContributionIndex<EditorId, EditorContributionItem>.Build(
            orderedSets.SelectMany(static kv => kv.Value.Editors),
            static e => e.Editor.EditorId,
            static (existing, incoming) =>
                $"Duplicate editor ID '{incoming.Editor.EditorId}' registered by '{existing.Editor.Origin.Owner}' and '{incoming.Editor.Origin.Owner}'.");

        var allFileSystems = orderedSets.SelectMany(static kv => kv.Value.FileSystems).ToImmutableArray();
        var fileSystemProvidersByScheme = allFileSystems
            .GroupBy(static fs => fs.Descriptor.Scheme)
            .ToFrozenDictionary(
                static g => g.Key,
                static g => g.OrderBy(static fs => fs.Owner.Value, StringComparer.Ordinal).ToImmutableArray());
        var fileSystemsByScheme = fileSystemProvidersByScheme
            .ToFrozenDictionary(static kv => kv.Key, static kv => kv.Value[0]);

        var accountProviders = ContributionIndex<AccountProviderId, AccountProviderContributionItem>.Build(
            orderedSets.SelectMany(static kv => kv.Value.AccountProviders),
            static ap => ap.Descriptor.Id,
            static (_, ap) => $"Duplicate account provider ID '{ap.Descriptor.Id}'.",
            static items => [.. items.OrderBy(static ap => ap.Descriptor.Id.Value, StringComparer.Ordinal)]);

        var orderedCommands = commandsById.Values
            .Select(static c => c.Descriptor)
            .OrderBy(static d => d.Order)
            .ThenBy(static d => d.Id.Value, StringComparer.Ordinal)
            .ToImmutableArray();

        var orderedDiagnostics = diagnosticsList.ToImmutable();
        var diagnosticSources = orderedDiagnostics
            .Select(static entry => entry.SourceLabel)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static source => string.Equals(source, ContributionDiagnosticEntry.HostSourceKey, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(static source => source, StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();

        return new ContributionSnapshot(
            byOwner,
            orderedCommands,
            commandsById.ToFrozenDictionary(),
            defaultKeyBindings.ToFrozenDictionary(),
            toolWindows,
            viewTabs,
            contextualToolWindows,
            settings,
            settingsPages,
            documents,
            associationsList.ToImmutable(),
            editors,
            allFileSystems,
            fileSystemProvidersByScheme,
            fileSystemsByScheme,
            uriHandlersByExtension.ToFrozenDictionary(),
            accountProviders,
            orderedDiagnostics,
            diagnosticSources);
    }

    private static bool TryClaimDefaultBinding(
        KeySequence seq,
        HashSet<KeySequence> sequences,
        HashSet<KeyChord> singleChords,
        HashSet<KeyChord> prefixes)
    {
        if (sequences.Contains(seq))
            return false;

        if (!seq.Second.HasValue)
        {
            if (prefixes.Contains(seq.First))
                return false;

            sequences.Add(seq);
            singleChords.Add(seq.First);
            return true;
        }

        if (singleChords.Contains(seq.First))
            return false;

        sequences.Add(seq);
        prefixes.Add(seq.First);
        return true;
    }

    private sealed class ScopeBindingClaims
    {
        public HashSet<KeySequence> Sequences { get; } = [];
        public HashSet<KeyChord> SingleChords { get; } = [];
        public HashSet<KeyChord> Prefixes { get; } = [];
    }
}

public sealed class ContributionRegistry(IServiceProvider? hostServices = null) : IDisposable
{
    private readonly StateStore<ContributionSnapshot> _store = new(ContributionSnapshot.Empty);

    public ContributionSnapshot Current => _store.Current;
    public ReadOnlyReactiveProperty<ContributionSnapshot> Snapshot => _store.State;

    public T Activate<T>(Func<IServiceProvider, T> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return factory(hostServices!);
    }

    public T Activate<TArg, T>(Func<IServiceProvider, TArg, T> factory, TArg arg)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return factory(hostServices!, arg);
    }

    public OpenDocumentFactory? TryCreateOpenDocumentFactory(DocumentModelId modelId) =>
        Current.TryCreateOpenDocumentFactory(modelId, hostServices!);

    public IDisposable Subscribe(Action<ContributionSnapshot> onChanged, bool emitCurrent = true) =>
        _store.Subscribe(onChanged, emitCurrent);

    public ContributionSnapshot Mount(ExtensionId owner, ExtensionContributionSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        if (set.Owner != owner)
            set = set with { Owner = owner };

        return _store.Update(current =>
            ContributionSnapshot.Build(current.ByOwner.SetItem(owner, set)));
    }

    public ContributionSnapshot MountAll(IEnumerable<ExtensionContributionSet> sets)
    {
        ArgumentNullException.ThrowIfNull(sets);
        return _store.Update(current =>
        {
            var builder = current.ByOwner.ToBuilder();
            foreach (var set in sets)
                builder[set.Owner] = set;
            return ContributionSnapshot.Build(builder.ToImmutable());
        });
    }

    public ContributionSnapshot Unmount(ExtensionId owner) =>
        _store.Update(current =>
            current.ByOwner.ContainsKey(owner)
                ? ContributionSnapshot.Build(current.ByOwner.Remove(owner))
                : current);

    public void Dispose() => _store.Dispose();
}
