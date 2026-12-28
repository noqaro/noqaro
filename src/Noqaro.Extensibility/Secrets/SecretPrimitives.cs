using System.Collections.Immutable;

namespace Noqaro.Extensibility;

public enum SecretAccessMode
{
    Interactive = 0,
    Silent = 1,
}

public enum SecretVaultState
{
    Uninitialized = 0,
    Locked = 1,
    Unlocked = 2,
}

public sealed record SecretOptions
{
    public string? DisplayName { get; init; }
}

public sealed record SecretMetadata(
    SecretKey Key,
    string? DisplayName,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SecretPromptRequest
{
    public required string Title { get; init; }
    public required string Description { get; init; }
    public string? Placeholder { get; init; }
    public string? ConfirmButtonText { get; init; }
}

public sealed record SecretValue(string Plaintext, SecretMetadata Metadata);
public sealed record SecretNotFound(SecretKey Key);
public sealed record SecretMetadataFound(SecretMetadata Metadata);
public sealed record SecretStored(SecretMetadata Metadata);
public sealed record SecretsListed(ImmutableArray<SecretMetadata> Items);

public sealed record SecretVaultLocked
{
    private SecretVaultLocked() { }
    public static SecretVaultLocked Instance { get; } = new();
}

public sealed record SecretPromptCanceled
{
    private SecretPromptCanceled() { }
    public static SecretPromptCanceled Instance { get; } = new();
}

public sealed record SecretDeleted
{
    private SecretDeleted() { }
    public static SecretDeleted Instance { get; } = new();
}

public union SecretReadResult(
    SecretValue,
    SecretNotFound,
    SecretVaultLocked);

public union SecretMetadataResult(
    SecretMetadataFound,
    SecretNotFound,
    SecretVaultLocked);

public union SecretWriteResult(
    SecretStored,
    SecretVaultLocked);

public union SecretPromptResult(
    SecretStored,
    SecretPromptCanceled,
    SecretVaultLocked);

public union SecretDeleteResult(
    SecretDeleted,
    SecretNotFound,
    SecretVaultLocked);

public union SecretListResult(
    SecretsListed,
    SecretVaultLocked);

public enum SecretChangeKind
{
    Written,
    Rotated,
    Deleted
}

public sealed record SecretChangedEvent(
    SecretKey Key,
    SecretChangeKind Kind);
