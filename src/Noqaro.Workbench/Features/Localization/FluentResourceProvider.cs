using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Styling;
using Microsoft.Extensions.Logging;

using Noqaro.Workbench.Localization;
using Noqaro.Workbench.Chrome;
using Noqaro.Extensibility;
using R3;
using Noqaro.Workbench.Home;

namespace Noqaro.Workbench.Shell.Localization;

internal sealed class FluentResourceProvider(LocalizationService localization, ILogger? logger = null) : ResourceProvider
{
    public override bool HasResources => true;

    public override bool TryGetResource(object key, ThemeVariant? theme, out object? value)
    {
        if (key is LocalizedResourceKey resKey && LocalizationKeyGrammar.IsValidLookupKey(resKey.Key))
        {
            if (localization.TryFormatForAssembly(resKey.AssemblyName, resKey.Key, [], out var formatted))
            {
                value = formatted;
                return true;
            }

            logger?.LogWarning(
                "Missing localization resource for key '{Key}' in assembly '{Assembly}'.",
                resKey.Key,
                resKey.AssemblyName ?? "<host>");
            value = resKey.Key;
            return true;
        }

        value = null;
        return false;
    }

    public void NotifyLocaleChanged() => RaiseResourcesChanged();
}

internal static class WorkbenchLocales
{
    private const string ResourcePrefix = "Noqaro.Workbench.Locales.";
    private static readonly string? WorkbenchAssemblyName = typeof(WorkbenchLocales).Assembly.GetName().Name;

    private static readonly Lock CacheLock = new();
    private static (string BrandHeader, Dictionary<string, string> Map)? _cachedEmbeddedFtlMap;

    public static Dictionary<string, string> LoadEmbeddedFtlMap(ProductIdentity product)
    {
        ArgumentNullException.ThrowIfNull(product);
        var brandHeader = BuildBrandHeader(product);
        lock (CacheLock)
        {
            if (_cachedEmbeddedFtlMap is { } cached && string.Equals(cached.BrandHeader, brandHeader, StringComparison.Ordinal))
                return cached.Map;
        }

        var assembly = typeof(WorkbenchLocales).Assembly;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.StartsWith(ResourcePrefix, StringComparison.Ordinal) ||
                !resourceName.EndsWith(".ftl", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var localeCode = resourceName.Substring(
                ResourcePrefix.Length,
                resourceName.Length - ResourcePrefix.Length - ".ftl".Length);
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is null)
                continue;

            using var reader = new StreamReader(stream);
            map[localeCode] = brandHeader + reader.ReadToEnd();
        }

        lock (CacheLock)
            _cachedEmbeddedFtlMap = (brandHeader, map);

        return map;
    }

    public static void MountBuiltIn(LocalizationService localization, ProductIdentity product)
    {
        var map = LoadEmbeddedFtlMap(product);
        if (map.Count > 0)
            localization.MountResources(HostContract.WorkbenchOwner, map, WorkbenchAssemblyName);
    }

    public static string ResolveEarlyLocaleTag(string homePath)
    {
        try
        {
            var settingsPath = Path.Combine(homePath, AppHomeLayout.ConfigZone, AppHomeLayout.SettingsFileName);
            if (File.Exists(settingsPath))
            {
                using var stream = File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var doc = JsonDocument.Parse(stream);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty(AppearanceSettings.Language.Id.Value, out var prop) &&
                    prop.ValueKind == JsonValueKind.String &&
                    prop.GetString() is { Length: > 0 } saved &&
                    !string.Equals(saved, LocalePreference.System.Value, StringComparison.OrdinalIgnoreCase))
                {
                    return saved;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Ignore malformed early settings; full SettingsService handles diagnostics later.
        }

        return System.Globalization.CultureInfo.CurrentUICulture.Name;
    }

    private static string BuildBrandHeader(ProductIdentity product) =>
        $"""
        -brand = {product.DisplayName}
        -uri-scheme = {product.UriScheme}
        -ws-ext = {product.WorkspaceFileExtension}
        -ext-pkg-ext = {HostContract.PackageFileExtension}

        """;
}
