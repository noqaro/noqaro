using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Workspace
{
    public sealed record PathPickerAttribution(
        ExtensionId ExtensionId,
        ScopedLocalizationKey ExtensionDisplayName);
}

namespace Noqaro.Workbench.Platform
{
    public interface IFilePickerPort
    {
        Task<ResourceUri?> PickFileAsync(
            FilePickerOptions options,
            PathPickerAttribution? attribution = null);

        Task<ResourceUri?> PickSaveFileAsync(
            SaveFilePickerOptions options,
            PathPickerAttribution? attribution = null);

        Task<ResourceUri?> PickFolderAsync(
            FolderPickerOptions options,
            PathPickerAttribution? attribution = null);
    }
}
