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
        string? sdkRange = null)
    {
        var extId = new ExtensionId(id);
        return new(
            ExtensionManifest.CurrentSchemaVersion,
            extId,
            "1.0.0",
            DisplayName: new ScopedLocalizationKey(extId, "ext-name"),
            Publisher: "Test Publisher",
            License: "MIT",
            Support: "https://example.com/support",
            Description: description is null
                ? null
                : (ScopedLocalizationKey.TryParse(description, out var parsed)
                    ? parsed
                    : new ScopedLocalizationKey(extId, description)),
            SdkRange: sdkRange ?? HostContract.DefaultSdkRange,
            EntryAssembly: entryAssembly,
            EntryPointType: entryPointType,
            HomepageUrl: null,
            ReadmeRelativePath: null,
            TermsRelativePath: null);
    }
}
