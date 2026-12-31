using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Kernel.Commands;
using Noqaro.Kernel.Documents;
using Noqaro.Kernel.Secrets;

namespace Noqaro.Kernel.Settings;

public static class KernelSettings
{
    private static ExtensionId Owner => HostContract.WorkbenchOwner;

    public static ImmutableArray<string> DefaultWorkspaceExcludes { get; } =
        [".git", ".vs", ".idea", "bin", "obj", "node_modules", ".venv", "TestResults"];

    public static Setting<LocalePreference> Language { get; } = new(
        Owner,
        "appearance.language",
        LocalePreference.System);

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

    public static Setting<VaultAutoLockTimeout> VaultAutoLockTimeout { get; } = new(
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
        DefaultWorkspaceExcludes);

    public static Setting<ImmutableDictionary<string, string>> PathVariables { get; } = new(
        Owner,
        "workspace.path-variables",
        ImmutableDictionary<string, string>.Empty);

    public static Setting<int> WorkspaceSearchMaxEntries { get; } = new(
        Owner,
        "workspace.search-max-entries",
        50_000);

    public static Setting<string> KnowledgePreferredLanguage { get; } = new(
        Owner,
        "knowledge.preferred-language",
        string.Empty);

    public static ImmutableArray<SettingDefinition> All { get; } =
    [
        Language,
        KeyboardBindings,
        DocumentAssociations,
        FileSystemProviders,
        VaultAutoLockTimeout,
        DeveloperMode,
        ShowHiddenFiles,
        LargeFileWarningThresholdMb,
        WorkspaceExcludes,
        PathVariables,
        WorkspaceSearchMaxEntries,
        KnowledgePreferredLanguage
    ];
}
