using System.Collections.Immutable;
using Noqaro.Workbench.Workspace;
using Noqaro.Extensibility;
using Zio;

namespace Noqaro.Workbench.Shell.Pickers;

public sealed record PickDirectory;
public sealed record PickFile(string? ExtensionFilter = null);
public sealed record SaveFile(ResourceUri? SuggestedTarget = null);

public union PathPickerMode(PickDirectory, PickFile, SaveFile);

public sealed record PathPickerRequest(
    string Title,
    PathPickerMode Mode,
    string? ConfirmText = null,
    PathPickerAttribution? Attribution = null,
    ResourceScheme? InitialScheme = null,
    ImmutableArray<ResourceScheme> AllowedSchemes = default,
    ImmutableArray<string> AllowedExtensions = default,
    UPath? InitialDirectory = null);

public interface IPathPickerService
{
    Task<ResourceUri?> PickAsync(PathPickerRequest request);
}
