using System.Text.Json;
using Noqaro.Extensibility;
using Noqaro.Workbench.Runtime;

namespace Noqaro.Workbench.Extensibility;

public static class ExtensionJson
{
    public static JsonSerializerOptions Options => ExtensionManifestJson.Options;
}

public static class ExtensionPackageBuilder
{
    public static (string PackagePath, ExtensionManifest Manifest) Pack(
        string buildOutputDirectory,
        string? outputPackagePath = null,
        string? projectDirectory = null,
        string? sdkRangeOverride = null,
        string? runtimeIdentifier = null)
    {
        var prepared = PrepareOrThrow(buildOutputDirectory, entryAssemblyPath: null, projectDirectory, sdkRangeOverride, runtimeIdentifier);
        var destination = ExtensionArchivePacker.PackArchive(prepared, outputPackagePath);
        ExtensionArchivePacker.WriteDirectoryManifestAtomically(prepared);

        var archiveManifestJson = prepared.ManifestNode.DeepClone();
        archiveManifestJson["EntryAssembly"] = $"lib/{prepared.EntryFileName}";
        var manifest = JsonSerializer.Deserialize<ExtensionManifest>(archiveManifestJson.ToJsonString(), ExtensionJson.Options)
            ?? throw new InvalidDataException("Invalid extension manifest JSON.");

        return (destination, manifest);
    }

    public static string WriteDirectoryManifest(
        string buildOutputDirectory,
        string? entryAssemblyPath = null,
        string? projectDirectory = null,
        string? sdkRangeOverride = null,
        string? runtimeIdentifier = null)
    {
        var prepared = PrepareOrThrow(buildOutputDirectory, entryAssemblyPath, projectDirectory, sdkRangeOverride, runtimeIdentifier);
        return ExtensionArchivePacker.WriteDirectoryManifestAtomically(prepared);
    }

    public static ExtensionManifest ReadManifestFromDirectory(string directory)
    {
        var fullDir = Path.GetFullPath(directory);
        var manifestPath = Path.Combine(fullDir, HostContract.ManifestFileName);
        if (File.Exists(manifestPath))
        {
            using var stream = new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<ExtensionManifest>(stream, ExtensionJson.Options)
                ?? throw new InvalidDataException($"Invalid manifest in '{manifestPath}'.");
        }

        var entryAssembly = ExtensionArchivePacker.FindEntryAssembly(fullDir)
            ?? throw new InvalidDataException($"No extension entry assembly found in '{directory}'.");
        var manifest = StaticExtensionMetadataReader.ReadManifestFromAssembly(entryAssembly);
        return manifest with
        {
            EntryAssembly = Path.GetFileName(entryAssembly)
        };
    }

    private static PreparedExtensionLayout PrepareOrThrow(
        string buildOutputDirectory,
        string? entryAssemblyPath,
        string? projectDirectory,
        string? sdkRangeOverride,
        string? runtimeIdentifier) =>
        ExtensionArchivePacker.Prepare(buildOutputDirectory, entryAssemblyPath, projectDirectory, sdkRangeOverride, runtimeIdentifier).Value switch
        {
            ExtensionLayoutPrepared ok => ok.Layout,
            ExtensionLayoutInvalid invalid => throw new InvalidDataException(
                string.Join(Environment.NewLine, invalid.Diagnostics.Select(static d => d.Message))),
            _ => throw new InvalidOperationException("Unexpected extension prepare result.")
        };
}
