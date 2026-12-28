using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls.Primitives;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Shell.Dialogs;
using Noqaro.Workbench.Shell.Threading;

namespace Noqaro.Workbench.Shell.Pickers;

internal sealed class ManagedPathPickerService(
    IDialogHost dialogs,
    FileSystemRegistry fileSystems,
    WorkspaceAccessPolicy workspace,
    EditorResolver editorResolver,
    SettingsService settings,
    WorkbenchUiStateStore uiState,
    ILocalization localization,
    IUiDispatcher ui,
    ContributionRegistry? contributions = null) : IPathPickerService
{
    private const int MaxRecentDirectories = 8;

    public async Task<ResourceUri?> PickAsync(PathPickerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var initialShowHidden = settings.Get(WorkbenchSettings.ShowHiddenFiles);
        var recentDirectories = uiState.RecentDirectories.CurrentValue;
        using var dialog = new PathPickerViewModel(
            fileSystems,
            workspace.PublicMounts,
            editorResolver,
            request,
            initialShowHidden,
            localization,
            ui,
            recentDirectories,
            contributions);

        var options = new DialogOptions
        {
            Title = request.Title,
            Width = 840,
            Height = 540,
            MinWidth = 640,
            MinHeight = 420,
            CanResize = true,
            Padding = new Thickness(0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsCloseButtonVisible = true
        };

        var picked = await dialogs
            .ShowCustomAsync<ResourceUri?>(new PathPickerDialog(), dialog, options)
            .ConfigureAwait(false);

        if (picked is { } chosen)
        {
            var directory = request.Mode.Value is PickDirectory
                ? chosen
                : new ResourceUri(chosen.Scheme, chosen.Path.GetParentOrRoot());
            await RecordRecentDirectoryAsync(directory).ConfigureAwait(false);
        }

        return picked;
    }

    private async Task RecordRecentDirectoryAsync(ResourceUri directory)
    {
        if (!directory.IsInitialized)
            return;

        var comparer = ResourceUri.CreateComparer(fileSystems.IsCaseSensitive);
        var existing = uiState.RecentDirectories.CurrentValue;
        var builder = ImmutableArray.CreateBuilder<ResourceUri>(MaxRecentDirectories);
        builder.Add(directory);

        if (!existing.IsDefaultOrEmpty)
        {
            foreach (var item in existing)
            {
                if (builder.Count >= MaxRecentDirectories)
                    break;
                if (item.IsInitialized && !comparer.Equals(item, directory))
                    builder.Add(item);
            }
        }

        await uiState.SetRecentDirectoriesAsync(builder.ToImmutable()).ConfigureAwait(false);
    }
}
