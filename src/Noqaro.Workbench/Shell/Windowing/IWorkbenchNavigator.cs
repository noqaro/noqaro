using Noqaro.Extensibility;
using Noqaro.Workbench.Features.About;
using Noqaro.Workbench.Features.Settings;
using R3;

namespace Noqaro.Workbench.Shell.Windowing;

public sealed class ExtensionFocusRequestStore : IDisposable
{
    private readonly ReactiveProperty<ExtensionId?> _pending = new(null);

    public ReadOnlyReactiveProperty<ExtensionId?> Pending => _pending;

    public void Request(ExtensionId extensionId) => _pending.Value = extensionId;

    public void Clear() => _pending.Value = null;

    public void Dispose() => _pending.Dispose();
}

public interface IWorkbenchNavigator : IHostNavigator
{
    Task ShowAboutAsync(CancellationToken cancellationToken = default);
}

internal sealed class WorkbenchNavigator(
    WorkbenchWindowHost windowHost,
    IViewTabs viewTabs,
    IToolWindows toolWindows,
    SettingsDialogLauncher settingsDialog,
    IUiDispatcher ui,
    ExtensionFocusRequestStore extensionFocusRequests,
    AboutDialogLauncher aboutLauncher) : IWorkbenchNavigator
{
    public Task FocusWindowAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return windowHost.Window is null
            ? Task.CompletedTask
            : ui.InvokeAsync(windowHost.Activate);
    }

    public async Task OpenExtensionsAsync(
        ExtensionId? focusExtensionId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await ui.InvokeAsync(async () =>
        {
            windowHost.Activate();
            if (focusExtensionId is { } id)
                extensionFocusRequests.Request(id);
            await viewTabs.OpenAsync(KnownWorkbenchIds.ViewTabs.Extensions);
        }).ConfigureAwait(false);
    }

    public async Task OpenKnowledgeBaseAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await ui.InvokeAsync(() => viewTabs.OpenAsync(KnownWorkbenchIds.ViewTabs.KnowledgeBase))
            .ConfigureAwait(false);
    }

    public async Task<bool> OpenSettingsAsync(
        SettingsPageId pageId,
        SettingId? highlightSettingId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var targetKey = highlightSettingId?.Value ?? pageId.Value;
        await ui.InvokeAsync(() => settingsDialog.ShowOrActivateAsync(targetKey, cancellationToken))
            .ConfigureAwait(false);
        return true;
    }

    public async Task<bool> OpenToolWindowAsync(
        ToolWindowId toolWindowId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await ui.InvokeAsync(() => toolWindows.Show(toolWindowId))
            .ConfigureAwait(false);
    }

    public async Task OpenExternalUrlAsync(Uri url, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await ui.InvokeAsync(async () =>
        {
            if (windowHost.Window is { } window)
                await window.Launcher.LaunchUriAsync(url);
        }).ConfigureAwait(false);
    }

    public Task ShowAboutAsync(CancellationToken cancellationToken = default) =>
        ui.InvokeAsync(() => aboutLauncher.ShowAboutAsync(cancellationToken));
}
