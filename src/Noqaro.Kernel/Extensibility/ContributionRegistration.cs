using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Kernel.Commands;
using Noqaro.Kernel.Documents;
using Noqaro.Kernel.FileSystem;
using Noqaro.Kernel.Messaging;
using Noqaro.Kernel.Workspaces;

using Zio;

namespace Noqaro.Kernel.Extensibility;

public sealed record DocumentRegistrationMetadata(
    ScopedLocalizationKey DisplayName,
    Type DocumentType,
    Type FormatType,
    Type ContentType,
    ContributionOrigin Origin,
    bool CanCreateNew = false);

public sealed class ContributionSetCollector
{
    private readonly Dictionary<ExtensionId, OwnerBucket> _buckets = [];

    public void AddCommand(ExtensionId owner, CommandContributionItem item) => Bucket(owner).Commands.Add(item);
    public void AddToolWindow(ExtensionId owner, ToolWindowContributionItem item) => Bucket(owner).ToolWindows.Add(item);
    public void AddViewTab(ExtensionId owner, ViewTabContributionItem item) => Bucket(owner).ViewTabs.Add(item);
    public void AddContextualToolWindow(ExtensionId owner, ContextualToolWindowContributionItem item) => Bucket(owner).ContextualToolWindows.Add(item);
    public void AddSetting(ExtensionId owner, SettingContributionItem item) => Bucket(owner).Settings.Add(item);
    public void AddSettingsPage(ExtensionId owner, SettingsPageContributionItem item) => Bucket(owner).SettingsPages.Add(item);
    public void AddDocument(ExtensionId owner, DocumentContributionItem item) => Bucket(owner).Documents.Add(item);
    public void AddAssociation(ExtensionId owner, RegisteredEditorAssociation item) => Bucket(owner).Associations.Add(item);
    public void AddEditor(ExtensionId owner, EditorContributionItem item) => Bucket(owner).Editors.Add(item);
    public void AddFileSystem(ExtensionId owner, FileSystemContributionItem item) => Bucket(owner).FileSystems.Add(item);
    public void AddAccountProvider(ExtensionId owner, AccountProviderContributionItem item) => Bucket(owner).AccountProviders.Add(item);
    public void AddDiagnostic(ExtensionId owner, ContributionDiagnosticEntry item) => Bucket(owner).Diagnostics.Add(item);
    public UriHandlerContributionItem? GetUriHandler(ExtensionId owner) => Bucket(owner).UriHandler;
    public void SetUriHandler(ExtensionId owner, UriHandlerContributionItem item) => Bucket(owner).UriHandler = item;

    public ImmutableArray<ExtensionContributionSet> BuildAll() =>
        [.. _buckets.Select(kv => BuildSet(kv.Key, kv.Value))];

    public ExtensionContributionSet BuildForOwner(ExtensionId owner) =>
        _buckets.TryGetValue(owner, out var bucket)
            ? BuildSet(owner, bucket)
            : ExtensionContributionSet.Empty(owner);

    private static ExtensionContributionSet BuildSet(ExtensionId owner, OwnerBucket b) =>
        new(
            owner,
            [.. b.Commands],
            [.. b.ToolWindows],
            [.. b.Settings],
            [.. b.SettingsPages],
            [.. b.Documents],
            [.. b.Associations],
            [.. b.Editors],
            [.. b.Diagnostics],
            [.. b.FileSystems],
            b.UriHandler,
            [.. b.ViewTabs],
            [.. b.AccountProviders],
            [.. b.ContextualToolWindows]);

    private OwnerBucket Bucket(ExtensionId owner)
    {
        if (!_buckets.TryGetValue(owner, out var bucket))
        {
            bucket = new OwnerBucket();
            _buckets[owner] = bucket;
        }

        return bucket;
    }

    private sealed class OwnerBucket
    {
        public List<CommandContributionItem> Commands { get; } = [];
        public List<ToolWindowContributionItem> ToolWindows { get; } = [];
        public List<ViewTabContributionItem> ViewTabs { get; } = [];
        public List<ContextualToolWindowContributionItem> ContextualToolWindows { get; } = [];
        public List<SettingContributionItem> Settings { get; } = [];
        public List<SettingsPageContributionItem> SettingsPages { get; } = [];
        public List<DocumentContributionItem> Documents { get; } = [];
        public List<RegisteredEditorAssociation> Associations { get; } = [];
        public List<EditorContributionItem> Editors { get; } = [];
        public List<FileSystemContributionItem> FileSystems { get; } = [];
        public List<AccountProviderContributionItem> AccountProviders { get; } = [];
        public List<ContributionDiagnosticEntry> Diagnostics { get; } = [];
        public UriHandlerContributionItem? UriHandler { get; set; }
    }
}

public static class ContributionRegistration
{
    private sealed record ModuleCacheEntry(LoadedExtensionModule? Module);
    private static readonly ConditionalWeakTable<Assembly, ModuleCacheEntry> ModuleCache = new();

    public static ExtensionId ResolveOwnerId(Assembly assembly) =>
        TryGetModule(assembly) is { } module ? module.Manifest.Id : HostContract.WorkbenchOwner;

    public static LoadedExtensionModule? TryGetModule(Assembly assembly) =>
        ModuleCache.GetValue(assembly, static asm =>
            new ModuleCacheEntry(ExtensionModuleLoader.TryBuild(asm))).Module;

    public static object ActivateContribution(
        IServiceProvider services,
        Type implementationType,
        Func<IServiceProvider, object> factory) =>
        services.GetService(implementationType) ?? factory(services);

    public static ExtensionContributions ExtractContributedIds(IEnumerable<Assembly> assemblies)
    {
        var commands = ImmutableArray.CreateBuilder<CommandDescriptor>();
        var toolWindows = ImmutableArray.CreateBuilder<ToolWindowDescriptor>();
        var viewTabs = ImmutableArray.CreateBuilder<ViewTabDescriptor>();
        var contextualToolWindows = ImmutableArray.CreateBuilder<ContextualToolWindowDescriptor>();
        var editors = ImmutableArray.CreateBuilder<EditorDescriptor>();
        var documents = ImmutableArray.CreateBuilder<DocumentModelDescriptor>();
        var associations = ImmutableArray.CreateBuilder<DocumentAssociationDescriptor>();
        var fileSystems = ImmutableArray.CreateBuilder<FileSystemDescriptor>();
        var settings = ImmutableArray.CreateBuilder<SettingDescriptor>();
        var pages = ImmutableArray.CreateBuilder<SettingsPageDescriptor>();
        var accountProviders = ImmutableArray.CreateBuilder<AccountProviderDescriptor>();
        var brokeredServices = ImmutableArray.CreateBuilder<BrokeredServiceSummary>();
        var hasUriHandler = false;

        foreach (var assembly in assemblies)
        {
            if (TryGetModule(assembly) is not { } module)
                continue;

            var c = module.Contributions;
            commands.AddRange(c.Commands);
            toolWindows.AddRange(c.ToolWindows);
            viewTabs.AddRange(c.ViewTabs);
            contextualToolWindows.AddRange(c.ContextualToolWindows);
            editors.AddRange(c.Editors);
            documents.AddRange(c.Documents);
            associations.AddRange(c.Associations);
            fileSystems.AddRange(c.FileSystems);
            settings.AddRange(c.Settings);
            pages.AddRange(c.SettingsPages);
            accountProviders.AddRange(c.AccountProviders);
            brokeredServices.AddRange(c.BrokeredServices);
            hasUriHandler |= c.HasUriHandler;
        }

        return new ExtensionContributions(
            [.. commands.DistinctBy(static entry => entry.Id)],
            [.. toolWindows.DistinctBy(static entry => entry.Id)],
            [.. editors.DistinctBy(static entry => entry.Id)],
            [.. documents.DistinctBy(static entry => entry.Id)],
            [.. associations.Distinct()],
            [.. fileSystems.DistinctBy(static entry => entry.Scheme)],
            [.. settings.DistinctBy(static setting => setting.Id)],
            [.. pages.DistinctBy(static entry => entry.Id)],
            hasUriHandler,
            ViewTabs: [.. viewTabs.DistinctBy(static entry => entry.Id)],
            AccountProviders: [.. accountProviders.DistinctBy(static entry => entry.Id)],
            ContextualToolWindows: [.. contextualToolWindows.DistinctBy(static entry => entry.Id)],
            BrokeredServices: [.. brokeredServices.DistinctBy(static entry => entry.Id)]);
    }

    public static ImmutableArray<ExtensionContributionSet> ConfigureAndBuildHostSets(
        IServiceCollection services,
        IEnumerable<Assembly> assemblies,
        Assembly builtInAssembly,
        string uriScheme)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uriScheme);
        var collector = new ContributionSetCollector();
        var commandIds = new HashSet<CommandId>();
        var editorIds = new HashSet<EditorId>();
        var toolWindowIds = new HashSet<ToolWindowId>();
        var viewTabIds = new HashSet<ViewTabId>();
        var contextualToolWindowIds = new HashSet<ContextualToolWindowId>();
        var accountProviderIds = new HashSet<AccountProviderId>();

        var modules = assemblies
            .Select(asm => (Assembly: asm, Module: TryGetModule(asm)))
            .Where(static x => x.Module is not null)
            .Select(static x => (x.Assembly, Module: x.Module!))
            .ToArray();

        foreach (var (assembly, module) in modules)
        {
            module.Configure(services);
            var moduleDocuments = new Dictionary<DocumentModelId, DocumentRegistrationMetadata>();
            RegisterModuleDocuments(collector, assembly, module, static sp => sp, builtInAssembly, moduleDocuments);
            RegisterModuleNonDocuments(
                collector,
                assembly,
                module,
                static sp => sp,
                builtInAssembly,
                moduleDocuments,
                commandIds,
                editorIds,
                toolWindowIds,
                viewTabIds,
                contextualToolWindowIds,
                accountProviderIds,
                uriScheme);
        }

        return collector.BuildAll();
    }

    public static void AddContributions(
        IServiceCollection services,
        IEnumerable<Assembly> assemblies,
        Assembly builtInAssembly,
        string uriScheme)
    {
        var initialSets = ConfigureAndBuildHostSets(services, assemblies, builtInAssembly, uriScheme);
        services.AddSingleton(sp =>
        {
            var registry = new ContributionRegistry(sp);
            registry.MountAll(initialSets);
            return registry;
        });
    }

    public static ExtensionContributionSet BuildExtensionContributionSet(
        Assembly assembly,
        LoadedExtensionModule module,
        IServiceProvider extensionServices,
        ContributionSnapshot existingSnapshot,
        Assembly builtInAssembly,
        string uriScheme)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uriScheme);
        var collector = new ContributionSetCollector();
        var documents = new Dictionary<DocumentModelId, DocumentRegistrationMetadata>();

        var commandIds = new HashSet<CommandId>(existingSnapshot.CommandsById.Keys);
        var editorIds = new HashSet<EditorId>(existingSnapshot.EditorsById.Keys);
        var toolWindowIds = new HashSet<ToolWindowId>(existingSnapshot.ToolWindowsById.Keys);
        var viewTabIds = new HashSet<ViewTabId>(existingSnapshot.ViewTabsById.Keys);
        var contextualToolWindowIds = new HashSet<ContextualToolWindowId>(existingSnapshot.ContextualToolWindowsById.Keys);
        var accountProviderIds = new HashSet<AccountProviderId>(existingSnapshot.AccountProvidersById.Keys);

        Func<IServiceProvider, IServiceProvider> useExtensionProvider = _ => extensionServices;
        RegisterModuleDocuments(collector, assembly, module, useExtensionProvider, builtInAssembly, documents);
        RegisterModuleNonDocuments(
            collector,
            assembly,
            module,
            useExtensionProvider,
            builtInAssembly,
            documents,
            commandIds,
            editorIds,
            toolWindowIds,
            viewTabIds,
            contextualToolWindowIds,
            accountProviderIds,
            uriScheme);

        return collector.BuildForOwner(module.Manifest.Id);
    }

    private static void RegisterModuleDocuments(
        ContributionSetCollector collector,
        Assembly assembly,
        LoadedExtensionModule module,
        Func<IServiceProvider, IServiceProvider> selectContributionProvider,
        Assembly builtInAssembly,
        Dictionary<DocumentModelId, DocumentRegistrationMetadata> documents)
    {
        var manifest = module.Manifest;
        var ownerId = manifest.Id;
        var origin = assembly == builtInAssembly
            ? ContributionOrigin.BuiltIn(ownerId)
            : ContributionOrigin.Extension(ownerId, manifest.DisplayName);

        foreach (var doc in module.Documents)
        {
            var canCreateNew = doc.Adapter.CanCreateNew;
            var docDisplayName = new ScopedLocalizationKey(ownerId, doc.DisplayName);
            var registration = new DocumentRegistrationMetadata(
                docDisplayName,
                doc.DocumentType,
                doc.FormatType,
                doc.ContentType,
                origin,
                canCreateNew);
            if (!documents.TryAdd(doc.Id, registration))
                throw new InvalidOperationException($"Duplicate document model '{doc.Id}'.");

            var model = new RegisteredDocumentModel(doc.Id, docDisplayName, origin, canCreateNew);

            OpenDocumentFactory CreateDocumentFactory(IServiceProvider hostServices)
            {
                var extProvider = selectContributionProvider(hostServices);
                var storage = hostServices.GetRequiredService<ResourceStorage>();
                var accessPolicy = hostServices.GetService<WorkspaceAccessPolicy>();
                var ui = hostServices.GetService<IUiDispatcher>();
                var localization = hostServices.GetService<ILocalization>();
                return new OpenDocumentFactory(
                    doc.Adapter,
                    extProvider,
                    storage,
                    docDisplayName,
                    accessPolicy,
                    ui,
                    localization);
            }

            collector.AddDocument(ownerId, new DocumentContributionItem(
                model,
                doc.DocumentType,
                doc.FormatType,
                doc.ContentType,
                doc.Adapter,
                CreateDocumentFactory));

            collector.AddDiagnostic(ownerId, ContributionDiagnostics.Create(
                ContributionKind.Document,
                doc.Id.Value,
                docDisplayName,
                [doc.Id.Value],
                assembly,
                builtInAssembly,
                doc.DocumentType.FullName ?? doc.DocumentType.Name,
                $"IDocument<{ContributionDiagnostics.FormatTypeName(doc.ContentType)}>",
                [
                    new ContributionDetailProperty("Model ID", doc.Id.Value),
                    new ContributionDetailProperty("Display Name", docDisplayName),
                    new ContributionDetailProperty("Document Type", ContributionDiagnostics.FormatTypeName(doc.DocumentType)),
                    new ContributionDetailProperty("Format Type", ContributionDiagnostics.FormatTypeName(doc.FormatType)),
                    new ContributionDetailProperty("Content Type", ContributionDiagnostics.FormatTypeName(doc.ContentType))
                ]));
        }
    }

    private static void RegisterModuleNonDocuments(
        ContributionSetCollector collector,
        Assembly assembly,
        LoadedExtensionModule module,
        Func<IServiceProvider, IServiceProvider> selectContributionProvider,
        Assembly builtInAssembly,
        Dictionary<DocumentModelId, DocumentRegistrationMetadata> documents,
        HashSet<CommandId> commandIds,
        HashSet<EditorId> editorIds,
        HashSet<ToolWindowId> toolWindowIds,
        HashSet<ViewTabId> viewTabIds,
        HashSet<ContextualToolWindowId> contextualToolWindowIds,
        HashSet<AccountProviderId> accountProviderIds,
        string uriScheme)
    {
        var manifest = module.Manifest;
        var ownerId = manifest.Id;
        var implName = $"{assembly.GetName().Name ?? "Host"} (Module Export)";

        foreach (var definition in module.Settings)
        {
            var settingOwner = definition.Id.Owner;
            collector.AddSetting(settingOwner, new SettingContributionItem(definition));

            var valueType = definition.GetType().GetGenericArguments()[0];
            collector.AddDiagnostic(settingOwner, ContributionDiagnostics.Create(
                ContributionKind.Setting,
                definition.Id.Value,
                definition.Id.LocalName,
                [ContributionDiagnostics.FormatTypeName(valueType)],
                assembly,
                builtInAssembly,
                implName,
                $"Setting<{ContributionDiagnostics.FormatTypeName(valueType)}>",
                [
                    new ContributionDetailProperty("Setting ID", definition.Id.Value),
                    new ContributionDetailProperty("Value Type", ContributionDiagnostics.FormatTypeName(valueType)),
                    new ContributionDetailProperty("Default Value", definition.UntypedDefaultValue.ToString() ?? "null")
                ]));
        }

        foreach (var p in module.SettingsPages)
        {
            var pageOwner = p.Id.Owner;
            var pageTitle = new ScopedLocalizationKey(pageOwner, p.Title);
            var pageDesc = new ScopedLocalizationKey(pageOwner, p.Description);
            var page = new SettingsPageDescriptor(p.Id, pageTitle, pageDesc, p.Layout, p.Order);
            Func<IServiceProvider, ISettingsPageContext, ViewActivation> factory =
                (sp, context) => p.Factory(selectContributionProvider(sp), context);
            var item = new SettingsPageContributionItem(page, p.ViewModelType, ViewFactory: factory);

            collector.AddSettingsPage(pageOwner, item);
            collector.AddDiagnostic(pageOwner, ContributionDiagnostics.Create(
                ContributionKind.SettingsPage,
                page.Id.Value,
                page.Title,
                [page.Description.ToString()],
                assembly,
                builtInAssembly,
                p.ViewModelType.FullName ?? p.ViewModelType.Name,
                p.ViewType.Name,
                [
                    new ContributionDetailProperty("Page ID", page.Id.Value),
                    new ContributionDetailProperty("Title", page.Title),
                    new ContributionDetailProperty("Description", page.Description)
                ]));
        }

        foreach (var cmd in module.Commands)
            RegisterCommand(collector, ownerId, assembly, cmd, selectContributionProvider, commandIds, builtInAssembly);

        var origin = assembly == builtInAssembly
            ? ContributionOrigin.BuiltIn(ownerId)
            : ContributionOrigin.Extension(ownerId, manifest.DisplayName);

        foreach (var ed in module.Editors)
        {
            RegisterEditor(collector, ownerId, origin, assembly, ed, documents, editorIds, selectContributionProvider, builtInAssembly);

            foreach (var pattern in ed.FileAssociations)
            {
                if (!DocumentGlob.IsValid(pattern))
                    throw new InvalidOperationException($"Invalid file association pattern '{pattern}' on '{ed.SessionType.FullName}'.");

                var association = new RegisteredEditorAssociation(ed.Id, pattern, origin);
                var editorDisplayName = new ScopedLocalizationKey(ownerId, ed.DisplayName);
                collector.AddAssociation(ownerId, association);
                collector.AddDiagnostic(ownerId, ContributionDiagnostics.Create(
                    ContributionKind.DocumentAssociation,
                    $"{association.Pattern} -> {ed.Id.Value}",
                    association.Pattern,
                    [ed.Id.Value],
                    assembly,
                    builtInAssembly,
                    ed.SessionType.FullName ?? ed.SessionType.Name,
                    "FileAssociation",
                    [
                        new ContributionDetailProperty("Pattern", association.Pattern),
                        new ContributionDetailProperty("Editor", ed.Id.Value),
                        new ContributionDetailProperty("Display Name", editorDisplayName)
                    ]));
            }
        }

        foreach (var tw in module.ToolWindows)
        {
            Func<IServiceProvider, ViewActivation> factory = sp => tw.Factory(selectContributionProvider(sp));
            RegisterToolWindow(collector, ownerId, assembly, tw, toolWindowIds, factory, builtInAssembly);
        }

        foreach (var vt in module.ViewTabs)
        {
            if (!viewTabIds.Add(vt.Id))
                throw new InvalidOperationException($"Duplicate view tab ID '{vt.Id}'.");

            var vtTitle = new ScopedLocalizationKey(ownerId, vt.Title);
            var descriptor = new ViewTabDescriptor(vt.Id, vtTitle, vt.Icon);
            collector.AddViewTab(ownerId, new ViewTabContributionItem(
                descriptor,
                vt.ViewModelType,
                (sp, context) => vt.Factory(selectContributionProvider(sp), context)));

            collector.AddDiagnostic(ownerId, ContributionDiagnostics.Create(
                ContributionKind.ViewTab,
                vt.Id.Value,
                vtTitle,
                [$"virtual:/{vt.Id.Value}"],
                assembly,
                builtInAssembly,
                vt.ViewModelType.FullName ?? vt.ViewModelType.Name,
                vt.ViewType.Name,
                [
                    new ContributionDetailProperty("Id", vt.Id.Value),
                    new ContributionDetailProperty("Title", vtTitle),
                    new ContributionDetailProperty("Icon", vt.Icon.ToDisplayString())
                ]));
        }

        foreach (var tab in module.ContextualToolWindows)
        {
            if (!typeof(IContextualToolWindow).IsAssignableFrom(tab.ViewModelType))
                throw new InvalidOperationException($"'{tab.ViewModelType.FullName}' must implement {nameof(IContextualToolWindow)}.");

            if (!contextualToolWindowIds.Add(tab.Id))
                throw new InvalidOperationException($"Duplicate contextual tool window ID '{tab.Id}'.");

            var tabTitle = new ScopedLocalizationKey(ownerId, tab.Title);
            var descriptor = new ContextualToolWindowDescriptor(tab.Id, tabTitle, tab.Icon, tab.Order);
            collector.AddContextualToolWindow(ownerId, new ContextualToolWindowContributionItem(
                descriptor,
                ownerId,
                tab.ViewModelType,
                sp => tab.ViewModelFactory(selectContributionProvider(sp)),
                (sp, vm) => tab.ViewFactory(selectContributionProvider(sp), vm)));

            collector.AddDiagnostic(ownerId, ContributionDiagnostics.Create(
                ContributionKind.ContextualToolWindow,
                tab.Id.Value,
                tabTitle,
                ["Contextual", "Right"],
                assembly,
                builtInAssembly,
                tab.ViewModelType.FullName ?? tab.ViewModelType.Name,
                tab.ViewType.Name,
                [
                    new ContributionDetailProperty("Id", tab.Id.Value),
                    new ContributionDetailProperty("Title", tabTitle),
                    new ContributionDetailProperty("Icon", tab.Icon.ToDisplayString()),
                    new ContributionDetailProperty("Order", tab.Order.ToString(CultureInfo.InvariantCulture))
                ]));
        }

        var perModuleFileSystemSchemes = new HashSet<ResourceScheme>();
        foreach (var fs in module.FileSystems)
        {
            if (!typeof(IFileSystemAsync).IsAssignableFrom(fs.Type))
                throw new InvalidOperationException($"'{fs.Type.FullName}' must implement {nameof(IFileSystemAsync)}.");

            if (assembly != builtInAssembly && fs.Scheme.IsReserved)
                throw new InvalidOperationException($"Resource scheme '{fs.Scheme}' is reserved by the host.");

            if (!perModuleFileSystemSchemes.Add(fs.Scheme))
                throw new InvalidOperationException($"Duplicate file system scheme '{fs.Scheme}' in extension '{ownerId}'.");

            var qualifiedFsName = new ScopedLocalizationKey(ownerId, fs.DisplayName);
            var descriptor = new FileSystemDescriptor(fs.Scheme, qualifiedFsName, fs.Icon);
            collector.AddFileSystem(ownerId, new FileSystemContributionItem(
                descriptor,
                ownerId,
                (sp, ct) => fs.Factory(selectContributionProvider(sp), ct)));

            collector.AddDiagnostic(ownerId, ContributionDiagnostics.Create(
                ContributionKind.FileSystem,
                fs.Scheme.Value,
                qualifiedFsName,
                [$"{fs.Scheme.Value}://"],
                assembly,
                builtInAssembly,
                fs.Type.FullName ?? fs.Type.Name,
                nameof(IFileSystemAsync),
                [
                    new ContributionDetailProperty("Scheme", fs.Scheme.Value),
                    new ContributionDetailProperty("Display Name", qualifiedFsName),
                    new ContributionDetailProperty("Icon", fs.Icon.ToDisplayString())
                ]));
        }

        foreach (var uh in module.UriHandlers)
        {
            if (!typeof(IUriHandler).IsAssignableFrom(uh.Type))
                throw new InvalidOperationException($"'{uh.Type.FullName}' must implement {nameof(IUriHandler)}.");

            if (collector.GetUriHandler(ownerId) is not null)
                throw new InvalidOperationException($"Extension '{ownerId}' may register at most one {nameof(IUriHandler)}.");

            collector.SetUriHandler(ownerId, new UriHandlerContributionItem(
                ownerId,
                sp => (IUriHandler)ActivateContribution(selectContributionProvider(sp), uh.Type, uh.Factory)));

            collector.AddDiagnostic(ownerId, ContributionDiagnostics.Create(
                ContributionKind.UriHandler,
                ownerId.Value,
                $"{ownerId.Value} URI Handler",
                [$"{uriScheme}://ext/{ownerId.Value}/..."],
                assembly,
                builtInAssembly,
                uh.Type.FullName ?? uh.Type.Name,
                nameof(IUriHandler),
                [
                    new ContributionDetailProperty("Extension", ownerId.Value),
                    new ContributionDetailProperty("Route", $"{uriScheme}://ext/{ownerId.Value}/..."),
                    new ContributionDetailProperty("Token Required", "Yes (ephemeral)")
                ]));
        }

        foreach (var ap in module.AccountProviders)
        {
            if (!typeof(IAccountProvider).IsAssignableFrom(ap.Type))
                throw new InvalidOperationException($"'{ap.Type.FullName}' must implement {nameof(IAccountProvider)}.");

            if (!accountProviderIds.Add(ap.Id))
                throw new InvalidOperationException($"Duplicate account provider ID '{ap.Id}'.");

            var apDisplayName = new ScopedLocalizationKey(ownerId, ap.DisplayName);
            var descriptor = new AccountProviderDescriptor(ap.Id, apDisplayName, ap.SupportsMultipleAccounts, ap.Icon);
            collector.AddAccountProvider(ownerId, new AccountProviderContributionItem(
                descriptor,
                ownerId,
                sp => (IAccountProvider)ActivateContribution(selectContributionProvider(sp), ap.Type, ap.Factory)));

            collector.AddDiagnostic(ownerId, ContributionDiagnostics.Create(
                ContributionKind.AccountProvider,
                ap.Id.Value,
                apDisplayName,
                [ap.SupportsMultipleAccounts ? "Multi-Account" : "Single Account"],
                assembly,
                builtInAssembly,
                ap.Type.FullName ?? ap.Type.Name,
                nameof(IAccountProvider),
                [
                    new ContributionDetailProperty("Provider ID", ap.Id.Value),
                    new ContributionDetailProperty("Display Name", apDisplayName),
                    new ContributionDetailProperty("Multiple Accounts", ap.SupportsMultipleAccounts ? "Yes" : "No"),
                    new ContributionDetailProperty("Icon", ap.Icon.ToDisplayString())
                ]));
        }

        foreach (var rpc in module.ProfferedRpcServices)
        {
            var descriptor = ContractIntrospector.BuildDescriptor(
                rpc.Moniker,
                rpc.Description,
                rpc.ContractShape);
            var props = new List<ContributionDetailProperty>
            {
                new("Service ID", descriptor.Id.Value),
                new("Service Version", descriptor.Version.ToString()),
                new("Methods", string.Join(", ", descriptor.Methods.Select(static m => m.Name)))
            };
            if (!string.IsNullOrWhiteSpace(descriptor.Description))
                props.Add(new ContributionDetailProperty("Description", descriptor.Description));

            collector.AddDiagnostic(ownerId, ContributionDiagnostics.Create(
                ContributionKind.BrokeredService,
                descriptor.Id.Value,
                descriptor.Id.LocalName,
                [$"v{descriptor.Version}", $"{descriptor.Methods.Length} methods"],
                assembly,
                builtInAssembly,
                rpc.ServiceType.FullName ?? rpc.ServiceType.Name,
                ContributionDiagnostics.FormatTypeName(rpc.ContractShape.Type),
                props));
        }
    }

    private static void RegisterEditor(
        ContributionSetCollector collector,
        ExtensionId ownerId,
        ContributionOrigin origin,
        Assembly assembly,
        EditorRegistration editor,
        IReadOnlyDictionary<DocumentModelId, DocumentRegistrationMetadata> documents,
        HashSet<EditorId> editorIds,
        Func<IServiceProvider, IServiceProvider> selectContributionProvider,
        Assembly builtInAssembly)
    {
        if (!editorIds.Add(editor.Id))
            throw new InvalidOperationException($"Duplicate editor ID '{editor.Id}'.");

        if (!typeof(IEditorSession).IsAssignableFrom(editor.SessionType))
            throw new InvalidOperationException($"'{editor.SessionType.FullName}' must implement {nameof(IEditorSession)}.");

        if (!documents.TryGetValue(editor.ModelId, out var document) ||
            (editor.ExpectedDocumentType is not null && editor.ExpectedDocumentType != document.DocumentType))
        {
            throw new InvalidOperationException($"Editor '{editor.Id}' does not match document model '{editor.ModelId}' in extension '{ownerId}'.");
        }

        var editorDisplayName = new ScopedLocalizationKey(ownerId, editor.DisplayName);
        var registered = new RegisteredEditor(
            editor.ModelId,
            editor.Id,
            document.DisplayName,
            editorDisplayName,
            origin,
            editor.SupportsConcurrentEditors,
            editor.Icon,
            document.CanCreateNew);

        collector.AddEditor(ownerId, new EditorContributionItem(
            registered,
            editor.SessionType,
            SessionFactory: editor.SessionFactory,
            ServiceProviderSelector: selectContributionProvider,
            OpenInvoker: (docs, editors, resource, ct) => EditorOpener.OpenAsync(registered, docs, editors, resource, ct)));

        collector.AddDiagnostic(ownerId, ContributionDiagnostics.Create(
            ContributionKind.Editor,
            editor.Id.Value,
            editorDisplayName,
            [editor.ModelId.Value],
            assembly,
            builtInAssembly,
            editor.SessionType.FullName ?? editor.SessionType.Name,
            nameof(IEditorSession),
            [
                new ContributionDetailProperty("Editor ID", editor.Id.Value),
                new ContributionDetailProperty("Display Name", editorDisplayName),
                new ContributionDetailProperty("Document Model", editor.ModelId.Value),
                new ContributionDetailProperty("Document", document.DisplayName),
                new ContributionDetailProperty("Icon", editor.Icon.ToDisplayString()),
                new ContributionDetailProperty("Concurrent Editors", editor.SupportsConcurrentEditors ? "Yes" : "No")
            ]));
    }

    private static void RegisterToolWindow(
        ContributionSetCollector collector,
        ExtensionId ownerId,
        Assembly assembly,
        ToolWindowRegistration toolWindow,
        HashSet<ToolWindowId> toolWindowIds,
        Func<IServiceProvider, ViewActivation> factory,
        Assembly builtInAssembly)
    {
        if (!Enum.IsDefined(toolWindow.Location))
            throw new InvalidOperationException($"Invalid tool window contribution on '{toolWindow.ViewModelType.FullName}'.");

        if (!toolWindowIds.Add(toolWindow.Id))
            throw new InvalidOperationException($"Duplicate tool window ID '{toolWindow.Id}'.");

        var twTitle = new ScopedLocalizationKey(ownerId, toolWindow.Title);
        ScopedLocalizationKey? twDesc = toolWindow.Description is { } d ? new ScopedLocalizationKey(ownerId, d) : null;
        var descriptor = new ToolWindowDescriptor(
            toolWindow.Id,
            twTitle,
            toolWindow.Location,
            toolWindow.Icon,
            toolWindow.Order,
            toolWindow.IsVisibleByDefault,
            twDesc);

        collector.AddToolWindow(ownerId, new ToolWindowContributionItem(descriptor, toolWindow.ViewModelType, ViewFactory: factory));

        var detailProps = new List<ContributionDetailProperty>
        {
            new("Tool Window ID", toolWindow.Id.Value),
            new("Title", twTitle),
            new("Location", toolWindow.Location.ToString()),
            new("Order", toolWindow.Order.ToString(CultureInfo.InvariantCulture)),
            new("Visible by Default", toolWindow.IsVisibleByDefault ? "Yes" : "No"),
            new("Icon", toolWindow.Icon.ToDisplayString())
        };
        if (twDesc is { } descKey)
            detailProps.Insert(2, new ContributionDetailProperty("Description", descKey));

        collector.AddDiagnostic(ownerId, ContributionDiagnostics.Create(
            ContributionKind.ToolWindow,
            toolWindow.Id.Value,
            twTitle,
            [toolWindow.Location.ToString(), $"#{toolWindow.Order}"],
            assembly,
            builtInAssembly,
            toolWindow.ViewModelType.FullName ?? toolWindow.ViewModelType.Name,
            toolWindow.ViewType.Name,
            [.. detailProps]));
    }

    private static void RegisterCommand(
        ContributionSetCollector collector,
        ExtensionId ownerId,
        Assembly assembly,
        CommandRegistration cmd,
        Func<IServiceProvider, IServiceProvider> selectContributionProvider,
        HashSet<CommandId> ids,
        Assembly builtInAssembly)
    {
        if (!ids.Add(cmd.Id))
            throw new InvalidOperationException($"Duplicate command ID '{cmd.Id}'.");

        var keyBindingsBuilder = ImmutableArray.CreateBuilder<string>(cmd.KeyBindings.Length);
        KeySequence? defaultBinding = null;
        foreach (var gesture in cmd.KeyBindings)
        {
            var seq = KeySequence.Parse(gesture);
            if (!seq.IsValid)
                throw new InvalidDataException($"Invalid key binding on command '{cmd.Id}' ({cmd.TargetType.FullName}).");

            defaultBinding ??= seq;
            keyBindingsBuilder.Add(seq.ToString());
        }

        var cmdTitle = new ScopedLocalizationKey(ownerId, cmd.Title);
        ScopedLocalizationKey? cmdDesc = cmd.Description is { } d ? new ScopedLocalizationKey(ownerId, d) : null;
        var descriptor = new CommandDescriptor(
            cmd.Id,
            cmdTitle,
            cmdDesc,
            cmd.Icon,
            cmd.Order,
            keyBindingsBuilder.MoveToImmutable(),
            cmd.Scope);

        collector.AddCommand(ownerId, new CommandContributionItem(
            descriptor,
            Accessor: cmd.Accessor,
            ServiceProviderSelector: selectContributionProvider,
            DefaultKeyBinding: defaultBinding));

        var bindingText = defaultBinding?.ToString();
        var scopeText = cmd.Scope switch
        {
            EditorCommandScope(var edId) => $"Editor ({edId.Value})",
            ViewTabCommandScope(var vtId) => $"ViewTab ({vtId.Value})",
            _ => "Workbench"
        };
        string[] summarySegments = [bindingText ?? string.Empty];

        collector.AddDiagnostic(ownerId, ContributionDiagnostics.Create(
            ContributionKind.Command,
            cmd.Id.Value,
            cmdTitle,
            summarySegments,
            assembly,
            builtInAssembly,
            cmd.TargetType.FullName ?? cmd.TargetType.Name,
            nameof(ICommand),
            [
                new ContributionDetailProperty("Command ID", cmd.Id.Value),
                new ContributionDetailProperty("Title", cmdTitle),
                new ContributionDetailProperty("Scope", scopeText),
                new ContributionDetailProperty("Shortcut", bindingText ?? "")
            ]));
    }
}
