using System.Diagnostics.CodeAnalysis;
using Noqaro.Extensibility;
using Noqaro.Workbench.Runtime;

namespace Noqaro.Workbench.Extensibility;

public static class StaticExtensionMetadataReader
{
    public static ExtensionManifest ReadManifestFromAssembly(string assemblyPath, string? sdkRangeOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        var fullPath = Path.GetFullPath(assemblyPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Extension assembly not found: '{fullPath}'.", fullPath);

        if (!TryReadManifestFromAssembly(fullPath, out var manifest, sdkRangeOverride))
        {
            throw new InvalidDataException(
                $"Assembly '{fullPath}' does not declare valid [{SdkSymbolNames.ExtensionAttributeName}] metadata.");
        }

        return manifest;
    }

    public static bool TryReadManifestFromAssembly(
        string assemblyPath,
        [NotNullWhen(true)] out ExtensionManifest? manifest,
        string? sdkRangeOverride = null)
    {
        manifest = null;
        if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            return false;

        if (!ExtensionArchivePacker.TryReadAssemblyMetadata(assemblyPath, out var meta, sdkRangeOverride))
            return false;

        try
        {
            manifest = new ExtensionManifest(
                SchemaVersion: meta.SchemaVersion,
                Id: new ExtensionId(meta.Id),
                Version: meta.Version,
                DisplayName: ScopedLocalizationKey.Parse(meta.DisplayName),
                Publisher: meta.Publisher,
                License: meta.License,
                Support: meta.Support,
                SdkRange: meta.SdkRange,
                EntryAssembly: meta.EntryAssembly,
                EntryPointType: meta.EntryPointType,
                Description: meta.Description is not null ? ScopedLocalizationKey.Parse(meta.Description) : null,
                HomepageUrl: meta.HomepageUrl,
                ReadmeRelativePath: meta.ReadmeRelativePath,
                TermsRelativePath: meta.TermsRelativePath,
                RuntimeIdentifier: meta.RuntimeIdentifier,
                IconRelativePath: meta.IconRelativePath,
                ChangelogRelativePath: meta.ChangelogRelativePath,
                Dependencies: [.. meta.Dependencies.Select(static d => new ExtensionDependency(new ExtensionId(d.Id), ScopedLocalizationKey.Parse(d.Reason)))],
                Recommendations: [.. meta.Recommendations.Select(static r => new ExtensionRecommendation(new ExtensionId(r.Id), ScopedLocalizationKey.Parse(r.Reason)))]);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            manifest = null;
            return false;
        }
    }
}
