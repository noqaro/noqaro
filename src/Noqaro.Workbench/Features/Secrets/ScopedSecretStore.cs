using Noqaro.Extensibility;
using R3;

namespace Noqaro.Workbench.Secrets;

public sealed class ScopedSecretStore(
    ExtensionId extensionId,
    EnvelopeSecretVault vault) : ISecrets
{
    public ReadOnlyReactiveProperty<SecretVaultState> State => vault.State;

    public Task<SecretReadResult> GetAsync(
        SecretKey key,
        SecretAccessMode mode = SecretAccessMode.Interactive,
        CancellationToken ct = default) =>
        vault.GetForExtensionAsync(extensionId, key, mode, ct);

    public Task<SecretMetadataResult> GetMetadataAsync(
        SecretKey key,
        SecretAccessMode mode = SecretAccessMode.Silent,
        CancellationToken ct = default) =>
        vault.GetMetadataAsync(extensionId, key, mode, ct);

    public Task<SecretWriteResult> SetAsync(
        SecretKey key,
        string value,
        SecretOptions? options = null,
        CancellationToken ct = default) =>
        vault.SetForExtensionAsync(extensionId, key, value, options, ct);

    public Task<SecretPromptResult> PromptAndStoreAsync(
        SecretKey key,
        SecretPromptRequest prompt,
        SecretOptions? options = null,
        CancellationToken ct = default) =>
        vault.PromptAndStoreForExtensionAsync(extensionId, key, prompt, options, ct);

    public Task<SecretDeleteResult> DeleteAsync(
        SecretKey key,
        CancellationToken ct = default) =>
        vault.DeleteAsync(extensionId, key, ct);

    public Task<SecretListResult> ListAsync(
        SecretAccessMode mode = SecretAccessMode.Silent,
        CancellationToken ct = default) =>
        vault.ListAsync(extensionId, mode, ct);

    public Observable<SecretChangedEvent> Changes =>
        Observable.Create<SecretChangedEvent>(observer => vault.Subscribe(extensionId, observer.OnNext));
}
