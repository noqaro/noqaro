using Avalonia.Layout;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Dialogs;

namespace Noqaro.Workbench.FileSystem;

internal static class FileSystemProviderPrompt
{
    public static async Task<bool> EnsureProviderSelectedAsync(
        FileSystemRegistry fileSystems,
        ResourceScheme scheme,
        IWorkbenchPrompts prompts,
        ILocalization localization,
        CancellationToken ct = default)
    {
        if (!fileSystems.IsAmbiguous(scheme))
            return true;

        var candidates = fileSystems.GetProviders(scheme);
        if (candidates.Length < 2)
            return true;

        var items = candidates.Select(candidate =>
        {
            var title = localization[candidate.Entry.DisplayName];
            var icon = WorkbenchIcons.CreateIcon(candidate.Entry.Icon, size: 15, fallback: IntellijIcons.Nodes.Folder);
            icon.VerticalAlignment = VerticalAlignment.Center;
            return new QuickPickItem<FileSystemProviderOption>(
                Value: candidate,
                Title: title,
                Detail: candidate.Owner.Value,
                Tooltip: $"{title} ({candidate.Owner.Value})",
                IconContent: icon);
        }).ToArray();

        var pick = await prompts.PickAsync(
            items,
            new QuickPickOptions<FileSystemProviderOption>
            {
                Title = localization.Format(L10n.FsChooseProviderTitle, ("scheme", scheme.Value)),
                Subtitle = $"{scheme.Value}://",
                SearchPlaceholder = localization.Format(L10n.FsChooseProviderTitle, ("scheme", scheme.Value)),
                Width = 420,
                InitialSelection = items[0]
            },
            ct).ConfigureAwait(false);

        if (pick.Value is not QuickPickSelected<FileSystemProviderOption> selected)
            return false;

        return await fileSystems.SelectProviderAsync(scheme, selected.Item.Value.Owner, ct).ConfigureAwait(false);
    }
}
