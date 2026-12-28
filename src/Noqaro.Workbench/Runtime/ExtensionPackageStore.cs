using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Noqaro.Extensibility;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Runtime;
using Zio;

namespace Noqaro.Workbench.Extensibility;

public sealed class ExtensionPackageStore(AppHome home)
{
    public async Task<(ExtensionManifest Manifest, string Sha256)> InspectPackageArchiveAsync(
        IFileSystemAsync fileSystem,
        UPath packagePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        if (!await fileSystem.FileExistsAsync(packagePath, cancellationToken).ConfigureAwait(false))
            throw new FileNotFoundException($"Extension package not found: '{packagePath}'.", packagePath.FullName);

        if (!packagePath.FullName.EndsWith(HostContract.PackageFileExtension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected a '{HostContract.PackageFileExtension}' package archive.");

        await using var stream = await fileSystem.OpenFileAsync(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, cancellationToken).ConfigureAwait(false);
        var inspected = await ExtensionArchiveReader.InspectAsync(stream, cancellationToken).ConfigureAwait(false);
        return (DeserializeManifest(inspected.ManifestJson), inspected.Sha256);
    }

    public async Task<StagedPackage> StagePackageAsync(
        IFileSystemAsync fileSystem,
        UPath packagePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        if (!await fileSystem.FileExistsAsync(packagePath, cancellationToken).ConfigureAwait(false))
            throw new FileNotFoundException($"Extension package not found: '{packagePath}'.", packagePath.FullName);

        if (!packagePath.FullName.EndsWith(HostContract.PackageFileExtension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected a '{HostContract.PackageFileExtension}' package archive.");

        var stagingPhysical = CreateStagingDirectory();
        try
        {
            await using var stream = await fileSystem.OpenFileAsync(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read, cancellationToken).ConfigureAwait(false);
            var inspected = await ExtensionArchiveReader.ExtractSafelyAsync(stream, stagingPhysical, ct: cancellationToken).ConfigureAwait(false);
            return new StagedPackage(DeserializeManifest(inspected.ManifestJson), inspected.Sha256, stagingPhysical);
        }
        catch
        {
            TryDeleteDirectory(stagingPhysical);
            throw;
        }
    }

    public async Task<(ExtensionManifest Manifest, string Sha256)> InspectPackageArchiveAsync(
        string packageFilePath,
        CancellationToken cancellationToken = default)
    {
        var fullPackagePath = Path.GetFullPath(packageFilePath);
        if (!File.Exists(fullPackagePath))
            throw new FileNotFoundException($"Extension package not found: '{fullPackagePath}'.", fullPackagePath);

        if (!fullPackagePath.EndsWith(HostContract.PackageFileExtension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected a '{HostContract.PackageFileExtension}' package archive.");

        await using var stream = new FileStream(fullPackagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var inspected = await ExtensionArchiveReader.InspectAsync(stream, cancellationToken).ConfigureAwait(false);
        return (DeserializeManifest(inspected.ManifestJson), inspected.Sha256);
    }

    public async Task<StagedPackage> StagePackageAsync(string packageFilePath, CancellationToken cancellationToken = default)
    {
        var fullPackagePath = Path.GetFullPath(packageFilePath);
        if (!File.Exists(fullPackagePath))
            throw new FileNotFoundException($"Extension package not found: '{fullPackagePath}'.", fullPackagePath);

        if (!fullPackagePath.EndsWith(HostContract.PackageFileExtension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected a '{HostContract.PackageFileExtension}' package archive.");

        var stagingPhysical = CreateStagingDirectory();
        try
        {
            await using var stream = new FileStream(fullPackagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var inspected = await ExtensionArchiveReader.ExtractSafelyAsync(stream, stagingPhysical, ct: cancellationToken).ConfigureAwait(false);
            return new StagedPackage(DeserializeManifest(inspected.ManifestJson), inspected.Sha256, stagingPhysical);
        }
        catch
        {
            TryDeleteDirectory(stagingPhysical);
            throw;
        }
    }

    public string CommitStagedPackage(StagedPackage staged)
    {
        if (!IsSafePathSegment(staged.Manifest.Version))
            throw new InvalidDataException($"Invalid extension version path segment '{staged.Manifest.Version}'.");

        var entryAssemblyStaging = ResolveRelativeFile(staged.StagingDirectory, staged.Manifest.EntryAssembly);
        VerifyStaticPackageManifest(staged.Manifest, entryAssemblyStaging);
        VerifyDeclaredAssets(staged.StagingDirectory, staged.Manifest);

        var storeRelative = $"store/{staged.Manifest.Id.Value}/{staged.Manifest.Version}-{Guid.NewGuid():N}";
        var storePhysical = home.ToPhysicalPath("extensions", new UPath(storeRelative))
            ?? throw new InvalidOperationException("AppHome must be backed by a physical directory to install extensions.");
        Directory.CreateDirectory(Path.GetDirectoryName(storePhysical)!);
        Directory.Move(staged.StagingDirectory, storePhysical);
        return storeRelative;
    }

    public string? ToPhysicalStorePath(string storeRelativePath) =>
        home.ToPhysicalPath("extensions", new UPath(storeRelativePath.TrimStart('/')));

    public void TryDeletePackageSlot(ExtensionOrigin origin)
    {
        if (origin is PackagedExtensionOrigin pkg && ToPhysicalStorePath(pkg.StoreRelativePath) is { } storePhysical)
        {
            TryDeleteDirectory(storePhysical);
            var parent = Path.GetDirectoryName(storePhysical);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                TryDeleteDirectory(parent);
        }
    }

    public void VerifyLinkedDirectory(string fullDir, ExtensionManifest manifest)
    {
        var entryAssembly = ResolveRelativeFile(fullDir, manifest.EntryAssembly);
        VerifyStaticPackageManifest(manifest, entryAssembly);
        VerifyDeclaredAssets(fullDir, manifest);
    }

    public static void VerifyStaticPackageManifest(ExtensionManifest expected, string entryAssemblyPath)
    {
        var actualManifest = StaticExtensionMetadataReader.ReadManifestFromAssembly(
            entryAssemblyPath,
            expected.SdkRange);

        if (actualManifest.Id != expected.Id)
            throw new InvalidDataException($"Archive manifest ID '{expected.Id}' does not match assembly ID '{actualManifest.Id}'.");

        if (!string.Equals(actualManifest.Version, expected.Version, StringComparison.Ordinal))
            throw new InvalidDataException($"Archive manifest version '{expected.Version}' does not match assembly version '{actualManifest.Version}'.");

        if (!actualManifest.Dependencies.SequenceEqual(expected.Dependencies))
            throw new InvalidDataException($"Archive manifest dependencies for '{expected.Id}' do not match assembly metadata.");
    }

    private static void VerifyDeclaredAssets(string rootDirectory, ExtensionManifest manifest)
    {
        if (manifest.IconRelativePath is { } icon)
        {
            if (!icon.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Extension IconRelativePath '{icon}' must reference a '.svg' vector icon.");

            var full = ResolveRelativeFile(rootDirectory, icon);
            if (!File.Exists(full))
                throw new InvalidDataException($"Extension declares IconRelativePath '{icon}', but the file is missing.");

            var info = new FileInfo(full);
            if (info.Length > ExtensionArchivePacker.MaxIconFileBytes)
                throw new InvalidDataException($"Extension IconRelativePath '{icon}' exceeds the {ExtensionArchivePacker.MaxIconFileBytes}-byte SVG size limit.");

            var svg = File.ReadAllText(full, Encoding.UTF8);
            if (!SvgMarkupValidator.TryValidate(svg, out var svgError))
                throw new InvalidDataException($"Extension IconRelativePath '{icon}' is not a valid pure vector SVG: {svgError}");
        }

        if (manifest.ReadmeRelativePath is { } readme)
        {
            var full = ResolveRelativeFile(rootDirectory, readme);
            if (!File.Exists(full))
                throw new InvalidDataException($"Extension declares ReadmeRelativePath '{readme}', but the file is missing.");
        }

        if (manifest.ChangelogRelativePath is { } changelog)
        {
            var full = ResolveRelativeFile(rootDirectory, changelog);
            if (!File.Exists(full))
                throw new InvalidDataException($"Extension declares ChangelogRelativePath '{changelog}', but the file is missing.");
        }

        if (manifest.TermsRelativePath is { } terms)
        {
            var full = ResolveRelativeFile(rootDirectory, terms);
            if (!File.Exists(full))
                throw new InvalidDataException($"Extension declares TermsRelativePath '{terms}', but the file is missing.");
        }
    }

    /// <summary>
    /// Crash-safe mark-and-sweep collector: removes leftover staging directories and any store package slots
    /// not referenced by <paramref name="catalog"/> (or <paramref name="protectedStorePaths"/>).
    /// </summary>
    public async Task SweepUnreferencedPackagesAsync(
        ExtensionCatalogState catalog,
        IReadOnlySet<string>? protectedStorePaths = null,
        CancellationToken cancellationToken = default)
    {
        if (home.ToPhysicalPath("extensions", new UPath("staging")) is { } stagingPhysical &&
            Directory.Exists(stagingPhysical))
        {
            foreach (var dir in Directory.EnumerateDirectories(stagingPhysical))
            {
                cancellationToken.ThrowIfCancellationRequested();
                TryDeleteDirectory(dir);
            }
        }

        var referenced = catalog.Extensions.Values
            .Select(entry => entry.Origin)
            .OfType<PackagedExtensionOrigin>()
            .Select(origin => NormalizeRelativeKey(origin.StoreRelativePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (protectedStorePaths is not null)
        {
            foreach (var p in protectedStorePaths)
                referenced.Add(NormalizeRelativeKey(p));
        }

        var storeRoot = UPath.Root / "store";
        if (!await home.Extensions.DirectoryExistsAsync(storeRoot, cancellationToken).ConfigureAwait(false))
            return;

        foreach (var idDir in await home.Extensions.EnumerateDirectoriesAsync(storeRoot, cancellationToken).ToArrayAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var slotDir in await home.Extensions.EnumerateDirectoriesAsync(idDir, cancellationToken).ToArrayAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var normalized = NormalizeRelativeKey(slotDir.FullName);
                if (referenced.Contains(normalized))
                    continue;

                try
                {
                    await AppHome.DeleteIfExistsAsync(home.Extensions, slotDir, recursive: true, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Debug.WriteLine($"Deferred deleting locked package slot '{slotDir}': {ex.Message}");
                }
            }

            await DeleteDirectoryIfEmptyAsync(home.Extensions, idDir, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task PurgeExtensionCacheAsync(ExtensionId id, CancellationToken cancellationToken = default) =>
        await PurgeExtensionInZoneAsync(home.Cache, id, cancellationToken).ConfigureAwait(false);

    public async Task PurgeExtensionDataAsync(ExtensionId id, CancellationToken cancellationToken = default)
    {
        await PurgeExtensionInZoneAsync(home.Cache, id, cancellationToken).ConfigureAwait(false);
        await PurgeExtensionInZoneAsync(home.Data, id, cancellationToken).ConfigureAwait(false);
    }

    private static async Task PurgeExtensionInZoneAsync(
        IFileSystemAsync zoneFs,
        ExtensionId id,
        CancellationToken cancellationToken)
    {
        var extensionsRoot = UPath.Root / AppHomeLayout.ExtensionsSubdirectory;
        await AppHome.DeleteIfExistsAsync(zoneFs, extensionsRoot / id.Value, recursive: true, cancellationToken).ConfigureAwait(false);
        await DeleteDirectoryIfEmptyAsync(zoneFs, extensionsRoot, cancellationToken).ConfigureAwait(false);

        var workspacesRoot = UPath.Root / AppHomeLayout.WorkspacesSubdirectory;
        if (await zoneFs.DirectoryExistsAsync(workspacesRoot, cancellationToken).ConfigureAwait(false))
        {
            foreach (var wsDir in await zoneFs.EnumerateDirectoriesAsync(workspacesRoot, cancellationToken).ToArrayAsync(cancellationToken).ConfigureAwait(false))
            {
                await AppHome.DeleteIfExistsAsync(zoneFs, wsDir / id.Value, recursive: true, cancellationToken).ConfigureAwait(false);
                await DeleteDirectoryIfEmptyAsync(zoneFs, wsDir, cancellationToken).ConfigureAwait(false);
            }

            await DeleteDirectoryIfEmptyAsync(zoneFs, workspacesRoot, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task DeleteDirectoryIfEmptyAsync(IFileSystemAsync fs, UPath directoryPath, CancellationToken cancellationToken)
    {
        try
        {
            if (await fs.DirectoryExistsAsync(directoryPath, cancellationToken).ConfigureAwait(false) &&
                !await fs.EnumerateItemsAsync(directoryPath, SearchOption.TopDirectoryOnly, cancellationToken: cancellationToken)
                    .AnyAsync(cancellationToken).ConfigureAwait(false))
            {
                await fs.DeleteDirectoryAsync(directoryPath, isRecursive: true, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public string? TryReadReadme(ExtensionManifest manifest, ExtensionOrigin origin) =>
        TryReadMarkdownAsset(origin, manifest.ReadmeRelativePath);

    public string? TryReadChangelog(ExtensionManifest manifest, ExtensionOrigin origin) =>
        TryReadMarkdownAsset(origin, manifest.ChangelogRelativePath);

    public string? TryReadTerms(ExtensionManifest manifest, ExtensionOrigin origin) =>
        TryReadMarkdownAsset(origin, manifest.TermsRelativePath);

    public string? TryReadIconSvg(ExtensionManifest manifest, ExtensionOrigin origin)
    {
        var relativePath = manifest.IconRelativePath;
        if (string.IsNullOrWhiteSpace(relativePath) || !relativePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            return null;

        var baseDir = ResolveExtensionRootDirectory(origin);
        if (baseDir is null)
            return null;

        string full;
        try
        {
            full = ResolveRelativeFile(baseDir, relativePath);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        if (!File.Exists(full) || new FileInfo(full).Length > ExtensionArchivePacker.MaxIconFileBytes)
            return null;

        var svg = File.ReadAllText(full, Encoding.UTF8);
        return SvgMarkupValidator.TryValidate(svg, out _) ? svg : null;
    }

    private string? TryReadMarkdownAsset(ExtensionOrigin origin, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;

        var baseDir = ResolveExtensionRootDirectory(origin);
        if (baseDir is null)
            return null;

        var full = ResolveRelativeFile(baseDir, relativePath);
        return File.Exists(full) ? File.ReadAllText(full, Encoding.UTF8) : null;
    }

    public string? ResolveExtensionRootDirectory(CatalogExtensionEntry entry) =>
        ResolveExtensionRootDirectory(entry.Origin);

    public UPath? ResolveExtensionInstallUPath(CatalogExtensionEntry entry) =>
        ResolveExtensionRootDirectory(entry) is { } physicalRoot
            ? ResourceUri.FromLocalPath(physicalRoot).Path
            : (UPath?)null;

    public string? ResolveExtensionRootDirectory(ExtensionOrigin origin) => origin switch
    {
        PackagedExtensionOrigin pkg => home.ToPhysicalPath("extensions", new UPath(pkg.StoreRelativePath.TrimStart('/'))),
        LinkedDirectoryOrigin link => link.DirectoryPath,
        BundledExtensionOrigin => null
    };

    public string ResolveEntryAssemblyPath(CatalogExtensionEntry entry)
    {
        var root = ResolveExtensionRootDirectory(entry)
            ?? throw new DirectoryNotFoundException($"Extension '{entry.Id}' directory is unavailable.");
        return ResolveRelativeFile(root, entry.Manifest.EntryAssembly);
    }

    public static bool IsSafePathSegment(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value is not "." and not ".." &&
        value.IndexOfAny(['/', '\\', ':', '\0']) < 0 &&
        !Path.GetInvalidFileNameChars().Any(c => value.Contains(c));

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static string NormalizeRelativeKey(string raw) =>
        raw.Replace('\\', '/').Trim('/');

    private static string ResolveRelativeFile(string rootDir, string relativePath)
    {
        var fullRoot = Path.GetFullPath(rootDir);
        var fullTarget = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullTarget.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
            !fullTarget.Equals(fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Illegal relative path '{relativePath}'.");
        }

        return fullTarget;
    }

    private string CreateStagingDirectory()
    {
        var stagingRelative = new UPath($"staging/{Guid.NewGuid():N}");
        var stagingPhysical = home.ToPhysicalPath("extensions", stagingRelative)
            ?? throw new InvalidOperationException("AppHome must be backed by a physical directory to install extensions.");
        Directory.CreateDirectory(stagingPhysical);
        return stagingPhysical;
    }

    private static ExtensionManifest DeserializeManifest(string manifestJson) =>
        JsonSerializer.Deserialize<ExtensionManifest>(manifestJson, ExtensionJson.Options)
        ?? throw new InvalidDataException("Invalid extension manifest JSON.");
}

public sealed record StagedPackage(ExtensionManifest Manifest, string Sha256, string StagingDirectory) : IDisposable
{
    public void Dispose() => ExtensionPackageStore.TryDeleteDirectory(StagingDirectory);
}
