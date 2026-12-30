using System.Collections.Immutable;
using System.ComponentModel;
using System.IO.Pipelines;
using System.Windows.Input;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Noqaro.Extensibility.Modules;
using PolyType;
using R3;
using StreamJsonRpc;
using Zio;

namespace Noqaro.Extensibility;

public interface IExtensionApplicationBuilder
{
    ExtensionId ExtensionId { get; }
    IServiceCollection Services { get; }
    ICommandBuilder Commands { get; }
}

public sealed record CommandOptions
{
    public required LocalizationKey Title { get; init; }
    public LocalizationKey? Description { get; init; }
    public IconSource Icon { get; init; }
    public int Order { get; init; }
    public ImmutableArray<string> KeyBindings { get; init; } = [];
}

public sealed record ToolWindowOptions
{
    public required LocalizationKey Title { get; init; }
    public required ToolWindowLocation Location { get; init; }
    public LocalizationKey? Description { get; init; }
    public IconSource Icon { get; init; }
    public int Order { get; init; }
    public bool IsVisibleByDefault { get; init; }
}

public sealed record ViewTabOptions
{
    public required LocalizationKey Title { get; init; }
    public IconSource Icon { get; init; }
}

public sealed record ContextualToolWindowOptions
{
    public required LocalizationKey Title { get; init; }
    public IconSource Icon { get; init; }
    public int Order { get; init; }
}

public sealed record SettingsPageOptions
{
    public required LocalizationKey Title { get; init; }
    public required LocalizationKey Description { get; init; }
    public SettingsPageLayout Layout { get; init; } = SettingsPageLayout.Scrollable;
    public int Order { get; init; }
}

public sealed record DocumentOptions
{
    public required LocalizationKey DisplayName { get; init; }
}

public sealed record EditorOptions
{
    public required LocalizationKey DisplayName { get; init; }
    public IconSource Icon { get; init; }
    public bool SupportsConcurrentEditors { get; init; }
    public ImmutableArray<string> FilePatterns { get; init; } = [];
}

public sealed record FileSystemOptions
{
    public required LocalizationKey DisplayName { get; init; }
    public IconSource Icon { get; init; }
}

public sealed record AccountProviderOptions
{
    public required LocalizationKey DisplayName { get; init; }
    public bool SupportsMultipleAccounts { get; init; }
    public IconSource Icon { get; init; }
}

public sealed class DocumentRegistrationBuilder<TDocument>
    where TDocument : class, IDocument
{
    private readonly ExtensionBuilder _owner;

    internal DocumentRegistrationBuilder(ExtensionBuilder owner, DocumentModelId id)
    {
        _owner = owner;
        Id = id;
    }

    public DocumentModelId Id { get; }

    public DocumentRegistrationBuilder<TDocument> AddEditor<TSession, TView>(
        string localName,
        EditorOptions options,
        Action<ICommandBuilder<TSession>>? commands = null)
        where TSession : class, IEditorSession
        where TView : Control
    {
        ArgumentNullException.ThrowIfNull(options);
        _owner.AddEditorCore<TSession, TView>(Id, typeof(TDocument), localName, options, commands);
        return this;
    }
}

public static class ExtensionApplicationBuilderExtensions
{
    extension(IExtensionApplicationBuilder builder)
    {
        public IExtensionApplicationBuilder AddToolWindow<TViewModel, TView>(
            string localName,
            ToolWindowOptions options,
            Action<ICommandBuilder<TViewModel>>? commands = null)
            where TViewModel : class, IToolWindow
            where TView : Control
        {
            ArgumentNullException.ThrowIfNull(options);
            var owner = RequireOwner(builder);
            var id = new ToolWindowId(owner.Qualify(localName));
            var titleKey = RequireKey(options.Title, nameof(options.Title));
            var descKey = ValidateOptionalKey(options.Description, nameof(options.Description));
            var location = options.Location;

            owner.AddServiceConfigurator(services =>
            {
                services.Replace(ServiceDescriptor.Singleton<TViewModel>(sp =>
                {
                    var context = sp.GetRequiredService<IToolWindowContextResolver>().ResolveToolWindow(id, location);
                    var scopedSp = new ViewContextServiceProvider<IToolWindowContext>(sp, context);
                    return ActivatorUtilities.CreateInstance<TViewModel>(scopedSp);
                }));
            });

            owner.AddToolWindow(new ToolWindowRegistration(
                id,
                typeof(TViewModel),
                typeof(TView),
                titleKey,
                descKey,
                location,
                options.Icon,
                options.Order,
                options.IsVisibleByDefault,
                sp => CreateSingletonViewActivation<TViewModel, TView, IToolWindowContext>(
                    sp,
                    sp.GetRequiredService<TViewModel>(),
                    sp.GetRequiredService<IToolWindowContextResolver>().ResolveToolWindow(id, location))));

            commands?.Invoke(new ScopedTargetCommandBuilder<TViewModel>(owner, new ToolWindowCommandScope(id)));
            return builder;
        }

        public IExtensionApplicationBuilder AddViewTab<TViewModel, TView>(
            string localName,
            ViewTabOptions options,
            Action<ICommandBuilder<TViewModel>>? commands = null)
            where TViewModel : class, IViewTab
            where TView : Control
        {
            ArgumentNullException.ThrowIfNull(options);
            var owner = RequireOwner(builder);
            var id = new ViewTabId(owner.Qualify(localName));
            var titleKey = RequireKey(options.Title, nameof(options.Title));

            owner.AddViewTab(new ViewTabRegistration(
                id,
                typeof(TViewModel),
                typeof(TView),
                titleKey,
                options.Icon,
                static (sp, context) => CreateScopedViewActivation<TViewModel, TView, IViewTabContext>(sp, context)));

            commands?.Invoke(new ScopedTargetCommandBuilder<TViewModel>(owner, new ViewTabCommandScope(id)));
            return builder;
        }

        public IExtensionApplicationBuilder AddContextualToolWindow<TViewModel, TView>(
            string localName,
            ContextualToolWindowOptions options,
            Action<ICommandBuilder<TViewModel>>? commands = null)
            where TViewModel : class, IContextualToolWindow
            where TView : Control
        {
            ArgumentNullException.ThrowIfNull(options);
            var owner = RequireOwner(builder);
            var id = new ContextualToolWindowId(owner.Qualify(localName));
            var titleKey = RequireKey(options.Title, nameof(options.Title));

            owner.AddServiceConfigurator(services =>
            {
                services.Replace(ServiceDescriptor.Singleton<TViewModel>(sp =>
                {
                    var context = sp.GetRequiredService<IToolWindowContextResolver>().ResolveContextualToolWindow(id);
                    var scopedSp = new ViewContextServiceProvider<IContextualToolWindowContext>(sp, context);
                    return ActivatorUtilities.CreateInstance<TViewModel>(scopedSp);
                }));
            });

            owner.AddContextualToolWindow(new ContextualToolWindowRegistration(
                id,
                typeof(TViewModel),
                typeof(TView),
                titleKey,
                options.Icon,
                options.Order,
                static sp => sp.GetRequiredService<TViewModel>(),
                (sp, vm) => CreateSingletonViewActivation<TViewModel, TView, IContextualToolWindowContext>(
                    sp,
                    (TViewModel)vm,
                    sp.GetRequiredService<IToolWindowContextResolver>().ResolveContextualToolWindow(id))));

            commands?.Invoke(new ScopedTargetCommandBuilder<TViewModel>(owner, new ContextualToolWindowCommandScope(id)));
            return builder;
        }

        public IExtensionApplicationBuilder AddSettingsPage<TViewModel, TView>(string localName, SettingsPageOptions options)
            where TViewModel : class, ISettingsPage
            where TView : Control
        {
            ArgumentNullException.ThrowIfNull(options);
            var owner = RequireOwner(builder);
            var id = new SettingsPageId(owner.Qualify(localName));
            var titleKey = RequireKey(options.Title, nameof(options.Title));
            var descKey = RequireKey(options.Description, nameof(options.Description));

            owner.AddSettingsPage(new SettingsPageRegistration(
                id,
                typeof(TViewModel),
                typeof(TView),
                titleKey,
                descKey,
                options.Layout,
                options.Order,
                static (sp, context) => CreateScopedViewActivation<TViewModel, TView, ISettingsPageContext>(sp, context)));
            return builder;
        }

        public IExtensionApplicationBuilder AddSetting<T>(Setting<T> setting)
            where T : notnull
        {
            ArgumentNullException.ThrowIfNull(setting);
            RequireOwner(builder).AddSetting(setting);
            return builder;
        }

        /// <summary>Registers a persisted options section.</summary>
        public OptionsBuilder<TOptions> AddSettingsOptions<TOptions>(
            string localName,
            System.Text.Json.Serialization.Metadata.JsonTypeInfo<TOptions>? jsonTypeInfo = null)
            where TOptions : class, new()
        {
            var owner = RequireOwner(builder);
            var setting = new Setting<TOptions>(owner.ExtensionId, localName, new TOptions())
            {
                JsonTypeInfo = jsonTypeInfo
            };
            owner.AddSetting(setting);
            owner.AddServiceConfigurator(services =>
            {
                services.AddSingleton(sp => new SettingsOptionsMonitor<TOptions>(
                    sp.GetRequiredService<ISettings>(),
                    setting,
                    sp.GetServices<IValidateOptions<TOptions>>()));
                services.AddSingleton<IWritableOptions<TOptions>>(sp => sp.GetRequiredService<SettingsOptionsMonitor<TOptions>>());
                services.AddSingleton<IOptionsMonitor<TOptions>>(sp => sp.GetRequiredService<SettingsOptionsMonitor<TOptions>>());
                services.AddSingleton<IOptions<TOptions>>(sp => sp.GetRequiredService<SettingsOptionsMonitor<TOptions>>());
            });
            return builder.Services.AddOptions<TOptions>();
        }

        public DocumentRegistrationBuilder<TDocument> AddDocument<TDocument, TFormat, TContent>(
            string localName,
            DocumentOptions options)
            where TDocument : class, IDocument<TContent>
            where TFormat : class, IDocumentFormat<TContent>
        {
            ArgumentNullException.ThrowIfNull(options);
            var owner = RequireOwner(builder);
            var id = new DocumentModelId(owner.Qualify(localName));
            var displayNameKey = RequireKey(options.DisplayName, nameof(options.DisplayName));

            owner.Services.TryAddTransient<TFormat>();
            owner.AddDocument(new DocumentRegistration(
                id,
                typeof(TDocument),
                typeof(TFormat),
                typeof(TContent),
                displayNameKey,
                DocumentRuntimeAdapter<TDocument, TFormat, TContent>.Instance));
            return new DocumentRegistrationBuilder<TDocument>(owner, id);
        }

        /// <summary>Registers an editor for a document model declared in the same extension.</summary>
        public IExtensionApplicationBuilder AddEditor<TSession, TView>(
            string localName,
            DocumentModelId modelId,
            EditorOptions options,
            Action<ICommandBuilder<TSession>>? commands = null)
            where TSession : class, IEditorSession
            where TView : Control
        {
            ArgumentNullException.ThrowIfNull(options);
            RequireOwner(builder).AddEditorCore<TSession, TView>(modelId, expectedDocumentType: null, localName, options, commands);
            return builder;
        }

        public IExtensionApplicationBuilder AddFileSystem<TFileSystem>(ResourceScheme scheme, FileSystemOptions options)
            where TFileSystem : class, IFileSystemAsync
        {
            ArgumentNullException.ThrowIfNull(options);
            var owner = RequireOwner(builder);
            owner.ValidateExtensionFileSystemScheme(scheme);
            var displayNameKey = RequireKey(options.DisplayName, nameof(options.DisplayName));

            owner.Services.TryAddTransient<TFileSystem>();
            owner.AddFileSystem(new FileSystemRegistration(
                scheme,
                typeof(TFileSystem),
                displayNameKey,
                options.Icon,
                static (sp, _) => Task.FromResult<IFileSystemAsync>(sp.GetRequiredService<TFileSystem>())));
            return builder;
        }

        public IExtensionApplicationBuilder AddFileSystem<TFileSystem>(string scheme, FileSystemOptions options)
            where TFileSystem : class, IFileSystemAsync =>
            builder.AddFileSystem<TFileSystem>(new ResourceScheme(scheme), options);

        public IExtensionApplicationBuilder AddFileSystem(
            ResourceScheme scheme,
            FileSystemOptions options,
            Func<IServiceProvider, CancellationToken, Task<IFileSystemAsync>> factory)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(factory);
            var owner = RequireOwner(builder);
            owner.ValidateExtensionFileSystemScheme(scheme);
            var displayNameKey = RequireKey(options.DisplayName, nameof(options.DisplayName));

            owner.AddFileSystem(new FileSystemRegistration(
                scheme,
                typeof(IFileSystemAsync),
                displayNameKey,
                options.Icon,
                factory));
            return builder;
        }

        public IExtensionApplicationBuilder AddFileSystem(
            string scheme,
            FileSystemOptions options,
            Func<IServiceProvider, CancellationToken, Task<IFileSystemAsync>> factory) =>
            builder.AddFileSystem(new ResourceScheme(scheme), options, factory);

        public IExtensionApplicationBuilder AddAccountProvider<TProvider>(string localName, AccountProviderOptions options)
            where TProvider : class, IAccountProvider
        {
            ArgumentNullException.ThrowIfNull(options);
            var owner = RequireOwner(builder);
            var id = new AccountProviderId(owner.Qualify(localName));
            var displayNameKey = RequireKey(options.DisplayName, nameof(options.DisplayName));

            owner.Services.TryAddTransient<TProvider>();
            owner.AddAccountProvider(new AccountProviderRegistration(
                id,
                typeof(TProvider),
                displayNameKey,
                options.SupportsMultipleAccounts,
                options.Icon,
                static sp => sp.GetRequiredService<TProvider>()));
            return builder;
        }

        public IExtensionApplicationBuilder AddUriHandler<THandler>()
            where THandler : class, IUriHandler
        {
            var owner = RequireOwner(builder);
            owner.Services.TryAddTransient<THandler>();
            owner.AddUriHandler(new UriHandlerRegistration(
                typeof(THandler),
                static sp => sp.GetRequiredService<THandler>()));
            return builder;
        }

        public IExtensionApplicationBuilder AddBrokeredService<TContract, TService>(
            string localName,
            BrokeredServiceOptions? options = null)
            where TContract : class, IShapeable<TContract>
            where TService : class, TContract
        {
            RequireOwner(builder).AddBrokeredServiceCore<TContract, TService>(localName, options);
            return builder;
        }

        public IExtensionApplicationBuilder AddBrokeredClient<TContract>(ServiceMoniker moniker)
            where TContract : class, IShapeable<TContract>
        {
            ArgumentNullException.ThrowIfNull(moniker);
            builder.Services.TryAddSingleton<TContract>(sp =>
                BrokeredClientProxy<TContract>.Create(sp.GetRequiredService<IServiceBroker>(), moniker));
            return builder;
        }

        public IExtensionApplicationBuilder AddBrokeredClient<TContract>(BrokeredServiceId id)
            where TContract : class, IShapeable<TContract> =>
            builder.AddBrokeredClient<TContract>(new ServiceMoniker(id));
    }

    private static ExtensionBuilder RequireOwner(IExtensionApplicationBuilder builder) =>
        builder as ExtensionBuilder
        ?? throw new InvalidOperationException($"Unsupported builder implementation '{builder.GetType().FullName}'.");

    internal static LocalizationKey RequireKey(LocalizationKey key, string paramName) =>
        key.IsInitialized
            ? key
            : throw new ArgumentException("LocalizationKey must be initialized.", paramName);

    internal static LocalizationKey? ValidateOptionalKey(LocalizationKey? key, string paramName) =>
        key is { } k
            ? RequireKey(k, paramName)
            : null;

    internal static ImmutableArray<string> ValidateKeyBindings(ImmutableArray<string> keyBindings)
    {
        if (keyBindings.IsDefault)
            return [];
        foreach (var gesture in keyBindings)
            ArgumentException.ThrowIfNullOrWhiteSpace(gesture, nameof(keyBindings));
        return keyBindings;
    }

    internal static Control InstantiateControl<TViewModel, TView>(IServiceProvider scopedSp, TViewModel vm)
        where TViewModel : class
        where TView : Control
    {
        if (vm is TView selfControl)
            return selfControl;

        var viewSp = new ViewModelServiceProvider<TViewModel>(scopedSp, vm);
        var view = ActivatorUtilities.CreateInstance<TView>(viewSp);
        view.DataContext ??= vm;
        return view;
    }

    private sealed class ViewModelServiceProvider<TViewModel>(IServiceProvider inner, TViewModel viewModel) : IServiceProvider
        where TViewModel : class
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(TViewModel) ||
            (typeof(IViewModel).IsAssignableFrom(serviceType) && serviceType.IsAssignableFrom(typeof(TViewModel)))
                ? viewModel
                : inner.GetService(serviceType);
    }

    internal static ViewActivation CreateSingletonViewActivation<TViewModel, TView, TContext>(
        IServiceProvider sp,
        TViewModel vm,
        TContext context)
        where TViewModel : class, IViewModel
        where TView : Control
        where TContext : class, IViewContext
    {
        if (vm is TView selfControl)
            return new ViewActivation(vm, () => selfControl, ownsViewModel: false);

        var scope = sp.CreateAsyncScope();
        var scopedSp = new ViewContextServiceProvider<TContext>(scope.ServiceProvider, context);
        return new ViewActivation(
            vm,
            () => InstantiateControl<TViewModel, TView>(scopedSp, vm),
            ownsViewModel: false,
            scope: scope);
    }

    internal static ViewActivation CreateScopedViewActivation<TViewModel, TView, TContext>(
        IServiceProvider sp,
        TContext context)
        where TViewModel : class, IViewModel
        where TView : Control
        where TContext : class, IViewContext
    {
        var scope = sp.CreateAsyncScope();
        try
        {
            var scopedSp = new ViewContextServiceProvider<TContext>(scope.ServiceProvider, context);
            var vm = ActivatorUtilities.CreateInstance<TViewModel>(scopedSp);
            return new ViewActivation(
                vm,
                () => InstantiateControl<TViewModel, TView>(scopedSp, vm),
                ownsViewModel: true,
                scope: scope);
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    internal static ViewActivation CreateScopedEditorActivation<TSession, TView>(
        IServiceProvider sp,
        IDocument document,
        IEditorContext context)
        where TSession : class, IEditorSession
        where TView : Control
    {
        var scope = sp.CreateAsyncScope();
        try
        {
            var scopedSp = new EditorSlotServiceProvider(scope.ServiceProvider, context, document);
            var vm = ActivatorUtilities.CreateInstance<TSession>(scopedSp);
            return new ViewActivation(
                vm,
                () => InstantiateControl<TSession, TView>(scopedSp, vm),
                ownsViewModel: true,
                scope: scope);
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    internal sealed class ViewContextServiceProvider<TContext>(IServiceProvider inner, TContext context) : IServiceProvider
        where TContext : class, IViewContext
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(TContext) || serviceType == typeof(IViewContext)
                ? context
                : inner.GetService(serviceType);
    }

    internal sealed class EditorSlotServiceProvider(
        IServiceProvider inner,
        IEditorContext context,
        IDocument document) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IEditorContext) || serviceType == typeof(IViewContext))
                return context;

            if (typeof(IDocument).IsAssignableFrom(serviceType) && serviceType.IsInstanceOfType(document))
                return document;

            return inner.GetService(serviceType);
        }
    }
}

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ExtensionBuilder : IExtensionApplicationBuilder
{
    private readonly List<SettingDefinition> _settings = [];
    private readonly List<CommandRegistration> _commands = [];
    private readonly List<ToolWindowRegistration> _toolWindows = [];
    private readonly List<ViewTabRegistration> _viewTabs = [];
    private readonly List<ContextualToolWindowRegistration> _contextualToolWindows = [];
    private readonly List<SettingsPageRegistration> _settingsPages = [];
    private readonly List<DocumentRegistration> _documents = [];
    private readonly List<EditorRegistration> _editors = [];
    private readonly List<FileSystemRegistration> _fileSystems = [];
    private readonly List<UriHandlerRegistration> _uriHandlers = [];
    private readonly List<AccountProviderRegistration> _accountProviders = [];
    private readonly List<ProfferedRpcRegistration> _profferedRpcServices = [];
    private readonly List<Action<IServiceCollection>> _serviceConfigurators = [];
    private readonly RootCommandBuilder _commandBuilder;

    public ExtensionBuilder(ExtensionId extensionId, IServiceCollection? services = null)
    {
        ExtensionId = extensionId;
        Services = services ?? new ServiceCollection();
        _commandBuilder = new RootCommandBuilder(this);
    }

    public ExtensionId ExtensionId { get; }
    public IServiceCollection Services { get; }
    public ICommandBuilder Commands => _commandBuilder;

    internal string Qualify(string localName)
    {
        ContributionValidation.ValidateLocalNameOnly(localName, nameof(localName));
        return IdentifierGrammar.Qualify(ExtensionId.Value, localName);
    }

    internal void AddCommand(CommandRegistration registration) => _commands.Add(registration);
    internal void AddToolWindow(ToolWindowRegistration registration) => _toolWindows.Add(registration);
    internal void AddViewTab(ViewTabRegistration registration) => _viewTabs.Add(registration);
    internal void AddContextualToolWindow(ContextualToolWindowRegistration registration) => _contextualToolWindows.Add(registration);
    internal void AddSetting(SettingDefinition setting) => _settings.Add(setting);
    internal void AddServiceConfigurator(Action<IServiceCollection> configure) => _serviceConfigurators.Add(configure);
    internal void AddSettingsPage(SettingsPageRegistration registration) => _settingsPages.Add(registration);
    internal void AddDocument(DocumentRegistration registration) => _documents.Add(registration);
    internal void AddFileSystem(FileSystemRegistration registration) => _fileSystems.Add(registration);

    internal void ValidateExtensionFileSystemScheme(ResourceScheme scheme)
    {
        if (!scheme.IsInitialized)
            throw new ArgumentException("ResourceScheme must be initialized.", nameof(scheme));
        if (scheme.IsReserved)
            throw new ArgumentException($"Resource scheme '{scheme}' is reserved by the host.", nameof(scheme));
        if (_fileSystems.Any(f => f.Scheme == scheme))
            throw new InvalidOperationException($"Duplicate file system scheme '{scheme}' in extension '{ExtensionId}'.");
    }
    internal void AddAccountProvider(AccountProviderRegistration registration) => _accountProviders.Add(registration);
    internal void AddUriHandler(UriHandlerRegistration registration) => _uriHandlers.Add(registration);

    internal void AddEditorCore<TSession, TView>(
        DocumentModelId modelId,
        Type? expectedDocumentType,
        string localName,
        EditorOptions options,
        Action<ICommandBuilder<TSession>>? commands = null)
        where TSession : class, IEditorSession
        where TView : Control
    {
        var id = new EditorId(Qualify(localName));
        var displayNameKey = ExtensionApplicationBuilderExtensions.RequireKey(options.DisplayName, nameof(options.DisplayName));

        _editors.Add(new EditorRegistration(
            id,
            typeof(TSession),
            typeof(TView),
            modelId,
            expectedDocumentType,
            displayNameKey,
            options.SupportsConcurrentEditors,
            options.Icon,
            options.FilePatterns.IsDefault ? [] : options.FilePatterns,
            static (sp, document, context) =>
                ExtensionApplicationBuilderExtensions.CreateScopedEditorActivation<TSession, TView>(sp, document, context)));

        commands?.Invoke(new ScopedTargetCommandBuilder<TSession>(this, new EditorCommandScope(id)));
    }

    internal void AddBrokeredServiceCore<TContract, TService>(string localName, BrokeredServiceOptions? options)
        where TContract : class, IShapeable<TContract>
        where TService : class, TContract
    {
        if (typeof(IDisposable).IsAssignableFrom(typeof(TContract)))
        {
            throw new NotSupportedException(
                $"Brokered contract '{typeof(TContract).Name}' must not implement IDisposable; use IAsyncDisposable.");
        }

        var id = new BrokeredServiceId(Qualify(localName));
        var resolvedOptions = options ?? new BrokeredServiceOptions();
        ArgumentNullException.ThrowIfNull(resolvedOptions.Version, nameof(options));

        if (_profferedRpcServices.Any(r => r.Moniker.Id == id && r.Moniker.Version?.Major == resolvedOptions.Version.Major))
        {
            throw new InvalidOperationException(
                $"Duplicate brokered service ID '{id}' for major version {resolvedOptions.Version.Major}.");
        }

        var shape = TContract.GetTypeShape();
        if (shape.Methods.Count == 0 && typeof(TContract).GetMethods().Length > 0)
        {
            throw new InvalidOperationException(
                $"Brokered contract '{typeof(TContract).Name}' exposes no generated method shapes. " +
                "Annotate it with [GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)].");
        }

        var description = string.IsNullOrWhiteSpace(resolvedOptions.Description)
            ? null
            : resolvedOptions.Description.Trim();
        var moniker = new ServiceMoniker(id, resolvedOptions.Version);

        Services.TryAddSingleton<TService>();
        _profferedRpcServices.Add(new ProfferedRpcRegistration(
            moniker,
            description,
            shape,
            typeof(TService),
            static sp => sp.GetRequiredService<TService>(),
            (pipe, instance, debugJson) =>
            {
                IJsonRpcMessageFormatter formatter = debugJson
                    ? CreateDebugJsonFormatter()
                    : new NerdbankMessagePackFormatter { TypeShapeProvider = shape.Provider };
                var rpc = new JsonRpc(new LengthHeaderMessageHandler(pipe, formatter));
                rpc.AddLocalRpcTarget(RpcTargetMetadata.FromShape(shape), instance, null);
                rpc.StartListening();
                return rpc;
            }));
    }

    private static SystemTextJsonFormatter CreateDebugJsonFormatter()
    {
        var formatter = new SystemTextJsonFormatter();
        formatter.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
        formatter.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        return formatter;
    }

    public IReadOnlyList<SettingDefinition> RegisteredSettings => _settings;
    public IReadOnlyList<CommandRegistration> RegisteredCommands => _commands;
    public IReadOnlyList<ToolWindowRegistration> RegisteredToolWindows => _toolWindows;
    public IReadOnlyList<ViewTabRegistration> RegisteredViewTabs => _viewTabs;
    public IReadOnlyList<ContextualToolWindowRegistration> RegisteredContextualToolWindows => _contextualToolWindows;
    public IReadOnlyList<SettingsPageRegistration> RegisteredSettingsPages => _settingsPages;
    public IReadOnlyList<DocumentRegistration> RegisteredDocuments => _documents;
    public IReadOnlyList<EditorRegistration> RegisteredEditors => _editors;
    public IReadOnlyList<FileSystemRegistration> RegisteredFileSystems => _fileSystems;
    public IReadOnlyList<UriHandlerRegistration> RegisteredUriHandlers => _uriHandlers;
    public IReadOnlyList<AccountProviderRegistration> RegisteredAccountProviders => _accountProviders;
    public IReadOnlyList<ProfferedRpcRegistration> RegisteredProfferedRpcServices => _profferedRpcServices;

    public void CopyServicesTo(IServiceCollection target)
    {
        if (_viewTabs.Count > 0 || _settingsPages.Count > 0 || _editors.Count > 0 || _documents.Count > 0)
        {
            var perInstanceTypes = new HashSet<Type>();
            foreach (var v in _viewTabs)
                perInstanceTypes.Add(v.ViewModelType);
            foreach (var s in _settingsPages)
                perInstanceTypes.Add(s.ViewModelType);
            foreach (var e in _editors)
                perInstanceTypes.Add(e.SessionType);
            foreach (var d in _documents)
                perInstanceTypes.Add(d.DocumentType);

            foreach (var sd in Services)
            {
                if (perInstanceTypes.Contains(sd.ServiceType))
                {
                    throw new InvalidOperationException(
                        $"Slot-scoped type '{sd.ServiceType.FullName}' is instantiated per document or view slot by the host; do not register it directly in builder.Services.");
                }
            }
        }

        foreach (var sd in Services)
            target.Add(sd);
        foreach (var cfg in _serviceConfigurators)
            cfg(target);
    }
}

internal sealed class RootCommandBuilder(ExtensionBuilder owner) : ICommandBuilder
{
    public ICommandBuilder Add(
        string localName,
        Func<IServiceProvider, ICommand> commandFactory,
        CommandOptions options)
    {
        ArgumentNullException.ThrowIfNull(commandFactory);
        ArgumentNullException.ThrowIfNull(options);

        var id = new CommandId(owner.Qualify(localName));
        var titleKey = ExtensionApplicationBuilderExtensions.RequireKey(options.Title, nameof(options.Title));
        var descKey = ExtensionApplicationBuilderExtensions.ValidateOptionalKey(options.Description, nameof(options.Description));
        var keyBindings = ExtensionApplicationBuilderExtensions.ValidateKeyBindings(options.KeyBindings);

        owner.AddCommand(new CommandRegistration(
            id,
            CommandScope.Workbench,
            typeof(ICommand),
            titleKey,
            descKey,
            options.Icon,
            options.Order,
            keyBindings,
            new GlobalCommandAccessor(sp => CommandContractValidation.ValidateResolvedCommand(id, commandFactory(sp)))));
        return this;
    }

    public ICommandBuilder Add<TCommands>(
        string localName,
        Func<TCommands, ICommand> commandSelector,
        CommandOptions options)
        where TCommands : class
    {
        ArgumentNullException.ThrowIfNull(commandSelector);
        ArgumentNullException.ThrowIfNull(options);
        RejectSlotOrViewModelType(typeof(TCommands));

        var id = new CommandId(owner.Qualify(localName));
        var titleKey = ExtensionApplicationBuilderExtensions.RequireKey(options.Title, nameof(options.Title));
        var descKey = ExtensionApplicationBuilderExtensions.ValidateOptionalKey(options.Description, nameof(options.Description));
        var keyBindings = ExtensionApplicationBuilderExtensions.ValidateKeyBindings(options.KeyBindings);

        owner.AddServiceConfigurator(static services => services.TryAddSingleton<TCommands>());
        owner.AddCommand(new CommandRegistration(
            id,
            CommandScope.Workbench,
            typeof(TCommands),
            titleKey,
            descKey,
            options.Icon,
            options.Order,
            keyBindings,
            new GlobalCommandAccessor(sp =>
            {
                var holder = sp.GetRequiredService<TCommands>();
                return CommandContractValidation.ValidateResolvedCommand(id, commandSelector(holder));
            })));
        return this;
    }

    public ICommandBuilder Add<TCommands>(Action<ICommandBuilder<TCommands>> configure)
        where TCommands : class
    {
        ArgumentNullException.ThrowIfNull(configure);
        RejectSlotOrViewModelType(typeof(TCommands));
        owner.AddServiceConfigurator(static services => services.TryAddSingleton<TCommands>());
        configure(new RootTypedCommandBuilder<TCommands>(this));
        return this;
    }

    private static void RejectSlotOrViewModelType(Type targetType)
    {
        if (typeof(IViewModel).IsAssignableFrom(targetType) || typeof(IDocument).IsAssignableFrom(targetType))
        {
            throw new InvalidOperationException(
                $"Type '{targetType.FullName}' is a presentation view model or document and cannot be registered on root builder.Commands. " +
                "Register view-scoped commands on AddEditor, AddViewTab, AddToolWindow, or AddContextualToolWindow, or move global commands to a dedicated command service.");
        }
    }
}

internal sealed class RootTypedCommandBuilder<TCommands>(RootCommandBuilder root) : ICommandBuilder<TCommands>
    where TCommands : class
{
    public ICommandBuilder<TCommands> Add(
        string localName,
        Func<TCommands, ICommand> commandSelector,
        CommandOptions options)
    {
        root.Add(localName, commandSelector, options);
        return this;
    }
}

internal sealed class ScopedTargetCommandBuilder<TTarget>(
    ExtensionBuilder owner,
    CommandScope scope) : ICommandBuilder<TTarget>
    where TTarget : class
{
    public ICommandBuilder<TTarget> Add(
        string localName,
        Func<TTarget, ICommand> commandSelector,
        CommandOptions options)
    {
        ArgumentNullException.ThrowIfNull(commandSelector);
        ArgumentNullException.ThrowIfNull(options);

        var id = new CommandId(owner.Qualify(localName));
        var titleKey = ExtensionApplicationBuilderExtensions.RequireKey(options.Title, nameof(options.Title));
        var descKey = ExtensionApplicationBuilderExtensions.ValidateOptionalKey(options.Description, nameof(options.Description));
        var keyBindings = ExtensionApplicationBuilderExtensions.ValidateKeyBindings(options.KeyBindings);

        owner.AddCommand(new CommandRegistration(
            id,
            scope,
            typeof(TTarget),
            titleKey,
            descKey,
            options.Icon,
            options.Order,
            keyBindings,
            new TargetCommandAccessor(target => CommandContractValidation.ValidateResolvedCommand(id, commandSelector((TTarget)target)))));
        return this;
    }
}
