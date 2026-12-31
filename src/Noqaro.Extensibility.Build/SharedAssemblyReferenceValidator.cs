#if NOQARO_SHARED_INTERNAL
using Noqaro.Extensibility.Loader;
#else
using Noqaro.Kernel.Extensibility;
#endif

namespace Noqaro.Packaging.Tasks;

internal enum SharedAssemblyDiagnosticSeverity
{
    Warning,
    Error
}

internal sealed record SharedAssemblyDiagnostic(
    string Code,
    SharedAssemblyDiagnosticSeverity Severity,
    string Message);

internal sealed record ResolvedAssemblyReference(
    string SimpleName,
    Version Version,
    string? PackageId,
    string? PackageVersion);

internal static class SharedAssemblyReferenceValidator
{
    public const string IncompatibleVersionCode = NoqaroSdkDiagnostics.IncompatibleSharedAssembly;
    public const string OlderExplicitPinCode = NoqaroSdkDiagnostics.OlderExplicitSharedAssemblyPin;

    public static IReadOnlyList<SharedAssemblyDiagnostic> Validate(
        IEnumerable<ResolvedAssemblyReference> references,
        IReadOnlySet<string> explicitPackageIds,
        Func<string, Version?> tryGetHostVersion,
        string sdkVersion)
    {
        var diagnostics = new List<SharedAssemblyDiagnostic>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var reference in references)
        {
            if (string.IsNullOrWhiteSpace(reference.SimpleName) || !seen.Add(reference.SimpleName))
                continue;

            var hostVersion = tryGetHostVersion(reference.SimpleName);
            if (hostVersion is null)
                continue;

            var extVersion = reference.Version;
            var packageContext = FormatPackageContext(reference.PackageId, reference.PackageVersion);

            if (extVersion.Major != hostVersion.Major || extVersion > hostVersion)
            {
                diagnostics.Add(new SharedAssemblyDiagnostic(
                    IncompatibleVersionCode,
                    SharedAssemblyDiagnosticSeverity.Error,
                    $"Host-shared assembly '{reference.SimpleName}'{packageContext} resolved to version {extVersion}, " +
                    $"which is incompatible with Noqaro.Sdk {sdkVersion} (host provides {hostVersion}). " +
                    $"Align the reference to {hostVersion.Major}.x (<= {hostVersion}) or update Noqaro.Sdk."));
                continue;
            }

            if (extVersion < hostVersion && IsExplicitlyPinned(reference, explicitPackageIds))
            {
                var target = string.IsNullOrWhiteSpace(reference.PackageId) ? reference.SimpleName : reference.PackageId;
                diagnostics.Add(new SharedAssemblyDiagnostic(
                    OlderExplicitPinCode,
                    SharedAssemblyDiagnosticSeverity.Warning,
                    $"Explicit reference to host-shared package '{target}' resolved '{reference.SimpleName}' {extVersion}, " +
                    $"which is older than Noqaro.Sdk {sdkVersion} (host provides {hostVersion}). " +
                    $"The host version {hostVersion} will be loaded at runtime; remove the explicit pin or align with Noqaro.Sdk."));
            }
        }

        return diagnostics;
    }

    private static bool IsExplicitlyPinned(ResolvedAssemblyReference reference, IReadOnlySet<string> explicitPackageIds) =>
        (!string.IsNullOrWhiteSpace(reference.PackageId) && explicitPackageIds.Contains(reference.PackageId)) ||
        explicitPackageIds.Contains(reference.SimpleName);

    private static string FormatPackageContext(string? packageId, string? packageVersion)
    {
        if (string.IsNullOrWhiteSpace(packageId))
            return string.Empty;

        return string.IsNullOrWhiteSpace(packageVersion)
            ? $" (package '{packageId}')"
            : $" (package '{packageId}' {packageVersion})";
    }
}
