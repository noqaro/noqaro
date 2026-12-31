using Noqaro.Extensibility;

namespace Noqaro.Kernel;

public interface IHostNavigator
{
    Task FocusWindowAsync(CancellationToken cancellationToken = default);
    Task OpenExtensionsAsync(ExtensionId? focusExtensionId = null, CancellationToken cancellationToken = default);
    Task OpenKnowledgeBaseAsync(CancellationToken cancellationToken = default);
    Task<bool> OpenSettingsAsync(SettingsPageId pageId, SettingId? highlightSettingId = null, CancellationToken cancellationToken = default);
    Task<bool> OpenToolWindowAsync(ToolWindowId toolWindowId, CancellationToken cancellationToken = default);
    Task OpenExternalUrlAsync(Uri url, CancellationToken cancellationToken = default);
}

public sealed class NullHostNavigator : IHostNavigator
{
    private NullHostNavigator() { }
    public static NullHostNavigator Instance { get; } = new();

    public Task FocusWindowAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task OpenExtensionsAsync(ExtensionId? focusExtensionId = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task OpenKnowledgeBaseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<bool> OpenSettingsAsync(SettingsPageId pageId, SettingId? highlightSettingId = null, CancellationToken cancellationToken = default) => Task.FromResult(false);
    public Task<bool> OpenToolWindowAsync(ToolWindowId toolWindowId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    public Task OpenExternalUrlAsync(Uri url, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
