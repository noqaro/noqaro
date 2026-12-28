// Shared between Noqaro.Extensibility and Noqaro.Extensibility.Build via NOQARO_SHARED_INTERNAL.

namespace Noqaro.Extensibility;

#if !NOQARO_SHARED_INTERNAL
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public
#else
internal
#endif
static class SdkSymbolNames
{
    public const string ManifestFileName = "extension.manifest.json";
    public const string PackageFileExtension = ".noqaro-ext";

    public const string ExtensibilityNamespace = "Noqaro.Extensibility.";
    public const string ExtensionAttributeName = ExtensibilityNamespace + "ExtensionAttribute";
    public const string ExtensionDependencyAttributeName = ExtensibilityNamespace + "ExtensionDependencyAttribute";
    public const string ExtensionRecommendationAttributeName = ExtensibilityNamespace + "ExtensionRecommendationAttribute";
}
