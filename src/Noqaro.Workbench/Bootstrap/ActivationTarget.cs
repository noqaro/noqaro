using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Workbench.Activation;
using Noqaro.Workbench.Features.Workspace;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.ToolWindows;
using Noqaro.Workbench.Shell.Windowing;
using Noqaro.Workbench.Workspace;

namespace Noqaro.Workbench.Bootstrap;

internal enum ActivationOrigin
{
    ColdStart,
    ExternalInstance,
    SystemEvent,
    WindowDrop
}

internal closed record ActivationTarget
{
    public sealed record AppUri(string RawUri) : ActivationTarget;
    public sealed record ExtensionPackage(ResourceUri PackageUri) : ActivationTarget;
    public sealed record WorkspaceManifest(ResourceUri ManifestUri) : ActivationTarget;
    public sealed record Document(ResourceUri FileUri) : ActivationTarget;
    public sealed record Ignored(string RawValue) : ActivationTarget;

    public static ActivationTarget Classify(
        string? rawTarget,
        ProductIdentity product,
        Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (string.IsNullOrWhiteSpace(rawTarget))
            return new Ignored(rawTarget ?? string.Empty);

        var trimmed = rawTarget.Trim();
        if (trimmed.StartsWith($"{product.UriScheme}:", StringComparison.OrdinalIgnoreCase))
            return new AppUri(trimmed);

        string fullPath;
        ResourceUri resource;
        try
        {
            fullPath = Path.GetFullPath(trimmed);
            resource = ResourceUri.FromLocalPath(fullPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new Ignored(trimmed);
        }

        var exists = fileExists ?? File.Exists;
        if (!exists(fullPath))
            return new Ignored(trimmed);

        if (fullPath.EndsWith(HostContract.PackageFileExtension, StringComparison.OrdinalIgnoreCase))
            return new ExtensionPackage(resource);

        if (fullPath.EndsWith(product.WorkspaceFileExtension, StringComparison.OrdinalIgnoreCase))
            return new WorkspaceManifest(resource);

        return new Document(resource);
    }
}

internal sealed class ActivationTargetDispatcher(
    ProductIdentity product,
    FileSystemRegistry fileSystems,
    AppUriDispatcher uriDispatcher,
    IEditors editors,
    IViewTabs viewTabs,
    WorkspaceService workspace,
    ToolWindowHost toolWindows,
    IUiDispatcher ui,
    WorkspaceManifestTransferService? workspaceTransfer = null)
{
    public async Task DispatchAsync(
        ImmutableArray<string> rawTargets,
        ActivationOrigin origin,
        CancellationToken cancellationToken = default)
    {
        if (rawTargets.IsDefaultOrEmpty)
            return;

        var hasLocalFileSystem = fileSystems.TryGet(ResourceScheme.File) is not null;
        var collapseEmptyLeftPane = origin is ActivationOrigin.ColdStart && rawTargets.Length == 1;

        foreach (var raw in rawTargets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (ActivationTarget.Classify(raw, product))
            {
                case ActivationTarget.AppUri(var uri):
                    await uriDispatcher.DispatchUriAsync(uri, cancellationToken).ConfigureAwait(false);
                    break;

                case ActivationTarget.ExtensionPackage(var packageUri) when hasLocalFileSystem:
                    await uriDispatcher.DispatchIntentAsync(
                        new InstallExtensionPackageIntent(packageUri),
                        cancellationToken).ConfigureAwait(false);
                    break;

                case ActivationTarget.WorkspaceManifest(var manifestUri)
                    when hasLocalFileSystem &&
                         origin is not ActivationOrigin.WindowDrop &&
                         workspaceTransfer is not null:
                {
                    var imported = await workspaceTransfer.ImportFromFileAsync(manifestUri, cancellationToken)
                        .ConfigureAwait(false);
                    if (imported is not null)
                    {
                        await ui.InvokeAsync(() =>
                            viewTabs.OpenAsync(KnownWorkbenchIds.ViewTabs.Workspaces))
                            .ConfigureAwait(false);
                    }
                    break;
                }

                case ActivationTarget.Document(var fileUri) when hasLocalFileSystem:
                {
                    var opened = await editors.OpenAsync(fileUri, chooseEditor: false, cancellationToken)
                        .ConfigureAwait(false);
                    if (collapseEmptyLeftPane && workspace.Current.IsEmpty && opened.Value is ResourceOpened)
                    {
                        if (toolWindows.IsLeftPaneVisible)
                            await ui.InvokeAsync(() => toolWindows.TogglePane(ToolWindowLocation.Left))
                                .ConfigureAwait(false);
                    }
                    break;
                }

                case ActivationTarget.ExtensionPackage:
                case ActivationTarget.WorkspaceManifest:
                case ActivationTarget.Document:
                case ActivationTarget.Ignored:
                    break;
            }
        }
    }
}
