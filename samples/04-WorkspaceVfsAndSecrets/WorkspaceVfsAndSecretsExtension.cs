using System.Buffers;
using System.Collections.Frozen;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using R3;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Samples.WorkspaceVfsAndSecrets;

[Extension(
    "samples.workspace-vfs-secrets",
    L10n.Keys.ExtName,
    Description = L10n.Keys.ExtDescription,
    Publisher = "Noqaro Samples",
    License = "MIT",
    HomepageUrl = "https://noqaro.com/docs/sdk",
    Support = "https://github.com/noqaro/noqaro/issues",
    ReadmePath = "README.md",
    TermsPath = "TERMS.md")]
public sealed class WorkspaceVfsAndSecretsExtension : NoqaroExtension
{
    public override void Configure(IExtensionApplicationBuilder builder)
    {
        builder.AddFileSystem(
            "memvault",
            new FileSystemOptions { DisplayName = L10n.FsMemvault },
            static (_, ct) => MemoryVaultFileSystem.CreateAsync(ct));

        builder.Commands.Add<VaultCommands>(commands => commands
            .Add("open-vault-note", c => c.OpenVaultNoteCommand, new CommandOptions { Title = L10n.CmdOpenVaultNote, Icon = IntellijIcons.Nodes.Folder })
            .Add("inspect-workspace", c => c.InspectWorkspaceCommand, new CommandOptions { Title = L10n.CmdInspectWorkspace, Icon = IntellijIcons.General.ShowAsTree })
            .Add("configure-api-token", c => c.ConfigureApiTokenCommand, new CommandOptions { Title = L10n.CmdConfigureApiToken, Icon = IntellijIcons.General.Locked })
            .Add("verify-api-token", c => c.VerifyApiTokenCommand, new CommandOptions { Title = L10n.CmdVerifyApiToken, Icon = IntellijIcons.Actions.Checked })
            .Add("delete-api-token", c => c.DeleteApiTokenCommand, new CommandOptions { Title = L10n.CmdDeleteApiToken, Icon = IntellijIcons.General.Delete }));
    }
}

public sealed class MemoryVaultFileSystem(MemoryFileSystemAsync memory) : ComposeFileSystemAsync(memory), IFileSystemFavorites
{
    private static readonly FrozenDictionary<UPath, string> SeedFiles = new Dictionary<UPath, string>
    {
        ["/notes/welcome.txt"] = "Stored in the memvault:// Zio virtual file system.",
        ["/notes/sample.noqtodo"] = """[{"text":"Inspect memvault:// mount","done":true},{"text":"Configure API token","done":false}]"""
    }.ToFrozenDictionary();

    public static async Task<IFileSystemAsync> CreateAsync(CancellationToken cancellationToken)
    {
        var memory = new MemoryFileSystemAsync();
        await memory.CreateDirectoryAsync("/notes", cancellationToken);
        foreach (var (path, content) in SeedFiles)
            await memory.WriteAllTextAsync(path, content, cancellationToken);

        return new MemoryVaultFileSystem(memory);
    }

    public IReadOnlyList<FileSystemFavorite> GetFavorites() =>
    [
        new FileSystemFavorite("/notes", "Scratch Notes")
    ];

    protected override UPath ConvertPathToDelegate(UPath path) => path;
    protected override UPath ConvertPathFromDelegate(UPath path) => path;
}

public static class VaultSecrets
{
    public static readonly SecretKey ApiToken = new("api-token");
}

public sealed partial class VaultCommands(
    IEditors editors,
    IWorkspace workspace,
    ISecrets secrets,
    IDialogs dialogs,
    ILocalization loc,
    INotifications notifications)
{
    private static readonly ResourceUri WelcomeNoteUri = new(new ResourceScheme("memvault"), "/notes/welcome.txt");
    private static readonly SearchValues<char> DisallowedTokenChars = SearchValues.Create(" \t\r\n");

    [RelayCommand]
    public async Task OpenVaultNoteAsync(CancellationToken ct)
    {
        var result = await editors.OpenAsync(WelcomeNoteUri, chooseEditor: false, ct);
        if (result.Value is ResourceOpenFailed failed)
            notifications.Post(loc.VfsTitle, failed.Message, NotificationSeverity.Warning);
    }

    [RelayCommand]
    public void InspectWorkspace()
    {
        var message = workspace.State.CurrentValue switch
        {
            NoWorkspace => loc.VfsNoWorkspace,
            OpenWorkspace open => loc.VfsWorkspaceSummary(open.Name, open.Mounts.Length)
        };

        notifications.Post(loc.VfsTitle, message, NotificationSeverity.Information);
    }

    [RelayCommand]
    public async Task ConfigureApiTokenAsync(CancellationToken ct)
    {
        var result = await secrets.PromptAndStoreAsync(
            VaultSecrets.ApiToken,
            new SecretPromptRequest
            {
                Title = loc.SecretPromptTitle,
                Description = loc.SecretPromptDescription,
                Placeholder = "tok_live_..."
            },
            new SecretOptions
            {
                DisplayName = loc.SecretApiToken
            },
            cancellationToken: ct);

        var (severity, message) = result switch
        {
            SecretStored => (NotificationSeverity.Success, loc.SecretStored),
            SecretPromptCanceled => (NotificationSeverity.Information, loc.SecretCanceled),
            SecretVaultLocked => (NotificationSeverity.Information, loc.SecretCanceled)
        };

        notifications.Post(loc.SecretsTitle, message, severity);
    }

    [RelayCommand]
    public async Task VerifyApiTokenAsync(CancellationToken ct)
    {
        var result = await secrets.GetAsync(VaultSecrets.ApiToken, cancellationToken: ct);

        var (severity, message) = result switch
        {
            SecretValue val when val.Plaintext.AsSpan().ContainsAny(DisallowedTokenChars) => (
                NotificationSeverity.Warning,
                loc.SecretUnlockedInvalid(val.Plaintext.Length)),
            SecretValue val => (
                NotificationSeverity.Success,
                loc.SecretUnlockedValid(val.Plaintext.Length)),
            SecretNotFound => (
                NotificationSeverity.Information,
                loc.SecretNotFound),
            SecretVaultLocked => (
                NotificationSeverity.Information,
                loc.SecretCanceled)
        };

        notifications.Post(loc.SecretsTitle, message, severity);
    }

    [RelayCommand]
    public async Task DeleteApiTokenAsync(CancellationToken ct)
    {
        var metadataResult = await secrets.GetMetadataAsync(VaultSecrets.ApiToken, SecretAccessMode.Interactive, ct);
        if (metadataResult.Value is not SecretMetadataFound)
        {
            notifications.Post(loc.SecretsTitle, loc.SecretNotFound, NotificationSeverity.Information);
            return;
        }

        var confirmed = await dialogs.ConfirmAsync(
            loc.SecretDeleteConfirmBody,
            loc.SecretDeleteConfirmTitle,
            loc.SecretDeleteConfirmOk);

        if (!confirmed)
            return;

        if ((await secrets.DeleteAsync(VaultSecrets.ApiToken, ct)).Value is SecretDeleted)
            notifications.Post(loc.SecretsTitle, loc.SecretDeleted, NotificationSeverity.Information);
    }
}
