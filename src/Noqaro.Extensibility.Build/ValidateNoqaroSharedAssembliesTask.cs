using System.Reflection;
using Microsoft.Build.Framework;
#if NOQARO_SHARED_INTERNAL
using Noqaro.Extensibility.Loader;
#else
using Noqaro.Kernel.Extensibility;
#endif

namespace Noqaro.Packaging.Tasks;

public sealed class ValidateNoqaroSharedAssembliesTask : Microsoft.Build.Utilities.Task
{
    public ITaskItem[] ReferencePaths { get; set; } = [];

    public ITaskItem[] ExplicitPackageReferences { get; set; } = [];

    public string? ProjectFilePath { get; set; }

    public override bool Execute()
    {
        if (ReferencePaths.Length == 0)
            return true;

        var explicitPackageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in ExplicitPackageReferences)
        {
            if (!string.IsNullOrWhiteSpace(item.ItemSpec))
                explicitPackageIds.Add(item.ItemSpec.Trim());
        }

        var resolved = new List<ResolvedAssemblyReference>(ReferencePaths.Length);
        foreach (var item in ReferencePaths)
        {
            var path = item.ItemSpec;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;

            AssemblyName assemblyName;
            try
            {
                assemblyName = AssemblyName.GetAssemblyName(path);
            }
            catch (BadImageFormatException)
            {
                continue;
            }
            catch (IOException ex)
            {
                Log.LogWarning($"Failed to inspect reference assembly '{path}' for Noqaro shared-assembly validation: {ex.Message}");
                continue;
            }

            if (string.IsNullOrWhiteSpace(assemblyName.Name) || assemblyName.Version is null)
                continue;

            var packageId = item.GetMetadata("NuGetPackageId");
            var packageVersion = item.GetMetadata("NuGetPackageVersion");
            resolved.Add(new ResolvedAssemblyReference(
                assemblyName.Name,
                assemblyName.Version,
                string.IsNullOrWhiteSpace(packageId) ? null : packageId,
                string.IsNullOrWhiteSpace(packageVersion) ? null : packageVersion));
        }

        var diagnostics = SharedAssemblyReferenceValidator.Validate(
            resolved,
            explicitPackageIds,
            static name => HostSharedAssemblies.TryGetHostAssemblyVersion(name, out var v) ? v : null,
            HostSharedAssemblies.SdkVersion);

        var hasError = false;
        foreach (var diag in diagnostics)
        {
            var helpLink = NoqaroSdkDiagnostics.GetHelpLink(diag.Code);
            if (diag.Severity == SharedAssemblyDiagnosticSeverity.Error)
            {
                hasError = true;
                Log.LogError(
                    subcategory: null,
                    errorCode: diag.Code,
                    helpKeyword: null,
                    helpLink: helpLink,
                    file: ProjectFilePath,
                    lineNumber: 0,
                    columnNumber: 0,
                    endLineNumber: 0,
                    endColumnNumber: 0,
                    message: diag.Message);
            }
            else
            {
                Log.LogWarning(
                    subcategory: null,
                    warningCode: diag.Code,
                    helpKeyword: null,
                    helpLink: helpLink,
                    file: ProjectFilePath,
                    lineNumber: 0,
                    columnNumber: 0,
                    endLineNumber: 0,
                    endColumnNumber: 0,
                    message: diag.Message);
            }
        }

        return !hasError;
    }
}
