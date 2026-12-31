using Avalonia.Controls;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Jewel.Controls;
using Noqaro.Kernel.Accounts;
using Noqaro.Kernel.Activation;
using Noqaro.Kernel.Diagnostics;
using Noqaro.Kernel.FileSystem;
using Noqaro.Kernel.Knowledge;
using Noqaro.Kernel.Localization;
using Noqaro.Kernel.Messaging;
using Noqaro.Kernel.Notifications;
using Noqaro.Kernel.Privacy;
using Noqaro.Kernel.Secrets;
using Noqaro.Kernel.Settings;
using Noqaro.Kernel.Workspaces;
using R3;
using Zio;

namespace Noqaro.Kernel.Extensibility;

public sealed record PathPickerAttribution(
    ExtensionId ExtensionId,
    ScopedLocalizationKey ExtensionDisplayName);

public interface IFilePickerPrompts
{
    Task<ResourceUri?> PickFileAsync(FilePickerOptions options, PathPickerAttribution? attribution = null);
    Task<ResourceUri?> PickSaveFileAsync(SaveFilePickerOptions options, PathPickerAttribution? attribution = null);
    Task<ResourceUri?> PickFolderAsync(FolderPickerOptions options, PathPickerAttribution? attribution = null);
}

public sealed class NullFilePickerPrompts : IFilePickerPrompts
{
    private NullFilePickerPrompts() { }
    public static NullFilePickerPrompts Instance { get; } = new();

    public Task<ResourceUri?> PickFileAsync(FilePickerOptions options, PathPickerAttribution? attribution = null) =>
        Task.FromResult<ResourceUri?>(null);

    public Task<ResourceUri?> PickSaveFileAsync(SaveFilePickerOptions options, PathPickerAttribution? attribution = null) =>
        Task.FromResult<ResourceUri?>(null);

    public Task<ResourceUri?> PickFolderAsync(FolderPickerOptions options, PathPickerAttribution? attribution = null) =>
        Task.FromResult<ResourceUri?>(null);
}

public sealed class ExtensionFilePicker(
    ExtensionId extensionId,
    ScopedLocalizationKey displayName,
    IFilePickerPrompts prompts,
    FileSystemRegistry fileSystems) : IFilePicker
{
    private readonly PathPickerAttribution _attribution = new(extensionId, displayName);

    public async Task<FilePickResult> PickFileAsync(FilePickerOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var picked = await prompts.PickFileAsync(options ?? new FilePickerOptions(), _attribution).ConfigureAwait(false);
        return ResolveFile(picked);
    }

    public async Task<FilePickResult> PickSaveFileAsync(SaveFilePickerOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var picked = await prompts.PickSaveFileAsync(options ?? new SaveFilePickerOptions(), _attribution).ConfigureAwait(false);
        return ResolveFile(picked);
    }

    public async Task<FolderPickResult> PickFolderAsync(FolderPickerOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var picked = await prompts.PickFolderAsync(options ?? new FolderPickerOptions(), _attribution).ConfigureAwait(false);
        if (picked is not { } uri)
            return PickCanceled.Instance;

        var fs = fileSystems.Find(uri.Scheme);
        if (fs is null)
            return new PickDenied($"File system scheme '{uri.Scheme}' is not registered.");

        var name = uri.Path.GetName();
        return new FolderPicked(uri, string.IsNullOrEmpty(name) ? uri.Scheme.Value : name, new DirectoryEntryAsync(fs, uri.Path));
    }

    private FilePickResult ResolveFile(ResourceUri? picked)
    {
        if (picked is not { } uri)
            return PickCanceled.Instance;

        var fs = fileSystems.Find(uri.Scheme);
        if (fs is null)
            return new PickDenied($"File system scheme '{uri.Scheme}' is not registered.");

        var name = uri.Path.GetName();
        return new FilePicked(uri, string.IsNullOrEmpty(name) ? uri.ToString() : name, new FileEntryAsync(fs, uri.Path));
    }
}

public interface IExtensionUiHost
{
    IEditors CreateEditors(ExtensionId extensionId);
    IViewTabs CreateViewTabs(ExtensionId extensionId);
    IToolWindows ToolWindows { get; }
    IToolWindowContextResolver ToolWindowContexts { get; }
    IDialogs CreateDialogs(ExtensionId extensionId, ScopedLocalizationKey displayName);
    IClipboard Clipboard { get; }
    IFilePickerPrompts FilePickerPrompts { get; }
}

public sealed class NullExtensionUiHost : IExtensionUiHost
{
    private NullExtensionUiHost() { }
    public static NullExtensionUiHost Instance { get; } = new();

    public IEditors CreateEditors(ExtensionId extensionId) => NullEditors.Instance;
    public IViewTabs CreateViewTabs(ExtensionId extensionId) => NullViewTabs.Instance;
    public IToolWindows ToolWindows => NullToolWindows.Instance;
    public IToolWindowContextResolver ToolWindowContexts => NullToolWindowContextResolver.Instance;
    public IDialogs CreateDialogs(ExtensionId extensionId, ScopedLocalizationKey displayName) => NullDialogs.Instance;
    public IClipboard Clipboard => NullClipboard.Instance;
    public IFilePickerPrompts FilePickerPrompts => NullFilePickerPrompts.Instance;

    private sealed class NullEditors : IEditors
    {
        public static NullEditors Instance { get; } = new();
        private readonly ReactiveProperty<ActiveEditor> _active = new(NoActiveEditor.Instance);
        public ReadOnlyReactiveProperty<ActiveEditor> Active => _active;
        public Task<EditorShowResult> ShowAsync(DocumentId documentId, EditorId editorId) =>
            Task.FromResult<EditorShowResult>(new EditorShowRejected("Headless mode does not host UI editor tabs."));
        public Task<EditorShowResult> ShowAsync<TSession>(DocumentId documentId) where TSession : class, IEditorSession =>
            Task.FromResult<EditorShowResult>(new EditorShowRejected("Headless mode does not host UI editor tabs."));
        public Task<ResourceOpenResult> OpenAsync(ResourceUri resource, bool chooseEditor = false, CancellationToken cancellationToken = default) =>
            Task.FromResult<ResourceOpenResult>(new ResourceOpenFailed(ResourceOpenFailureKind.NoAvailableEditor, "Headless mode does not host UI editor tabs."));
        public Task<bool> CloseAsync(DocumentId documentId, EditorId? editorId = null) => Task.FromResult(true);
        public Task<bool> CloseAllAsync() => Task.FromResult(true);
    }

    private sealed class NullViewTabs : IViewTabs
    {
        public static NullViewTabs Instance { get; } = new();
        private static readonly ReadOnlyReactiveProperty<bool> AlwaysClosed = new ReactiveProperty<bool>(false);
        private readonly ReactiveProperty<ActiveViewTab> _active = new(NoActiveViewTab.Instance);
        public ReadOnlyReactiveProperty<ActiveViewTab> Active => _active;
        public Task<bool> OpenAsync(ViewTabId id, string instanceKey = "") => Task.FromResult(false);
        public Task<bool> OpenAsync<TViewModel>(string instanceKey = "") where TViewModel : class, IViewTab => Task.FromResult(false);
        public Task<bool> CloseAsync(ViewTabId id, string instanceKey = "") => Task.FromResult(false);
        public Task<bool> CloseAsync<TViewModel>(string instanceKey = "") where TViewModel : class, IViewTab => Task.FromResult(false);
        public ReadOnlyReactiveProperty<bool> ObserveOpen(ViewTabId id, string instanceKey = "") => AlwaysClosed;
        public ReadOnlyReactiveProperty<bool> ObserveOpen<TViewModel>(string instanceKey = "") where TViewModel : class, IViewTab => AlwaysClosed;
    }

    private sealed class NullToolWindows : IToolWindows
    {
        public static NullToolWindows Instance { get; } = new();
        private static readonly ReadOnlyReactiveProperty<bool> AlwaysClosed = new ReactiveProperty<bool>(false);
        public bool Show(ToolWindowId id) => false;
        public bool Show<TViewModel>() where TViewModel : class, IToolWindow => false;
        public void Hide(ToolWindowId id) { }
        public void Hide<TViewModel>() where TViewModel : class, IToolWindow { }
        public ReadOnlyReactiveProperty<bool> ObserveOpen(ToolWindowId id) => AlwaysClosed;
        public ReadOnlyReactiveProperty<bool> ObserveOpen<TViewModel>() where TViewModel : class, IToolWindow => AlwaysClosed;
    }

    private sealed class NullToolWindowContextResolver : IToolWindowContextResolver
    {
        public static NullToolWindowContextResolver Instance { get; } = new();
        private static readonly ReadOnlyReactiveProperty<bool> AlwaysClosed = new ReactiveProperty<bool>(false);

        public IToolWindowContext ResolveToolWindow(ToolWindowId id, ToolWindowLocation location) =>
            new StubToolWindowContext(id, location);

        public IContextualToolWindowContext ResolveContextualToolWindow(ContextualToolWindowId id) =>
            new StubContextualContext(id);

        private sealed class StubToolWindowContext(ToolWindowId id, ToolWindowLocation location) : IToolWindowContext
        {
            public ToolWindowId Id => id;
            public ToolWindowLocation Location => location;
            public ReadOnlyReactiveProperty<bool> IsOpen => AlwaysClosed;
            public ToolWindowChrome Chrome { get; } = new();
            public CancellationToken Closed => CancellationToken.None;
            public void Show() { }
            public void Hide() { }
        }

        private sealed class StubContextualContext(ContextualToolWindowId id) : IContextualToolWindowContext
        {
            public ContextualToolWindowId Id => id;
            public ReadOnlyReactiveProperty<bool> IsOpen => AlwaysClosed;
            public ToolWindowChrome Chrome { get; } = new();
            public CancellationToken Closed => CancellationToken.None;
        }
    }

    private sealed class NullDialogs : IDialogs
    {
        public static NullDialogs Instance { get; } = new();
        public Task ShowMessageAsync(string message, string? title = null, MessageKind kind = MessageKind.Information, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<bool> ConfirmAsync(string message, string title, string? confirmText = null, string? cancelText = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
        public Task<string?> PromptAsync(string title, string? placeholder = null, string? initialValue = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
        public Task ShowContentAsync(string title, Control content, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<QuickPickResult<T>> PickAsync<T>(IReadOnlyList<QuickPickItem<T>> items, QuickPickOptions<T>? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<QuickPickResult<T>>(PickCanceled.Instance);
    }

    private sealed class NullClipboard : IClipboard
    {
        public static NullClipboard Instance { get; } = new();
        public Task<ClipboardTextResult> ReadTextAsync() =>
            Task.FromResult<ClipboardTextResult>(new ClipboardUnavailable("Headless mode has no system clipboard."));
        public Task<ClipboardWriteResult> WriteTextAsync(string text) =>
            Task.FromResult<ClipboardWriteResult>(new ClipboardUnavailable("Headless mode has no system clipboard."));
    }
}

public sealed record ExtensionHostServices(
    ContributionRegistry Contributions,
    FileSystemRegistry FileSystems,
    LocalizationService Localization,
    KnowledgeIndex KnowledgeIndex,
    SettingsService Settings,
    NotificationService Notifications,
    SecretVault Secrets,
    UriCallbackRegistry UriCallbacks,
    ServiceBroker ServiceBroker,
    AccountService Accounts,
    IDocuments Documents,
    WorkspaceService Workspaces,
    IKnowledgeBase KnowledgeBase,
    DiagnosticService Diagnostics,
    DeviceIdentityService DeviceIdentity,
    ILoggerFactory LoggerFactory,
    IRedactorProvider RedactorProvider,
    IExtensionUiHost UiHost);
