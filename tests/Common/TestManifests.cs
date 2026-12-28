using Noqaro.Extensibility;

namespace Noqaro.Tests;

/// <summary>Builds valid manifests for tests; only the facts a test cares about need to be stated.</summary>
internal static class TestManifests
{
    public static ExtensionManifest Create(
        string id,
        string entryAssembly = "lib/Test.dll",
        string? description = null,
        string? entryPointType = null,
        string? sdkRange = null) =>
        new(
            ExtensionManifest.CurrentSchemaVersion,
            new ExtensionId(id),
            "1.0.0",
            DisplayName: id,
            Publisher: "Test Publisher",
            License: "MIT",
            Support: "https://example.com/support",
            Description: description,
            SdkRange: sdkRange ?? HostContract.DefaultSdkRange,
            EntryAssembly: entryAssembly,
            EntryPointType: entryPointType,
            HomepageUrl: null,
            ReadmeRelativePath: null,
            TermsRelativePath: null);
}
