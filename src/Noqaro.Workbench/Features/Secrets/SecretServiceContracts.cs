using Noqaro.Extensibility;

namespace Noqaro.Workbench.Secrets;

public sealed record SecretInputPromptContext(
    ExtensionId ExtensionId,
    string ExtensionDisplayName,
    SecretKey Key,
    SecretPromptRequest Prompt,
    string AntiPhishingPhrase);

public sealed record VaultUnlockContext(
    string? RequestingExtensionDisplayName,
    string AntiPhishingPhrase,
    bool CanUsePin,
    int RemainingPinAttempts);

public sealed record VaultUnlockAttempt(
    string Value,
    bool UsedPin);

public sealed record VaultUnlocked
{
    private VaultUnlocked() { }
    public static VaultUnlocked Instance { get; } = new();
}

public sealed record VaultWrongMasterPassword
{
    private VaultWrongMasterPassword() { }
    public static VaultWrongMasterPassword Instance { get; } = new();
}

public sealed record VaultWrongPin(int RemainingAttempts);

public sealed record VaultPinRevoked
{
    private VaultPinRevoked() { }
    public static VaultPinRevoked Instance { get; } = new();
}

public union VaultUnlockAttemptResult(
    VaultUnlocked,
    VaultWrongMasterPassword,
    VaultWrongPin,
    VaultPinRevoked);

public sealed record StoredSecretAuditItem(
    ExtensionId ExtensionId,
    string ExtensionDisplayName,
    SecretMetadata Metadata);

public interface ISecretPromptPort
{
    Task<string?> PromptSecretAsync(
        SecretInputPromptContext context,
        CancellationToken cancellationToken = default);

    Task<(string MasterPassword, string AntiPhishingPhrase)?> PromptCreateMasterPasswordAsync(
        CancellationToken cancellationToken = default);

    Task<bool> PromptUnlockVaultAsync(
        VaultUnlockContext context,
        Func<VaultUnlockAttempt, CancellationToken, Task<VaultUnlockAttemptResult>> tryUnlock,
        Func<CancellationToken, Task<bool>> resetVault,
        CancellationToken cancellationToken = default);

    Task<(string CurrentPassword, string NewPassword)?> PromptChangeMasterPasswordAsync(
        string antiPhishingPhrase,
        Func<string, CancellationToken, Task<bool>> verifyCurrentPassword,
        CancellationToken cancellationToken = default);

    Task<(string Pin, bool PersistAcrossRestarts)?> PromptSetPinAsync(
        string antiPhishingPhrase,
        bool initialPersistAcrossRestarts,
        CancellationToken cancellationToken = default);

    Task<string?> PromptEditAntiPhishingPhraseAsync(
        string currentPhrase,
        CancellationToken cancellationToken = default);
}

public sealed class CancelAllSecretPromptPort : ISecretPromptPort
{
    private CancelAllSecretPromptPort() { }
    public static CancelAllSecretPromptPort Instance { get; } = new();

    public Task<string?> PromptSecretAsync(
        SecretInputPromptContext context,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    public Task<(string MasterPassword, string AntiPhishingPhrase)?> PromptCreateMasterPasswordAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult<(string, string)?>(null);

    public Task<bool> PromptUnlockVaultAsync(
        VaultUnlockContext context,
        Func<VaultUnlockAttempt, CancellationToken, Task<VaultUnlockAttemptResult>> tryUnlock,
        Func<CancellationToken, Task<bool>> resetVault,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    public Task<(string CurrentPassword, string NewPassword)?> PromptChangeMasterPasswordAsync(
        string antiPhishingPhrase,
        Func<string, CancellationToken, Task<bool>> verifyCurrentPassword,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<(string, string)?>(null);

    public Task<(string Pin, bool PersistAcrossRestarts)?> PromptSetPinAsync(
        string antiPhishingPhrase,
        bool initialPersistAcrossRestarts,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<(string, bool)?>(null);

    public Task<string?> PromptEditAntiPhishingPhraseAsync(
        string currentPhrase,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
}
