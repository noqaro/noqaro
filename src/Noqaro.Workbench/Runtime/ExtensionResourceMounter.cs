using System.Reflection;
using System.Text;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Knowledge;
using Noqaro.Workbench.Localization;

namespace Noqaro.Workbench.Extensibility;

internal static class ExtensionResourceMounter
{
    public static void MountLocales(
        LocalizationService localization,
        ExtensionPackageStore packages,
        CatalogExtensionEntry entry,
        Assembly assembly)
    {
        var ftlByLocale = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (entry.Origin is BundledExtensionOrigin)
        {
            ReadEmbeddedLocales(assembly, ftlByLocale);
            var assemblyDir = string.IsNullOrWhiteSpace(assembly.Location) ? null : Path.GetDirectoryName(assembly.Location);
            if (!string.IsNullOrWhiteSpace(assemblyDir))
                ReadDirectoryLocales(assemblyDir, ftlByLocale);
        }
        else
        {
            var baseDir = packages.ResolveExtensionRootDirectory(entry);
            if (!string.IsNullOrWhiteSpace(baseDir))
                ReadDirectoryLocales(baseDir, ftlByLocale);
        }

        if (ftlByLocale.Count > 0)
        {
            var assemblyName = assembly.GetName().Name
                ?? (string.IsNullOrWhiteSpace(entry.Manifest.EntryAssembly)
                    ? null
                    : Path.GetFileNameWithoutExtension(entry.Manifest.EntryAssembly));
            localization.MountResources(entry.Id, ftlByLocale, assemblyName, assembly);
        }
    }

    public static void MountInactiveLocales(
        LocalizationService localization,
        ExtensionPackageStore packages,
        CatalogExtensionEntry entry,
        Assembly? bundledAssembly = null)
    {
        var ftlByLocale = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (entry.Origin is BundledExtensionOrigin && bundledAssembly is not null)
        {
            ReadEmbeddedLocales(bundledAssembly, ftlByLocale);
            var assemblyDir = string.IsNullOrWhiteSpace(bundledAssembly.Location) ? null : Path.GetDirectoryName(bundledAssembly.Location);
            if (!string.IsNullOrWhiteSpace(assemblyDir))
                ReadDirectoryLocales(assemblyDir, ftlByLocale);
        }
        else
        {
            var baseDir = packages.ResolveExtensionRootDirectory(entry);
            if (!string.IsNullOrWhiteSpace(baseDir))
                ReadDirectoryLocales(baseDir, ftlByLocale);
        }

        if (ftlByLocale.Count > 0)
            localization.MountResources(entry.Id, ftlByLocale, bundledAssembly?.GetName().Name, bundledAssembly);
    }

    public static void MountKnowledge(
        KnowledgeCatalog kbCatalog,
        ExtensionPackageStore packages,
        CatalogExtensionEntry entry,
        Assembly assembly)
    {
        var baseDir = entry.Origin is BundledExtensionOrigin
            ? (string.IsNullOrWhiteSpace(assembly.Location) ? null : Path.GetDirectoryName(assembly.Location))
            : packages.ResolveExtensionRootDirectory(entry);

        if (string.IsNullOrWhiteSpace(baseDir))
            return;

        var kbDir = Path.Combine(baseDir, "Knowledge");
        if (!Directory.Exists(kbDir))
            return;

        kbCatalog.RegisterSource(new DirectoryKnowledgeContentSource(
            entry.Id,
            entry.DisplayName,
            entry.Manifest.Version,
            isHostOwner: false,
            kbDir));
    }

    public static string? TryReadBundledMarkdown(Assembly assembly, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;

        var dir = string.IsNullOrWhiteSpace(assembly.Location)
            ? null
            : Path.GetDirectoryName(assembly.Location);
        if (string.IsNullOrWhiteSpace(dir))
            return null;

        var fullRoot = Path.GetFullPath(dir);
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return null;

        return File.Exists(fullPath) ? File.ReadAllText(fullPath, Encoding.UTF8) : null;
    }

    public static string? TryReadBundledIconSvg(Assembly assembly, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || !relativePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            return null;

        var raw = TryReadBundledMarkdown(assembly, relativePath);
        if (raw is null || Encoding.UTF8.GetByteCount(raw) > Runtime.ExtensionArchivePacker.MaxIconFileBytes)
            return null;

        return SvgMarkupValidator.TryValidate(raw, out _) ? raw : null;
    }

    private static void ReadEmbeddedLocales(Assembly assembly, Dictionary<string, string> target)
    {
        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.EndsWith(".ftl", StringComparison.OrdinalIgnoreCase))
                continue;

            var markerIndex = resourceName.LastIndexOf(".Locales.", StringComparison.OrdinalIgnoreCase);
            if (markerIndex < 0)
                continue;

            var start = markerIndex + ".Locales.".Length;
            var localeCode = resourceName.Substring(start, resourceName.Length - start - ".ftl".Length);
            if (string.IsNullOrWhiteSpace(localeCode))
                continue;

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is null)
                continue;

            using var reader = new StreamReader(stream);
            target[localeCode] = reader.ReadToEnd();
        }
    }

    private static void ReadDirectoryLocales(string baseDir, Dictionary<string, string> target)
    {
        var localesDir = Path.Combine(baseDir, "locales");
        if (!Directory.Exists(localesDir))
        {
            var upperDir = Path.Combine(baseDir, "Locales");
            if (!Directory.Exists(upperDir))
                return;
            localesDir = upperDir;
        }

        foreach (var file in Directory.EnumerateFiles(localesDir, "*.ftl", SearchOption.TopDirectoryOnly))
        {
            var localeCode = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(localeCode) || target.ContainsKey(localeCode))
                continue;

            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            target[localeCode] = reader.ReadToEnd();
        }
    }
}
