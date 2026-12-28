using Noqaro.Extensibility;

namespace Noqaro.Workbench.Features.Settings;

internal static class WorkspaceSettingsSection
{
    public static readonly SettingsPageId Id = new($"{HostContract.WorkbenchOwnerId}/workspace");
}

internal static class AccountsSettingsSection
{
    public static readonly SettingsPageId Id = new($"{HostContract.WorkbenchOwnerId}/accounts");
}
