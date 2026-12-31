using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Linguini.Syntax.Ast;
using Linguini.Syntax.Parser;
using Noqaro.Extensibility;
using NuGet.Versioning;

#if NOQARO_SHARED_INTERNAL
namespace Noqaro.Extensibility.Loader;
#else
namespace Noqaro.Kernel.Extensibility;
#endif

public sealed record ExtensionBuildDiagnostic(
    string? Code,
    string? FilePath,
    int Line,
    string Message);

public sealed record ExtractedExtensionRelation(
    string Id,
    string Reason);

public sealed record PreparedExtensionLayout(
    string SourceDirectory,
    string EntryAssemblyPath,
    string EntryFileName,
    string ExtensionId,
    string Version,
    JsonObject ManifestNode,
    string? ReadmeRelativePath,
    string? TermsRelativePath,
    ImmutableArray<(string LocaleCode, string FilePath)> LocaleFiles,
    ImmutableArray<(string ArchivePath, string FilePath)> KnowledgeFiles,
    string? RuntimeIdentifier = null,
    string? IconRelativePath = null,
    string? ChangelogRelativePath = null,
    ImmutableArray<ExtensionBuildDiagnostic> Warnings = default)
{
    public ImmutableArray<ExtensionBuildDiagnostic> Warnings { get; init; } =
        Warnings.IsDefault ? [] : Warnings;
}

public sealed record ExtractedExtensionMetadata(
    int SchemaVersion,
    string Id,
    string Version,
    string DisplayName,
    string Publisher,
    string License,
    string Support,
    string SdkRange,
    string EntryAssembly,
    string EntryPointType,
    string? Description,
    string? HomepageUrl,
    string? ReadmeRelativePath,
    string? TermsRelativePath,
    string? RuntimeIdentifier = null,
    string? IconRelativePath = null,
    string? ChangelogRelativePath = null,
    ImmutableArray<ExtractedExtensionRelation> Dependencies = default,
    ImmutableArray<ExtractedExtensionRelation> Recommendations = default)
{
    public ImmutableArray<ExtractedExtensionRelation> Dependencies { get; init; } =
        Dependencies.IsDefault ? [] : Dependencies;

    public ImmutableArray<ExtractedExtensionRelation> Recommendations { get; init; } =
        Recommendations.IsDefault ? [] : Recommendations;

    public JsonObject ToJsonObject()
    {
        var obj = new JsonObject
        {
            ["SchemaVersion"] = SchemaVersion,
            ["Id"] = Id,
            ["Version"] = Version,
            ["DisplayName"] = DisplayName,
            ["Publisher"] = Publisher,
            ["License"] = License,
            ["Support"] = Support,
            ["SdkRange"] = SdkRange,
            ["EntryAssembly"] = EntryAssembly,
            ["EntryPointType"] = EntryPointType
        };

        if (RuntimeIdentifier is not null)
            obj["RuntimeIdentifier"] = RuntimeIdentifier;
        if (Description is not null)
            obj["Description"] = Description;
        if (HomepageUrl is not null)
            obj["HomepageUrl"] = HomepageUrl;
        if (IconRelativePath is not null)
            obj["IconRelativePath"] = IconRelativePath;
        if (ReadmeRelativePath is not null)
            obj["ReadmeRelativePath"] = ReadmeRelativePath;
        if (ChangelogRelativePath is not null)
            obj["ChangelogRelativePath"] = ChangelogRelativePath;
        if (TermsRelativePath is not null)
            obj["TermsRelativePath"] = TermsRelativePath;
        if (!Dependencies.IsEmpty)
        {
            var depsArr = new JsonArray();
            foreach (var dep in Dependencies)
                depsArr.Add(new JsonObject { ["Id"] = dep.Id, ["Reason"] = dep.Reason });
            obj["Dependencies"] = depsArr;
        }
        if (!Recommendations.IsEmpty)
        {
            var recsArr = new JsonArray();
            foreach (var rec in Recommendations)
                recsArr.Add(new JsonObject { ["Id"] = rec.Id, ["Reason"] = rec.Reason });
            obj["Recommendations"] = recsArr;
        }

        return obj;
    }
}

public sealed record ExtensionLayoutPrepared(PreparedExtensionLayout Layout);

public sealed record ExtensionLayoutInvalid(ImmutableArray<ExtensionBuildDiagnostic> Diagnostics);

public union ExtensionPrepareResult(ExtensionLayoutPrepared, ExtensionLayoutInvalid);

public static class ExtensionArchivePacker
{
    private const string ManifestFileName = SdkSymbolNames.ManifestFileName;
    private const string PackageFileExtension = SdkSymbolNames.PackageFileExtension;
    private const int MaxShortMetadataLength = ContributionValidation.MaxShortMetadataLength;
    private const int MaxSupportLength = ContributionValidation.MaxSupportLength;
    public const int MaxIconFileBytes = 128 * 1024;

    public static bool IsValidRuntimeIdentifier([NotNullWhen(true)] string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64 || !char.IsAsciiLetterLower(value[0]))
            return false;

        if (value[^1] is '-' or '.')
            return false;

        for (var i = 1; i < value.Length; i++)
        {
            var c = value[i];
            if (!(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '.'))
                return false;
            if (c is '-' or '.' && value[i - 1] is '-' or '.')
                return false;
        }

        return true;
    }

    public static ExtensionPrepareResult Prepare(
        string buildOutputDirectory,
        string? entryAssemblyPath = null,
        string? projectDirectory = null,
        string? sdkRangeOverride = null,
        string? runtimeIdentifier = null)
    {
        var diagnostics = ImmutableArray.CreateBuilder<ExtensionBuildDiagnostic>();
        var warnings = ImmutableArray.CreateBuilder<ExtensionBuildDiagnostic>();
        void Report(string? code, string? file, int line, string message) =>
            diagnostics.Add(new ExtensionBuildDiagnostic(code, file, line, message));

        var sourceDir = Path.GetFullPath(buildOutputDirectory);
        if (!Directory.Exists(sourceDir))
        {
            Report(NoqaroSdkDiagnostics.InvalidBuildLayoutOrEntry, null, 0, $"Build output directory not found: '{sourceDir}'.");
            return new ExtensionLayoutInvalid(diagnostics.ToImmutable());
        }

        string? cleanRid = null;
        if (!string.IsNullOrWhiteSpace(runtimeIdentifier))
        {
            var candidateRid = runtimeIdentifier.Trim();
            if (!IsValidRuntimeIdentifier(candidateRid))
            {
                Report(
                    NoqaroSdkDiagnostics.InvalidExtensionMetadata,
                    null,
                    0,
                    $"Invalid RuntimeIdentifier '{runtimeIdentifier}'. Expected a lowercase .NET RID such as 'win-x64', 'osx-arm64', or 'linux-x64'.");
                return new ExtensionLayoutInvalid(diagnostics.ToImmutable());
            }

            cleanRid = candidateRid;
        }

        var entryAssembly = !string.IsNullOrWhiteSpace(entryAssemblyPath) && File.Exists(entryAssemblyPath)
            ? Path.GetFullPath(entryAssemblyPath)
            : FindEntryAssembly(sourceDir);

        if (entryAssembly is null ||
            !TryExtractAssemblyMetadata(entryAssembly, sdkRangeOverride, Report, out var extracted))
        {
            if (diagnostics.Count == 0)
            {
                Report(
                    NoqaroSdkDiagnostics.InvalidBuildLayoutOrEntry,
                    null,
                    0,
                    $"No extension entry assembly with [{SdkSymbolNames.ExtensionAttributeName}] found in '{sourceDir}'.");
            }

            return new ExtensionLayoutInvalid(diagnostics.ToImmutable());
        }

        if (cleanRid is not null)
            extracted = extracted with { RuntimeIdentifier = cleanRid };

        var manifestObj = extracted.ToJsonObject();
        var extId = extracted.Id;
        var version = extracted.Version;
        var entryFileName = Path.GetFileName(entryAssembly);

        var declaredIcon = extracted.IconRelativePath;
        var declaredReadme = extracted.ReadmeRelativePath;
        var declaredChangelog = extracted.ChangelogRelativePath;
        var declaredTerms = extracted.TermsRelativePath;

        var projectDirFull = !string.IsNullOrWhiteSpace(projectDirectory) && Directory.Exists(projectDirectory)
            ? Path.GetFullPath(projectDirectory)
            : null;

        string? iconRelative = null;
        if (declaredIcon is not null)
        {
            if (!TryStageAndValidateSvgIconAsset(sourceDir, projectDirFull, declaredIcon, Report, out iconRelative))
                return new ExtensionLayoutInvalid(diagnostics.ToImmutable());
            manifestObj["IconRelativePath"] = iconRelative;
        }

        string? readmeRelative = null;
        if (declaredReadme is not null)
        {
            if (!TryStageDeclaredAsset(sourceDir, projectDirFull, declaredReadme, "ReadmePath", Report, out readmeRelative))
                return new ExtensionLayoutInvalid(diagnostics.ToImmutable());
            manifestObj["ReadmeRelativePath"] = readmeRelative;
        }

        string? changelogRelative = null;
        if (declaredChangelog is not null)
        {
            if (!TryStageDeclaredAsset(sourceDir, projectDirFull, declaredChangelog, "ChangelogPath", Report, out changelogRelative))
                return new ExtensionLayoutInvalid(diagnostics.ToImmutable());
            manifestObj["ChangelogRelativePath"] = changelogRelative;
        }

        string? termsRelative = null;
        if (declaredTerms is not null)
        {
            if (!TryStageDeclaredAsset(sourceDir, projectDirFull, declaredTerms, "TermsPath", Report, out termsRelative))
                return new ExtensionLayoutInvalid(diagnostics.ToImmutable());
            manifestObj["TermsRelativePath"] = termsRelative;
        }

        var localeFiles = CollectAndValidateLocales(sourceDir, Report);
        if (localeFiles is null)
            return new ExtensionLayoutInvalid(diagnostics.ToImmutable());

        var knowledgeFiles = CollectAndValidateKnowledgeFiles(sourceDir, Report);
        if (knowledgeFiles is null)
            return new ExtensionLayoutInvalid(diagnostics.ToImmutable());

        if (localeFiles.Count > 0)
        {
            var localesArr = new JsonArray();
            foreach (var (localeCode, _) in localeFiles)
                localesArr.Add(localeCode);
            manifestObj["Locales"] = localesArr;
        }

        if (cleanRid is null)
        {
            var nativeRids = CollectBundledNativeRids(sourceDir);
            if (nativeRids.Count == 1)
            {
                var onlyRid = nativeRids.First();
                warnings.Add(new ExtensionBuildDiagnostic(
                    NoqaroSdkDiagnostics.SinglePlatformNativeAssetsWithoutRid,
                    null,
                    0,
                    $"Extension '{extId}' bundles native runtime assets only for '{onlyRid}' without declaring RuntimeIdentifier. " +
                    $"Include multi-platform 'runtimes/<rid>/native/' assets for a universal package, or build with '-r {onlyRid}'."));
            }
        }

        return new ExtensionLayoutPrepared(new PreparedExtensionLayout(
            sourceDir,
            entryAssembly,
            entryFileName,
            extId,
            version,
            manifestObj,
            readmeRelative,
            termsRelative,
            [.. localeFiles],
            [.. knowledgeFiles],
            cleanRid,
            iconRelative,
            changelogRelative,
            warnings.ToImmutable()));
    }

    public static string WriteDirectoryManifestAtomically(PreparedExtensionLayout prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);

        var dirManifest = (JsonObject)prepared.ManifestNode.DeepClone();
        dirManifest["EntryAssembly"] = prepared.EntryFileName;

        var destination = Path.Combine(prepared.SourceDirectory, ManifestFileName);
        var tempFile = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
                {
                    dirManifest.WriteTo(writer);
                }

                stream.Flush(flushToDisk: true);
            }

            File.Move(tempFile, destination, overwrite: true);
            return destination;
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    public static string PackArchive(PreparedExtensionLayout prepared, string? outputPackagePath = null)
    {
        ArgumentNullException.ThrowIfNull(prepared);

        var archiveManifest = (JsonObject)prepared.ManifestNode.DeepClone();
        // Packaged archives place managed assemblies under lib/, unlike flat build output directories.
        archiveManifest["EntryAssembly"] = $"lib/{prepared.EntryFileName}";

        var defaultPackageName = string.IsNullOrWhiteSpace(prepared.RuntimeIdentifier)
            ? $"{prepared.ExtensionId}-{prepared.Version}{PackageFileExtension}"
            : $"{prepared.ExtensionId}-{prepared.Version}-{prepared.RuntimeIdentifier}{PackageFileExtension}";

        var destination = string.IsNullOrWhiteSpace(outputPackagePath)
            ? Path.Combine(prepared.SourceDirectory, defaultPackageName)
            : Path.GetFullPath(outputPackagePath);

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var tempZip = destination + $".{Guid.NewGuid():N}.tmp";

        try
        {
            using (var stream = new FileStream(tempZip, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                var manifestEntry = archive.CreateEntry(ManifestFileName, CompressionLevel.Optimal);
                using (var writer = manifestEntry.Open())
                using (var jsonWriter = new Utf8JsonWriter(writer, new JsonWriterOptions { Indented = true }))
                {
                    archiveManifest.WriteTo(jsonWriter);
                }

                AddOptionalAsset(archive, prepared.SourceDirectory, prepared.IconRelativePath);
                AddOptionalAsset(archive, prepared.SourceDirectory, prepared.ReadmeRelativePath);
                AddOptionalAsset(archive, prepared.SourceDirectory, prepared.ChangelogRelativePath);
                AddOptionalAsset(archive, prepared.SourceDirectory, prepared.TermsRelativePath);

                foreach (var (_, filePath) in prepared.LocaleFiles)
                {
                    var name = Path.GetFileName(filePath);
                    archive.CreateEntryFromFile(filePath, $"locales/{name}", CompressionLevel.Optimal);
                }

                foreach (var (archivePath, filePath) in prepared.KnowledgeFiles)
                {
                    archive.CreateEntryFromFile(filePath, archivePath, CompressionLevel.Optimal);
                }

                foreach (var file in Directory.EnumerateFiles(prepared.SourceDirectory, "*", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(file);
                    if (!ShouldIncludeTopLevelFile(name, prepared.EntryFileName))
                        continue;

                    archive.CreateEntryFromFile(file, $"lib/{name}", CompressionLevel.Optimal);
                }

                var runtimesDir = Path.Combine(prepared.SourceDirectory, "runtimes");
                if (Directory.Exists(runtimesDir))
                {
                    foreach (var file in Directory.EnumerateFiles(runtimesDir, "*", SearchOption.AllDirectories))
                    {
                        if (IsHostSharedRuntimeAsset(file))
                            continue;

                        var rel = Path.GetRelativePath(prepared.SourceDirectory, file).Replace('\\', '/');
                        archive.CreateEntryFromFile(file, $"lib/{rel}", CompressionLevel.Optimal);
                    }
                }
            }

            File.Move(tempZip, destination, overwrite: true);
            return destination;
        }
        finally
        {
            if (File.Exists(tempZip))
                File.Delete(tempZip);
        }
    }

    public static string? FindEntryAssembly(string directory)
    {
        var candidates = Directory.EnumerateFiles(directory, "*.deps.json", SearchOption.TopDirectoryOnly)
            .Select(deps => Path.Combine(directory, Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(deps)) + ".dll"))
            .Where(File.Exists)
            .ToList();

        foreach (var candidate in candidates)
        {
            if (HasExtensionAttributeMetadata(candidate))
                return candidate;
        }

        var dlls = Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly)
            .Where(dll => !HostSharedAssemblies.IsHostSharedAssembly(Path.GetFileNameWithoutExtension(dll)))
            .ToList();

        foreach (var dll in dlls.Except(candidates, StringComparer.OrdinalIgnoreCase))
        {
            if (HasExtensionAttributeMetadata(dll))
                return dll;
        }

        return null;
    }

    /// <summary>Reads strongly-typed extension metadata via PE metadata without loading the assembly.</summary>
    public static bool TryReadAssemblyMetadata(
        string assemblyPath,
        [NotNullWhen(true)] out ExtractedExtensionMetadata? metadata,
        string? sdkRangeOverride = null) =>
        TryExtractAssemblyMetadata(assemblyPath, sdkRangeOverride, reportError: null, out metadata);

    private static bool HasExtensionAttributeMetadata(string assemblyPath)
    {
        try
        {
            using var stream = new FileStream(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
                return false;

            var reader = peReader.GetMetadataReader();
            foreach (var typeHandle in reader.TypeDefinitions)
            {
                var typeDef = reader.GetTypeDefinition(typeHandle);
                foreach (var attrHandle in typeDef.GetCustomAttributes())
                {
                    var attr = reader.GetCustomAttribute(attrHandle);
                    if (IsAttribute(reader, attr.Constructor, SdkSymbolNames.ExtensionAttributeName))
                        return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException)
        {
            return false;
        }

        return false;
    }

    private static bool IsHostSharedRuntimeAsset(string filePath)
    {
        var fileName = Path.GetFileNameWithoutExtension(filePath);
        if (HostSharedAssemblies.IsHostSharedAssembly(fileName))
            return true;

        var normalized = fileName.StartsWith("lib", StringComparison.OrdinalIgnoreCase)
            ? fileName[3..]
            : fileName;
        return normalized.Equals("SkiaSharp", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("HarfBuzzSharp", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("resvg", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("AvaloniaNative", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryExtractAssemblyMetadata(
        string assemblyPath,
        string? sdkRangeOverride,
        Action<string?, string?, int, string>? reportError,
        [NotNullWhen(true)] out ExtractedExtensionMetadata? metadata)
    {
        metadata = null;
        try
        {
            using var stream = new FileStream(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
                return false;

            var reader = peReader.GetMetadataReader();
            return TryBuildMetadataFromReader(reader, assemblyPath, sdkRangeOverride, reportError, out metadata);
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException)
        {
            reportError?.Invoke(NoqaroSdkDiagnostics.InvalidBuildLayoutOrEntry, null, 0, $"Could not inspect PE metadata of '{assemblyPath}': {ex.Message}");
            return false;
        }
    }

    private static bool TryBuildMetadataFromReader(
        MetadataReader reader,
        string assemblyPath,
        string? sdkRangeOverride,
        Action<string?, string?, int, string>? reportError,
        [NotNullWhen(true)] out ExtractedExtensionMetadata? metadata)
    {
        metadata = null;
        foreach (var typeHandle in reader.TypeDefinitions)
        {
            var typeDef = reader.GetTypeDefinition(typeHandle);
            foreach (var attrHandle in typeDef.GetCustomAttributes())
            {
                var attr = reader.GetCustomAttribute(attrHandle);
                if (!IsAttribute(reader, attr.Constructor, SdkSymbolNames.ExtensionAttributeName))
                    continue;

                var blob = reader.GetBlobReader(attr.Value);
                if (blob.Length < 4 || blob.ReadUInt16() != 0x0001)
                    continue;

                var id = blob.ReadSerializedString();
                var displayName = blob.ReadSerializedString();

                string? description = null;
                string? publisher = null;
                string? license = null;
                string? homepageUrl = null;
                string? support = null;
                string? iconPath = null;
                string? readmePath = null;
                string? changelogPath = null;
                string? termsPath = null;

                if (blob.RemainingBytes >= 2)
                {
                    var namedCount = blob.ReadUInt16();
                    for (var i = 0; i < namedCount && blob.RemainingBytes > 0; i++)
                    {
                        _ = blob.ReadByte(); // 0x54 = Property
                        _ = blob.ReadByte(); // 0x0E = String
                        var propName = blob.ReadSerializedString();
                        var propValue = blob.ReadSerializedString();
                        switch (propName)
                        {
                            case "Description": description = propValue; break;
                            case "Publisher": publisher = propValue; break;
                            case "License": license = propValue; break;
                            case "HomepageUrl": homepageUrl = propValue; break;
                            case "Support": support = propValue; break;
                            case "IconPath": iconPath = propValue; break;
                            case "ReadmePath": readmePath = propValue; break;
                            case "ChangelogPath": changelogPath = propValue; break;
                            case "TermsPath": termsPath = propValue; break;
                        }
                    }
                }

                var valid = true;
                void Fail(string code, string message)
                {
                    valid = false;
                    reportError?.Invoke(code, null, 0, message);
                }

                if (string.IsNullOrWhiteSpace(id) || IdentifierGrammar.ValidateExtensionId(id) != IdentifierError.None)
                    Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension attribute declares an invalid extension ID '{id}'.");

                string? dispErr = null;
                if (string.IsNullOrWhiteSpace(displayName) || !LocalizationKeyGrammar.ValidateLookupKey(displayName, out dispErr))
                    Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension '{id}' declares an invalid DisplayName localization key: {dispErr ?? "cannot be empty"}");

                if (description is not null && !LocalizationKeyGrammar.ValidateLookupKey(description, out var descErr))
                    Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension '{id}' declares an invalid Description localization key: {descErr}");

                if (!ContributionValidation.TryNormalizeSingleLineText(publisher, MaxShortMetadataLength, out var cleanPublisher))
                    Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension '{id}' must declare a non-empty single-line Publisher (up to {MaxShortMetadataLength} characters).");

                if (!ContributionValidation.TryNormalizeSingleLineText(license, MaxShortMetadataLength, out var cleanLicense))
                    Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension '{id}' must declare a non-empty single-line License (up to {MaxShortMetadataLength} characters).");

                if (!ContributionValidation.TryNormalizeSingleLineText(support, MaxSupportLength, out var cleanSupport))
                    Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension '{id}' must declare a non-empty single-line Support contact or issue channel (up to {MaxSupportLength} characters).");

                string? cleanHomepage = null;
                if (homepageUrl is not null && !ContributionValidation.TryNormalizeHttpsUri(homepageUrl, out cleanHomepage))
                    Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension '{id}' HomepageUrl '{homepageUrl}' must be a valid absolute 'https://' URI.");

                var dependencies = ImmutableArray.CreateBuilder<ExtractedExtensionRelation>();
                var recommendations = ImmutableArray.CreateBuilder<ExtractedExtensionRelation>();
                var seenRelatedIds = new HashSet<string>(StringComparer.Ordinal);

                foreach (var relAttrHandle in typeDef.GetCustomAttributes())
                {
                    var relAttr = reader.GetCustomAttribute(relAttrHandle);
                    var isDep = IsAttribute(reader, relAttr.Constructor, SdkSymbolNames.ExtensionDependencyAttributeName);
                    var isRec = !isDep && IsAttribute(reader, relAttr.Constructor, SdkSymbolNames.ExtensionRecommendationAttributeName);
                    if (!isDep && !isRec)
                        continue;

                    var kindLabel = isDep ? "ExtensionDependency" : "ExtensionRecommendation";
                    var relBlob = reader.GetBlobReader(relAttr.Value);
                    if (relBlob.Length < 4 || relBlob.ReadUInt16() != 0x0001)
                    {
                        Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension '{id}' contains a malformed [{kindLabel}] attribute.");
                        continue;
                    }

                    var targetId = relBlob.ReadSerializedString();
                    var reasonKey = relBlob.ReadSerializedString();

                    if (string.IsNullOrWhiteSpace(targetId) || IdentifierGrammar.ValidateExtensionId(targetId) != IdentifierError.None)
                    {
                        Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension '{id}' [{kindLabel}] declares an invalid target extension ID '{targetId}'.");
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(id) && string.Equals(targetId, id, StringComparison.Ordinal))
                    {
                        Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension '{id}' cannot declare [{kindLabel}] targeting itself.");
                        continue;
                    }

                    if (!seenRelatedIds.Add(targetId))
                    {
                        Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension '{id}' declares duplicate dependency or recommendation targeting '{targetId}'.");
                        continue;
                    }

                    string? reasonErr = null;
                    if (string.IsNullOrWhiteSpace(reasonKey) || !LocalizationKeyGrammar.ValidateLookupKey(reasonKey, out reasonErr))
                    {
                        Fail(NoqaroSdkDiagnostics.InvalidExtensionMetadata, $"Extension '{id}' [{kindLabel}] targeting '{targetId}' declares an invalid Reason localization key: {reasonErr ?? "cannot be empty"}");
                        continue;
                    }

                    var relation = new ExtractedExtensionRelation(targetId, $"{id}/{reasonKey}");
                    if (isDep)
                        dependencies.Add(relation);
                    else
                        recommendations.Add(relation);
                }

                var version = ExtractAssemblyVersion(reader);
                if (!NuGetVersion.TryParse(version, out _))
                    Fail(NoqaroSdkDiagnostics.InvalidAssemblySemVer, $"Extension '{id}' assembly version '{version}' is not a valid Semantic Version.");

                var effectiveSdkRange = !string.IsNullOrWhiteSpace(sdkRangeOverride)
                    ? sdkRangeOverride.Trim()
                    : HostContractVersion.DefaultSdkRange;

                if (!VersionRange.TryParse(effectiveSdkRange, out _))
                    Fail(NoqaroSdkDiagnostics.InvalidSdkVersionRange, $"Extension '{id}' declares an invalid SDK version range '{effectiveSdkRange}'.");

                if (!valid)
                    return false;

                var entryPointType = FormatName(reader, typeDef.Namespace, typeDef.Name);
                metadata = new ExtractedExtensionMetadata(
                    SchemaVersion: HostContractVersion.ManifestSchemaVersion,
                    Id: id!,
                    Version: version,
                    DisplayName: $"{id}/{displayName}",
                    Publisher: cleanPublisher!,
                    License: cleanLicense!,
                    Support: cleanSupport!,
                    SdkRange: effectiveSdkRange,
                    EntryAssembly: Path.GetFileName(assemblyPath),
                    EntryPointType: entryPointType,
                    Description: description is not null ? $"{id}/{description}" : null,
                    HomepageUrl: cleanHomepage,
                    ReadmeRelativePath: readmePath,
                    TermsRelativePath: termsPath,
                    IconRelativePath: iconPath,
                    ChangelogRelativePath: changelogPath,
                    Dependencies: dependencies.ToImmutable(),
                    Recommendations: recommendations.ToImmutable());
                return true;
            }
        }

        return false;
    }

    public static string ExtractAssemblyVersion(MetadataReader reader)
    {
        var infoVer = TryReadAssemblyStringAttribute(reader, "System.Reflection.AssemblyInformationalVersionAttribute");
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            var trimmed = infoVer.Trim();
            var plus = trimmed.IndexOf('+');
            if (plus > 0)
                trimmed = trimmed[..plus];
            if (trimmed.Length > 0)
                return trimmed;
        }

        var asmVer = reader.GetAssemblyDefinition().Version;
        return $"{asmVer.Major}.{asmVer.Minor}.{Math.Max(0, asmVer.Build)}";
    }

    public static bool TryValidateRelativeAssetPath(
        string? rawPath,
        [NotNullWhen(true)] out string? normalizedPath) =>
        ContributionValidation.TryNormalizeRelativeAssetPath(rawPath, out normalizedPath);

    private static bool TryStageDeclaredAsset(
        string buildOutputDir,
        string? projectDir,
        string declaredRelative,
        string propertyName,
        Action<string?, string?, int, string> reportError,
        [NotNullWhen(true)] out string? normalizedRelative)
    {
        if (!TryValidateRelativeAssetPath(declaredRelative, out normalizedRelative))
        {
            reportError(NoqaroSdkDiagnostics.InvalidDeclaredAssetPath, null, 0, $"Extension {propertyName} '{declaredRelative}' must be a safe package-relative path without '..'.");
            return false;
        }

        var outputRootWithSep = Path.GetFullPath(buildOutputDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                + Path.DirectorySeparatorChar;
        var outputTarget = Path.GetFullPath(Path.Combine(outputRootWithSep, normalizedRelative.Replace('/', Path.DirectorySeparatorChar)));
        if (!outputTarget.StartsWith(outputRootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            reportError(NoqaroSdkDiagnostics.InvalidDeclaredAssetPath, null, 0, $"Extension {propertyName} '{declaredRelative}' escapes the build output directory.");
            return false;
        }

        if (projectDir is not null)
        {
            var projRootWithSep = Path.GetFullPath(projectDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                  + Path.DirectorySeparatorChar;
            var projectSource = Path.GetFullPath(Path.Combine(projRootWithSep, normalizedRelative.Replace('/', Path.DirectorySeparatorChar)));
            if (projectSource.StartsWith(projRootWithSep, StringComparison.OrdinalIgnoreCase) && File.Exists(projectSource))
            {
                if (!string.Equals(projectSource, outputTarget, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(outputTarget)!);
                    File.Copy(projectSource, outputTarget, overwrite: true);
                }

                return true;
            }
        }

        if (File.Exists(outputTarget))
            return true;

        reportError(
            NoqaroSdkDiagnostics.InvalidDeclaredAssetPath,
            null,
            0,
            $"Extension {propertyName} '{declaredRelative}' was not found in the project or build output directory.");
        return false;
    }

    private static bool TryStageAndValidateSvgIconAsset(
        string buildOutputDir,
        string? projectDir,
        string declaredRelative,
        Action<string?, string?, int, string> reportError,
        [NotNullWhen(true)] out string? normalizedRelative)
    {
        if (!TryStageDeclaredAsset(buildOutputDir, projectDir, declaredRelative, "IconPath", reportError, out normalizedRelative))
            return false;

        if (!normalizedRelative.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            reportError(
                NoqaroSdkDiagnostics.InvalidDeclaredAssetPath,
                null,
                0,
                $"Extension IconPath '{declaredRelative}' must reference a '.svg' vector icon file.");
            return false;
        }

        var stagedFullPath = Path.Combine(buildOutputDir, normalizedRelative.Replace('/', Path.DirectorySeparatorChar));
        var fileInfo = new FileInfo(stagedFullPath);
        if (fileInfo.Length > MaxIconFileBytes)
        {
            reportError(
                NoqaroSdkDiagnostics.InvalidDeclaredAssetPath,
                stagedFullPath,
                1,
                $"Extension IconPath '{declaredRelative}' ({fileInfo.Length} bytes) exceeds the {MaxIconFileBytes}-byte SVG icon size limit.");
            return false;
        }

        var markup = File.ReadAllText(stagedFullPath);
        if (!SvgMarkupValidator.TryValidate(markup, out var svgError))
        {
            reportError(
                NoqaroSdkDiagnostics.InvalidDeclaredAssetPath,
                stagedFullPath,
                1,
                $"Extension IconPath '{declaredRelative}' is not a valid pure vector SVG: {svgError}");
            return false;
        }

        return true;
    }

    private static HashSet<string> CollectBundledNativeRids(string sourceDir)
    {
        var rids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var runtimesDir = Path.Combine(sourceDir, "runtimes");
        if (!Directory.Exists(runtimesDir))
            return rids;

        foreach (var ridDir in Directory.EnumerateDirectories(runtimesDir, "*", SearchOption.TopDirectoryOnly))
        {
            var ridName = Path.GetFileName(ridDir);
            if (string.IsNullOrWhiteSpace(ridName))
                continue;

            foreach (var file in Directory.EnumerateFiles(ridDir, "*", SearchOption.AllDirectories))
            {
                if (!IsHostSharedRuntimeAsset(file))
                {
                    rids.Add(ridName);
                    break;
                }
            }
        }

        return rids;
    }

    private static string? TryReadAssemblyStringAttribute(MetadataReader reader, string expectedFullName)
    {
        foreach (var attrHandle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attr = reader.GetCustomAttribute(attrHandle);
            if (!IsAttribute(reader, attr.Constructor, expectedFullName))
                continue;

            var blob = reader.GetBlobReader(attr.Value);
            if (blob.Length < 4 || blob.ReadUInt16() != 0x0001)
                continue;

            var value = blob.ReadSerializedString();
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return null;
    }

    private static bool IsAttribute(MetadataReader reader, EntityHandle constructor, string expectedFullName)
    {
        EntityHandle typeHandle = constructor.Kind switch
        {
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)constructor).Parent,
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType(),
            _ => default
        };

        if (typeHandle.IsNil)
            return false;

        string? fullName = typeHandle.Kind switch
        {
            HandleKind.TypeReference => FormatName(
                reader,
                reader.GetTypeReference((TypeReferenceHandle)typeHandle).Namespace,
                reader.GetTypeReference((TypeReferenceHandle)typeHandle).Name),
            HandleKind.TypeDefinition => FormatName(
                reader,
                reader.GetTypeDefinition((TypeDefinitionHandle)typeHandle).Namespace,
                reader.GetTypeDefinition((TypeDefinitionHandle)typeHandle).Name),
            _ => null
        };

        return string.Equals(fullName, expectedFullName, StringComparison.Ordinal);
    }

    private static string FormatName(MetadataReader reader, StringHandle nsHandle, StringHandle nameHandle)
    {
        var ns = reader.GetString(nsHandle);
        var name = reader.GetString(nameHandle);
        return string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";
    }

    private static bool ShouldIncludeTopLevelFile(string fileName, string entryFileName)
    {
        if (fileName.Equals(entryFileName, StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals(Path.GetFileNameWithoutExtension(entryFileName) + ".deps.json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var ext = Path.GetExtension(fileName);
        if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) || ext.Equals(".pdb", StringComparison.OrdinalIgnoreCase))
        {
            var simpleName = Path.GetFileNameWithoutExtension(fileName);
            return !HostSharedAssemblies.IsHostSharedAssembly(simpleName);
        }

        return false;
    }

    private static void AddOptionalAsset(ZipArchive archive, string sourceDir, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return;

        var full = Path.Combine(sourceDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(full))
            archive.CreateEntryFromFile(full, relativePath.Replace('\\', '/'), CompressionLevel.Optimal);
    }

    private static List<(string LocaleCode, string FilePath)>? CollectAndValidateLocales(
        string sourceDir,
        Action<string?, string?, int, string> reportError)
    {
        var localesDir = Path.Combine(sourceDir, "locales");
        if (!Directory.Exists(localesDir))
        {
            var upperDir = Path.Combine(sourceDir, "Locales");
            if (!Directory.Exists(upperDir))
                return [];
            localesDir = upperDir;
        }

        var results = new List<(string LocaleCode, string FilePath)>();
        var valid = true;
        foreach (var file in Directory.EnumerateFiles(localesDir, "*.ftl", SearchOption.TopDirectoryOnly))
        {
            var localeCode = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(localeCode))
                continue;

            var content = File.ReadAllText(file);
            var parser = LinguiniParser.FromFragment(content);
            var resource = parser.ParseWithComments();
            if (resource.Errors.Count > 0)
            {
                valid = false;
                foreach (var err in resource.Errors)
                {
                    var line = Math.Max(1, err.Row);
                    reportError(NoqaroSdkDiagnostics.InvalidFluentSyntax, file, line, $"Invalid Fluent syntax in '{Path.GetFileName(file)}': {err.Message}");
                }
                continue;
            }

            foreach (var entry in resource.Entries)
            {
                string? entryId = entry switch
                {
                    AstMessage msg => msg.GetId(),
                    AstTerm term => term.GetId(),
                    _ => null
                };

                if (entryId is not null && !LocalizationKeyGrammar.ValidateEntryId(entryId, out var reason))
                {
                    valid = false;
                    var row = entry switch
                    {
                        AstMessage msg => Math.Max(1, msg.Location.Row),
                        AstTerm term => Math.Max(1, term.Location.Row),
                        _ => 1
                    };
                    reportError(NoqaroSdkDiagnostics.InvalidLocalizationEntryId, file, row, reason ?? "Invalid localization entry identifier.");
                }
            }

            results.Add((localeCode, file));
        }

        return valid ? results : null;
    }

    private static List<(string ArchivePath, string FilePath)>? CollectAndValidateKnowledgeFiles(
        string sourceDir,
        Action<string?, string?, int, string> reportError)
    {
        var kbDir = Path.Combine(sourceDir, "Knowledge");
        if (!Directory.Exists(kbDir))
            return [];

        var results = new List<(string ArchivePath, string FilePath)>();
        bool valid = true;

        foreach (string subDir in Directory.EnumerateDirectories(kbDir))
        {
            string dirName = Path.GetFileName(subDir);
            if (dirName.StartsWith('.'))
                continue;

            if (string.Equals(dirName, "assets", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string assetFile in Directory.EnumerateFiles(subDir, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(sourceDir, assetFile).Replace('\\', '/');
                    results.Add((rel, assetFile));
                }
                continue;
            }

            var seenTopics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string mdFile in Directory.EnumerateFiles(subDir, "*.md", SearchOption.AllDirectories))
            {
                string relFromLocale = Path.GetRelativePath(subDir, mdFile).Replace('\\', '/');
                if (!TryMapKnowledgeTopicLocalName(relFromLocale, out string localName, out string? error))
                {
                    valid = false;
                    reportError(NoqaroSdkDiagnostics.InvalidKnowledgeTopicPath, mdFile, 1, error!);
                    continue;
                }

                if (!seenTopics.Add(localName))
                {
                    valid = false;
                    reportError(
                        NoqaroSdkDiagnostics.DuplicateKnowledgeTopic,
                        mdFile,
                        1,
                        $"Duplicate knowledge topic '{localName}' in locale '{dirName}' (verify '<dir>.md' vs '<dir>/index.md').");
                    continue;
                }

                string rel = Path.GetRelativePath(sourceDir, mdFile).Replace('\\', '/');
                results.Add((rel, mdFile));
            }
        }

        return valid ? results : null;
    }

    public static bool TryMapKnowledgeTopicLocalName(string relativePath, out string localName, out string? error)
    {
        localName = string.Empty;
        error = null;

        string normalized = relativePath.Replace('\\', '/').Trim('/');
        if (!normalized.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            error = $"Knowledge file '{relativePath}' must have a '.md' extension.";
            return false;
        }

        string withoutExt = normalized[..^3];
        string[] rawSegments = withoutExt.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (rawSegments.Length == 0)
        {
            error = $"Knowledge file '{relativePath}' has an empty topic name.";
            return false;
        }

        var segments = new List<string>(rawSegments.Length);
        for (int i = 0; i < rawSegments.Length; i++)
        {
            string seg = rawSegments[i].ToLowerInvariant();
            if (seg.Contains('.'))
            {
                error = $"Knowledge path segment '{rawSegments[i]}' in '{relativePath}' must not contain '.' (directories map '/' to '.').";
                return false;
            }

            if (i == rawSegments.Length - 1 && seg == "index" && rawSegments.Length > 1)
                continue;

            segments.Add(seg);
        }

        string candidate = string.Join('.', segments);
        IdentifierError idErr = IdentifierGrammar.ValidateLocalName(candidate);
        if (idErr != IdentifierError.None)
        {
            error = $"Knowledge file '{relativePath}' maps to invalid topic local-name '{candidate}': {IdentifierGrammar.Describe(idErr)}.";
            return false;
        }

        localName = candidate;
        return true;
    }
}
