using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Chrome;

namespace Noqaro.Workbench.Commands
{
    public static class WorkbenchSettings
    {
        private static ExtensionId Owner => HostContract.WorkbenchOwner;

        public static Setting<ImmutableDictionary<CommandId, KeySequence?>> KeyboardBindings { get; } = new(
            Owner,
            "keyboard.bindings",
            ImmutableDictionary<CommandId, KeySequence?>.Empty);

        public static Setting<ImmutableArray<EditorAssociationRule>> DocumentAssociations { get; } = new(
            Owner,
            "document.associations",
            []);

        public static Setting<ImmutableDictionary<ResourceScheme, ExtensionId>> FileSystemProviders { get; } = new(
            Owner,
            "workspace.filesystem-providers",
            ImmutableDictionary<ResourceScheme, ExtensionId>.Empty);

        public static Setting<Secrets.VaultAutoLockTimeout> VaultAutoLockTimeout { get; } = new(
            Owner,
            "security.vault-auto-lock",
            Secrets.VaultAutoLockTimeout.OnExit);

        public static Setting<bool> DeveloperMode { get; } = new(
            Owner,
            "developer.mode",
            false);

        public static Setting<bool> ShowHiddenFiles { get; } = new(
            Owner,
            "files.show-hidden",
            false);

        public static Setting<int> LargeFileWarningThresholdMb { get; } = new(
            Owner,
            "files.large-file-warning-mb",
            20);

        public static Setting<ImmutableArray<string>> WorkspaceExcludes { get; } = new(
            Owner,
            "workspace.excludes",
            WorkspaceContract.DefaultExcludes);

        public static Setting<ImmutableDictionary<string, string>> PathVariables { get; } = new(
            Owner,
            "workspace.path-variables",
            ImmutableDictionary<string, string>.Empty);

        public static Setting<int> WorkspaceSearchMaxEntries { get; } = new(
            Owner,
            "workspace.search-max-entries",
            50_000);

        public static BuiltInHostSettings HostSettings { get; } = new(
            AppearanceSettings.Language,
            KeyboardBindings,
            DocumentAssociations,
            VaultAutoLockTimeout,
            DeveloperMode,
            WorkspaceExcludes,
            PathVariables,
            WorkspaceSearchMaxEntries,
            FileSystemProviders);
    }
}

namespace Noqaro.Workbench.Chrome
{
    public static class AppearanceSettings
    {
        private static ExtensionId Owner => HostContract.WorkbenchOwner;

        public static Setting<ThemeMode> Theme { get; } = new(
            Owner, "appearance.theme", ThemeMode.System);

        public static Setting<ToolStripeLabelMode> ToolStripeLabels { get; } = new(
            Owner, "appearance.tool-stripe-labels", ToolStripeLabelMode.IconOnly);

        public static Setting<LocalePreference> Language { get; } = new(
            Owner, "appearance.language", LocalePreference.System);

        public static Setting<WorkbenchBackgroundSettings> Background { get; } = new(
            Owner,
            "appearance.background",
            WorkbenchBackgroundSettings.Empty)
        {
            JsonTypeInfo = WorkbenchBackgroundJsonContext.Default.WorkbenchBackgroundSettings
        };
    }
}
