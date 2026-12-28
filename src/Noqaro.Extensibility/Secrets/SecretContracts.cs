using R3;

namespace Noqaro.Extensibility;

public sealed record SecretKey
{
    public SecretKey(string localName)
    {
        ContributionValidation.ValidateLocalNameOnly(localName, nameof(localName));
        LocalName = localName;
    }

    public string LocalName { get; }

    public override string ToString() => LocalName;
}

public interface ISecrets
{
    ReadOnlyReactiveProperty<SecretVaultState> State { get; }

    Task<SecretReadResult> GetAsync(
        SecretKey key,
        SecretAccessMode mode = SecretAccessMode.Interactive,
        CancellationToken cancellationToken = default);

    /// <summary>Does not decrypt the stored secret value.</summary>
    Task<SecretMetadataResult> GetMetadataAsync(
        SecretKey key,
        SecretAccessMode mode = SecretAccessMode.Silent,
        CancellationToken cancellationToken = default);

    Task<SecretWriteResult> SetAsync(
        SecretKey key,
        string value,
        SecretOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<SecretPromptResult> PromptAndStoreAsync(
        SecretKey key,
        SecretPromptRequest prompt,
        SecretOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<SecretDeleteResult> DeleteAsync(
        SecretKey key,
        CancellationToken cancellationToken = default);

    Task<SecretListResult> ListAsync(
        SecretAccessMode mode = SecretAccessMode.Silent,
        CancellationToken cancellationToken = default);

    Observable<SecretChangedEvent> Changes { get; }
}
