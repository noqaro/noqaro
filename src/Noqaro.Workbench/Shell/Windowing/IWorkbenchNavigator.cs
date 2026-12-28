using Noqaro.Extensibility;
using Noqaro.Workbench.Features.About;
using Noqaro.Workbench.Shell.Threading;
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

public interface IWorkbenchNavigator
{
    Task ShowExtensionsAsync(
        ExtensionId? focusExtensionId,
        CancellationToken cancellationToken = default);

    Task ShowAboutAsync(CancellationToken cancellationToken = default);
}

internal sealed class WorkbenchNavigator(
    WorkbenchWindowHost windowHost,
    IViewTabs viewTabs,
    IUiDispatcher ui,
    ExtensionFocusRequestStore extensionFocusRequests,
    AboutDialogLauncher aboutLauncher) : IWorkbenchNavigator
{
    public async Task ShowExtensionsAsync(
        ExtensionId? focusExtensionId,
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

    public Task ShowAboutAsync(CancellationToken cancellationToken = default) =>
        ui.InvokeAsync(() => aboutLauncher.ShowAboutAsync(cancellationToken));
}
