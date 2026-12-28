using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Platform;
using Noqaro.Workbench.Secrets;

namespace Noqaro.Workbench.Extensibility;

internal static class ExtensionContainerBuilder
{
    public static ServiceProvider Build(
        CatalogExtensionEntry entry,
        LoadedExtensionModule module,
        RuntimeExtensionInfo extInfo,
        ExtensionHostBridge bridge,
        CancellationToken appStopping)
    {
        var extId = entry.Id;
        var extServices = new ServiceCollection();

        extServices.AddSingleton<IDocuments>(bridge.Documents);
        extServices.AddSingleton<IEditors>(_ => bridge.Editors.CreateScoped(extId));
        extServices.AddSingleton<IViewTabs>(_ => bridge.ViewTabs.CreateScoped(extId));
        extServices.AddSingleton<IToolWindows>(bridge.ToolWindows);
        extServices.AddSingleton<IToolWindowContextResolver>(bridge.ToolWindowContexts);
        extServices.AddSingleton<IDiagnostics>(bridge.Diagnostics);
        extServices.AddSingleton<IWorkspace>(_ => bridge.Workspace.CreateScoped(extId));
        extServices.AddSingleton<IDialogs>(
            bridge.Dialogs is Shell.Dialogs.IWorkbenchPrompts prompts
                ? prompts.CreateScoped(entry.DisplayName)
                : bridge.Dialogs);
        extServices.AddSingleton<IKnowledgeBase>(bridge.KnowledgeBase);
        extServices.AddSingleton<IClipboard>(bridge.Clipboard);

        extServices.AddSingleton<ILoggerFactory>(_ => new ExtensionScopedLoggerFactory(extId, bridge.LoggerFactory));
        extServices.TryAdd(ServiceDescriptor.Singleton(typeof(ILogger<>), typeof(Logger<>)));
        extServices.AddSingleton<IRedactorProvider>(bridge.RedactorProvider);

        extServices.AddSingleton(TimeProvider.System);
        extServices.AddSingleton<IExtensionInfo>(extInfo);
        extServices.AddSingleton<IExtensionStorage>(extInfo.Storage);
        extServices.AddSingleton<IServiceBroker>(_ => bridge.ServiceBroker.CreateScoped(extId));
        extServices.AddSingleton<ISettings>(_ => bridge.Settings.CreateScoped(extId));
        extServices.AddSingleton<ILocalization>(_ => bridge.Localization.CreateScoped(extId));
        extServices.AddSingleton<ISecrets>(_ => new ScopedSecretStore(extId, bridge.Secrets));
        extServices.AddSingleton<INotifications>(_ => bridge.Notifications.CreateScoped(extId, generation: 1, appStopping));
        extServices.AddSingleton<IUriCallbacks>(_ => bridge.UriTokens.CreateScoped(extId));
        extServices.AddSingleton<IAccounts>(_ => bridge.Accounts.CreateScoped(extId));
        extServices.AddSingleton<IFilePicker>(_ => new HostFilePicker(
            extId,
            entry.DisplayName,
            bridge.FilePickerPort,
            bridge.FileSystems));

        module.Configure(extServices);

        return extServices.BuildServiceProvider(
#if DEBUG
            new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true,
            }
#else
            new ServiceProviderOptions()
#endif
        );
    }

    private sealed class ExtensionScopedLoggerFactory(ExtensionId extensionId, ILoggerFactory inner) : ILoggerFactory
    {
        private readonly KeyValuePair<string, object?>[] _scope = [new("extension.id", extensionId.Value)];

        public void AddProvider(ILoggerProvider provider) { }

        public ILogger CreateLogger(string categoryName) =>
            new ExtensionScopedLogger(inner.CreateLogger(categoryName), _scope);

        public void Dispose() { }

        private sealed class ExtensionScopedLogger(ILogger target, KeyValuePair<string, object?>[] scope) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => target.BeginScope(state);
            public bool IsEnabled(LogLevel logLevel) => target.IsEnabled(logLevel);

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!target.IsEnabled(logLevel))
                    return;

                using (target.BeginScope(scope))
                    target.Log(logLevel, eventId, state, exception, formatter);
            }
        }
    }
}
