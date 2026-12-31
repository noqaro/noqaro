using Microsoft.Build.Framework;
#if NOQARO_SHARED_INTERNAL
using Noqaro.Extensibility.Loader;
#else
using Noqaro.Kernel.Extensibility;
#endif

namespace Noqaro.Packaging.Tasks;

public sealed class PackNoqaroExtensionTask : Microsoft.Build.Utilities.Task
{
    [Required]
    public string BuildOutputDirectory { get; set; } = string.Empty;

    public string? EntryAssemblyPath { get; set; }

    public string? ProjectDirectory { get; set; }

    public string? SdkRange { get; set; }

    public string? RuntimeIdentifier { get; set; }

    public string? OutputPackagePath { get; set; }

    public bool CreatePackage { get; set; } = true;

    [Output]
    public string? PackagePath { get; set; }

    [Output]
    public string? ManifestPath { get; set; }

    public override bool Execute()
    {
        var result = ExtensionArchivePacker.Prepare(
            BuildOutputDirectory,
            EntryAssemblyPath,
            ProjectDirectory,
            SdkRange,
            RuntimeIdentifier);
        if (result.Value is ExtensionLayoutInvalid invalid)
        {
            foreach (var diag in invalid.Diagnostics)
            {
                var helpLink = NoqaroSdkDiagnostics.GetHelpLink(diag.Code);
                if (diag.FilePath is not null)
                {
                    Log.LogError(
                        subcategory: null,
                        errorCode: diag.Code,
                        helpKeyword: null,
                        helpLink: helpLink,
                        file: diag.FilePath,
                        lineNumber: diag.Line,
                        columnNumber: 1,
                        endLineNumber: 0,
                        endColumnNumber: 0,
                        message: diag.Message);
                }
                else if (diag.Code is not null)
                {
                    Log.LogError(
                        subcategory: null,
                        errorCode: diag.Code,
                        helpKeyword: null,
                        helpLink: helpLink,
                        file: null,
                        lineNumber: 0,
                        columnNumber: 0,
                        endLineNumber: 0,
                        endColumnNumber: 0,
                        message: diag.Message);
                }
                else
                {
                    Log.LogError(diag.Message);
                }
            }

            return false;
        }

        var prepared = ((ExtensionLayoutPrepared)result.Value!).Layout;
        foreach (var warn in prepared.Warnings)
        {
            var helpLink = NoqaroSdkDiagnostics.GetHelpLink(warn.Code);
            Log.LogWarning(
                subcategory: null,
                warningCode: warn.Code,
                helpKeyword: null,
                helpLink: helpLink,
                file: warn.FilePath,
                lineNumber: warn.Line,
                columnNumber: 0,
                endLineNumber: 0,
                endColumnNumber: 0,
                message: warn.Message);
        }
        if (CreatePackage)
        {
            PackagePath = ExtensionArchivePacker.PackArchive(prepared, OutputPackagePath);
            Log.LogMessage(MessageImportance.High, $"Packed extension '{prepared.ExtensionId}' {prepared.Version} -> {PackagePath}");
        }

        // Write the directory manifest last as an atomic build-completion beacon for Dev-Link directories.
        ManifestPath = ExtensionArchivePacker.WriteDirectoryManifestAtomically(prepared);
        return true;
    }
}
