using System.Collections.Immutable;
using System.ComponentModel;
using System.IO.Pipelines;
using System.Reflection;
using System.Windows.Input;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using PolyType;
using R3;
using StreamJsonRpc;
using Zio;

namespace Noqaro.Extensibility.Modules;

[EditorBrowsable(EditorBrowsableState.Never)]
public interface IToolWindowContextResolver
{
    IToolWindowContext ResolveToolWindow(ToolWindowId id, ToolWindowLocation location);
    IContextualToolWindowContext ResolveContextualToolWindow(ContextualToolWindowId id);
}

[EditorBrowsable(EditorBrowsableState.Never)]
public interface IDocumentHostCallbacks
{
    void SetTitle(LocalizedText? customTitle);
    void SetContentReadOnly(bool isReadOnly);
}

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record UntypedDocumentRead(object? Content);

[EditorBrowsable(EditorBrowsableState.Never)]
public union UntypedDocumentReadResult(UntypedDocumentRead, DocumentReadRejected);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class DocumentActivation : IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;
    private readonly ReactiveProperty<ResourceUri> _resource;
    private readonly ReactiveProperty<bool> _isReadOnly;
    private readonly CancellationTokenSource _closedCts;
    private int _disposed;

    internal DocumentActivation(
        IDocument document,
        AsyncServiceScope scope,
        ReactiveProperty<ResourceUri> resource,
        ReactiveProperty<bool> isReadOnly,
        CancellationTokenSource closedCts)
    {
        Document = document;
        _scope = scope;
        _resource = resource;
        _isReadOnly = isReadOnly;
        _closedCts = closedCts;
    }

    public IDocument Document { get; }
    public CancellationToken Closed => _closedCts.Token;

    public void UpdateResource(ResourceUri next)
    {
        if (Volatile.Read(ref _disposed) == 0)
            _resource.Value = next;
    }

    public void UpdateIsReadOnly(bool next)
    {
        if (Volatile.Read(ref _disposed) == 0)
            _isReadOnly.Value = next;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _closedCts.Cancel();

        try
        {
            await Document.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await _scope.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _closedCts.Dispose();
                _resource.Dispose();
                _isReadOnly.Dispose();
            }
        }
    }
}

[EditorBrowsable(EditorBrowsableState.Never)]
public interface IDocumentRuntimeAdapter
{
    Type DocumentType { get; }
    Type FormatType { get; }
    Type ContentType { get; }
    bool CanCreateNew { get; }
    bool SupportsInPlaceReload { get; }

    object? CreateInitialContent(ResourceUri resource);

    Task<UntypedDocumentReadResult> ReadAsync(
        IServiceProvider services,
        ResourceUri resource,
        Stream input,
        CancellationToken cancellationToken);

    DocumentActivation ActivateDocument(
        IServiceProvider services,
        DocumentId id,
        ResourceUri initialResource,
        bool initialIsReadOnly,
        object? initialContent,
        IDocumentHostCallbacks callbacks);

    object? ExportContent(IDocument document);

    bool TryReloadInPlace(IDocument document, object? content);

    Task WriteAsync(
        IServiceProvider services,
        object? content,
        ResourceUri destination,
        Stream output,
        CancellationToken cancellationToken);
}

internal sealed class DocumentRuntimeAdapter<TDocument, TFormat, TContent> : IDocumentRuntimeAdapter
    where TDocument : class, IDocument<TContent>
    where TFormat : class, IDocumentFormat<TContent>
{
    public static DocumentRuntimeAdapter<TDocument, TFormat, TContent> Instance { get; } = new();

    private static readonly Func<ResourceUri, TContent>? InitialContentFactory = CreateInitialContentFactory();

    private DocumentRuntimeAdapter() { }

    public Type DocumentType => typeof(TDocument);
    public Type FormatType => typeof(TFormat);
    public Type ContentType => typeof(TContent);
    public bool CanCreateNew => InitialContentFactory is not null;
    public bool SupportsInPlaceReload => typeof(IReloadableDocument<TContent>).IsAssignableFrom(typeof(TDocument));

    public object? CreateInitialContent(ResourceUri resource) =>
        InitialContentFactory is { } factory
            ? factory(resource)
            : throw new NotSupportedException($"Document '{typeof(TDocument).FullName}' does not implement ICreatableDocument<{typeof(TContent).Name}>.");

    public async Task<UntypedDocumentReadResult> ReadAsync(
        IServiceProvider services,
        ResourceUri resource,
        Stream input,
        CancellationToken cancellationToken)
    {
        var format = ResolveFormat(services);
        var result = await format.ReadAsync(resource, input, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            DocumentRead<TContent>(var content) => new UntypedDocumentRead(content),
            DocumentReadRejected rejected => rejected
        };
    }

    public DocumentActivation ActivateDocument(
        IServiceProvider services,
        DocumentId id,
        ResourceUri initialResource,
        bool initialIsReadOnly,
        object? initialContent,
        IDocumentHostCallbacks callbacks)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(callbacks);

        var scope = services.CreateAsyncScope();
        var resourceProp = new ReactiveProperty<ResourceUri>(initialResource);
        var isReadOnlyProp = new ReactiveProperty<bool>(initialIsReadOnly);
        var closedCts = new CancellationTokenSource();
        try
        {
            var typedContent = (TContent)initialContent!;
            var context = new DocumentSlotContext<TContent>(
                id,
                typedContent,
                resourceProp,
                isReadOnlyProp,
                closedCts.Token,
                callbacks);
            var scopedSp = new DocumentContextServiceProvider<TContent>(scope.ServiceProvider, context);
            var doc = ActivatorUtilities.CreateInstance<TDocument>(scopedSp);
            if (!doc.Version.CurrentValue.IsValid)
            {
                doc.DisposeAsync().AsTask().GetAwaiter().GetResult();
                throw new InvalidOperationException(
                    $"Document '{typeof(TDocument).FullName}' must initialize {nameof(IDocument.Version)} with {nameof(ContentVersion)}.{nameof(ContentVersion.Next)}().");
            }

            return new DocumentActivation(doc, scope, resourceProp, isReadOnlyProp, closedCts);
        }
        catch
        {
            closedCts.Dispose();
            resourceProp.Dispose();
            isReadOnlyProp.Dispose();
            scope.Dispose();
            throw;
        }
    }

    public object? ExportContent(IDocument document) =>
        ((TDocument)document).ExportContent();

    public bool TryReloadInPlace(IDocument document, object? content)
    {
        if (document is not IReloadableDocument<TContent> reloadable)
            return false;

        reloadable.Reload((TContent)content!);
        if (!document.Version.CurrentValue.IsValid)
        {
            throw new InvalidOperationException(
                $"Document '{typeof(TDocument).FullName}' produced an invalid {nameof(ContentVersion)} during {nameof(IReloadableDocument<TContent>.Reload)}.");
        }

        return true;
    }

    public Task WriteAsync(
        IServiceProvider services,
        object? content,
        ResourceUri destination,
        Stream output,
        CancellationToken cancellationToken)
    {
        var format = ResolveFormat(services);
        return format.WriteAsync((TContent)content!, destination, output, cancellationToken);
    }

    private static TFormat ResolveFormat(IServiceProvider services) =>
        services.GetRequiredService<TFormat>();

    private static Func<ResourceUri, TContent>? CreateInitialContentFactory()
    {
        if (!typeof(ICreatableDocument<TContent>).IsAssignableFrom(typeof(TDocument)))
            return null;

        var method = typeof(DocumentRuntimeAdapter<TDocument, TFormat, TContent>)
            .GetMethod(nameof(InvokeCreateInitialContent), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(typeof(TDocument));
        return method.CreateDelegate<Func<ResourceUri, TContent>>();
    }

    private static TContent InvokeCreateInitialContent<TCreatable>(ResourceUri resource)
        where TCreatable : ICreatableDocument<TContent> =>
        TCreatable.CreateInitialContent(resource);
}

internal sealed class DocumentSlotContext<TContent>(
    DocumentId id,
    TContent initialContent,
    ReadOnlyReactiveProperty<ResourceUri> resource,
    ReadOnlyReactiveProperty<bool> isReadOnly,
    CancellationToken closed,
    IDocumentHostCallbacks callbacks) : IDocumentContext<TContent>
{
    public DocumentId Id { get; } = id;
    public TContent InitialContent { get; } = initialContent;
    public ReadOnlyReactiveProperty<ResourceUri> Resource { get; } = resource;
    public ReadOnlyReactiveProperty<bool> IsReadOnly { get; } = isReadOnly;
    public CancellationToken Closed { get; } = closed;

    public void SetTitle(LocalizedText title)
    {
        switch (title.Value)
        {
            case LocalizationKey key:
                if (!key.IsInitialized)
                    throw new ArgumentException("LocalizationKey must be initialized.", nameof(title));
                callbacks.SetTitle(key);
                break;
            case string s:
                ArgumentException.ThrowIfNullOrWhiteSpace(s, nameof(title));
                callbacks.SetTitle(s.Trim());
                break;
            default:
                throw new ArgumentException("Title must not be empty.", nameof(title));
        }
    }

    public void ResetTitle() => callbacks.SetTitle(null);

    public void SetReadOnly(bool isReadOnlyValue) => callbacks.SetContentReadOnly(isReadOnlyValue);
}

internal sealed class DocumentContextServiceProvider<TContent>(
    IServiceProvider inner,
    IDocumentContext<TContent> context) : IServiceProvider
{
    public object? GetService(Type serviceType) =>
        serviceType == typeof(IDocumentContext<TContent>) || serviceType == typeof(IDocumentContext)
            ? context
            : inner.GetService(serviceType);
}

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ViewActivation(
    object viewModel,
    Func<Control> createView,
    bool ownsViewModel = true,
    AsyncServiceScope? scope = null) : IAsyncDisposable
{
    private Control? _createdView;
    private int _disposed;

    public object ViewModel => viewModel;
    public Control? CreatedView => _createdView;

    public Control CreateView()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _createdView ??= createView();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try
        {
            if (_createdView is not null && !ReferenceEquals(_createdView, viewModel))
            {
                if (_createdView is IAsyncDisposable asyncView)
                    await asyncView.DisposeAsync().ConfigureAwait(false);
                else if (_createdView is IDisposable disposableView)
                    disposableView.Dispose();
            }
        }
        finally
        {
            try
            {
                if (ownsViewModel)
                {
                    if (viewModel is IAsyncDisposable asyncVm)
                        await asyncVm.DisposeAsync().ConfigureAwait(false);
                    else if (viewModel is IDisposable disposableVm)
                        disposableVm.Dispose();
                }
            }
            finally
            {
                if (scope is { } serviceScope)
                    await serviceScope.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record WorkbenchCommandScope
{
    private WorkbenchCommandScope() { }
    public static WorkbenchCommandScope Instance { get; } = new();
}

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record EditorCommandScope(EditorId EditorId);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record ViewTabCommandScope(ViewTabId ViewTabId);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record ToolWindowCommandScope(ToolWindowId ToolWindowId);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record ContextualToolWindowCommandScope(ContextualToolWindowId ContextualToolWindowId);

[EditorBrowsable(EditorBrowsableState.Never)]
public union CommandScope(
    WorkbenchCommandScope,
    EditorCommandScope,
    ViewTabCommandScope,
    ToolWindowCommandScope,
    ContextualToolWindowCommandScope) : IEquatable<CommandScope>
{
    public static CommandScope Workbench { get; } = WorkbenchCommandScope.Instance;

    public bool Equals(CommandScope other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is CommandScope other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(CommandScope left, CommandScope right) => left.Equals(right);
    public static bool operator !=(CommandScope left, CommandScope right) => !left.Equals(right);
}

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record GlobalCommandAccessor(Func<IServiceProvider, ICommand> Factory);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record TargetCommandAccessor(Func<object, ICommand> Selector);

[EditorBrowsable(EditorBrowsableState.Never)]
public union CommandAccessor(GlobalCommandAccessor, TargetCommandAccessor);

internal static class CommandContractValidation
{
    public static ICommand ValidateResolvedCommand(CommandId id, ICommand? command)
    {
        if (command is null)
            throw new InvalidOperationException($"Command '{id}' resolved to a null ICommand instance.");

        foreach (var iface in command.GetType().GetInterfaces())
        {
            if (iface.IsGenericType &&
                iface.GetGenericTypeDefinition() == typeof(CommunityToolkit.Mvvm.Input.IRelayCommand<>))
            {
                throw new InvalidOperationException(
                    $"Command '{id}' resolved to parameterized command '{command.GetType().FullName}'. Workbench commands must be parameterless.");
            }
        }

        return command;
    }
}

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record CommandRegistration(
    CommandId Id,
    CommandScope Scope,
    Type TargetType,
    LocalizationKey Title,
    LocalizationKey? Description,
    IconSource Icon,
    int Order,
    ImmutableArray<string> KeyBindings,
    CommandAccessor Accessor);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record ToolWindowRegistration(
    ToolWindowId Id,
    Type ViewModelType,
    Type ViewType,
    LocalizationKey Title,
    LocalizationKey? Description,
    ToolWindowLocation Location,
    IconSource Icon,
    int Order,
    bool IsVisibleByDefault,
    Func<IServiceProvider, ViewActivation> Factory);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record ViewTabRegistration(
    ViewTabId Id,
    Type ViewModelType,
    Type ViewType,
    LocalizationKey Title,
    IconSource Icon,
    Func<IServiceProvider, IViewTabContext, ViewActivation> Factory);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record ContextualToolWindowRegistration(
    ContextualToolWindowId Id,
    Type ViewModelType,
    Type ViewType,
    LocalizationKey Title,
    IconSource Icon,
    int Order,
    Func<IServiceProvider, IContextualToolWindow> ViewModelFactory,
    Func<IServiceProvider, IContextualToolWindow, ViewActivation> ViewFactory);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record SettingsPageRegistration(
    SettingsPageId Id,
    Type ViewModelType,
    Type ViewType,
    LocalizationKey Title,
    LocalizationKey Description,
    SettingsPageLayout Layout,
    int Order,
    Func<IServiceProvider, ISettingsPageContext, ViewActivation> Factory);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record DocumentRegistration(
    DocumentModelId Id,
    Type DocumentType,
    Type FormatType,
    Type ContentType,
    LocalizationKey DisplayName,
    IDocumentRuntimeAdapter Adapter);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record EditorRegistration(
    EditorId Id,
    Type SessionType,
    Type ViewType,
    DocumentModelId ModelId,
    Type? ExpectedDocumentType,
    LocalizationKey DisplayName,
    bool SupportsConcurrentEditors,
    IconSource Icon,
    ImmutableArray<string> FileAssociations,
    Func<IServiceProvider, IDocument, IEditorContext, ViewActivation> SessionFactory);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record FileSystemRegistration(
    ResourceScheme Scheme,
    Type Type,
    LocalizationKey DisplayName,
    IconSource Icon,
    Func<IServiceProvider, CancellationToken, Task<IFileSystemAsync>> Factory);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record UriHandlerRegistration(
    Type Type,
    Func<IServiceProvider, object> Factory);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record AccountProviderRegistration(
    AccountProviderId Id,
    Type Type,
    LocalizationKey DisplayName,
    bool SupportsMultipleAccounts,
    IconSource Icon,
    Func<IServiceProvider, object> Factory);

[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record ProfferedRpcRegistration(
    ServiceMoniker Moniker,
    string? Description,
    ITypeShape ContractShape,
    Type ServiceType,
    Func<IServiceProvider, object> ResolveServer,
    Func<IDuplexPipe, object, bool, JsonRpc> AttachServerPipe);
