using System.Collections.Immutable;

namespace Noqaro.Workbench.Home;

public static class AppHomeLayout
{
    public const string ConfigZone = "config";
    public const string ExtensionsZone = "extensions";
    public const string DataZone = "data";
    public const string StateZone = "state";
    public const string LogsZone = "logs";
    public const string CacheZone = "cache";

    public static ImmutableArray<string> AllZones { get; } =
    [
        ConfigZone,
        ExtensionsZone,
        DataZone,
        StateZone,
        LogsZone,
        CacheZone
    ];

    public const string SettingsFileName = "settings.json";
    public const string ExtensionsSubdirectory = "extensions";
    public const string WorkspacesSubdirectory = "workspaces";
    public const string ExtensionCatalogFileName = "catalog.json";
    public const string RegistryLockFileName = "catalog.lock";
    public const string PermissionsFileName = "permissions.json";
    public const string AccountGrantsFileName = "account-grants.json";
}
