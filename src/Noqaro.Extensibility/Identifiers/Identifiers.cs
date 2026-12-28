namespace Noqaro.Extensibility;

// Declarations only. Noqaro.Identifiers.Generators expands each one into a complete identifier
// (constructors, Parse/TryParse, ordering, JSON converter), so a new kind costs one line.

[ContributionIdentifier("command")]
public readonly partial record struct CommandId;

[ContributionIdentifier("document model")]
public readonly partial record struct DocumentModelId;

[ContributionIdentifier("editor")]
public readonly partial record struct EditorId;

[ContributionIdentifier("tool window")]
public readonly partial record struct ToolWindowId;

[ContributionIdentifier("view tab")]
public readonly partial record struct ViewTabId;

[ContributionIdentifier("contextual tool window")]
public readonly partial record struct ContextualToolWindowId;

[ContributionIdentifier("setting")]
public readonly partial record struct SettingId;

[ContributionIdentifier("settings page")]
public readonly partial record struct SettingsPageId;

[ContributionIdentifier("account provider")]
public readonly partial record struct AccountProviderId;

[ContributionIdentifier("knowledge topic")]
public readonly partial record struct KnowledgeTopicId;

[ContributionIdentifier("diagnostic source")]
public readonly partial record struct DiagnosticSourceId;

[ContributionIdentifier("brokered service")]
public readonly partial record struct BrokeredServiceId;

[InstanceIdentifier("doc")]
public readonly partial record struct DocumentId;

[InstanceIdentifier("ntf")]
public readonly partial record struct NotificationId;

[InstanceIdentifier("ws")]
public readonly partial record struct WorkspaceId;

[InstanceIdentifier("mnt")]
public readonly partial record struct MountId;
