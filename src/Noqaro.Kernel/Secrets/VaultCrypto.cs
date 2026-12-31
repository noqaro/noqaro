using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Noqaro.Extensibility;

using Zio;

namespace Noqaro.Kernel.Secrets;

public enum VaultAutoLockTimeout
{
    OnExit = 0,
    Minutes5 = 5,
    Minutes15 = 15,
    Minutes60 = 60
}

public readonly record struct VaultStartupState(
    bool HasHeader,
    string AntiPhishingPhrase,
    bool PinPersistent);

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

public sealed record VaultUnlockAttempt(string Value, bool UsedPin);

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

public interface ISecretPrompts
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

public sealed class NullSecretPrompts : ISecretPrompts
{
    private NullSecretPrompts() { }
    public static NullSecretPrompts Instance { get; } = new();

    public Task<string?> PromptSecretAsync(SecretInputPromptContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    public Task<(string MasterPassword, string AntiPhishingPhrase)?> PromptCreateMasterPasswordAsync(CancellationToken cancellationToken = default) =>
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

    public Task<string?> PromptEditAntiPhishingPhraseAsync(string currentPhrase, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
}

public static class VaultSpec
{
    public const int FormatVersion = 1;
    public const string KdfAlgorithmName = "PBKDF2-HMAC-SHA512";
    public const int DefaultKdfIterations = 600_000;
    public const int MaxPinFailedAttempts = 5;
    public const int MinMasterPasswordLength = 6;
    public const int MinPinLength = 4;
    public const int MaxPinLength = 12;
    public const int MinAntiPhishingPhraseLength = 1;
    public const int MaxAntiPhishingPhraseLength = 8;

    public const string DirectoryName = ".vault";
    public const string VaultHeaderFileName = "vault.json";
    public const string PinEnvelopeFileName = "pin.json";
    public const string CatalogFilePrefix = "e_";
    public const string CatalogFileExtension = ".vlt";

    public static ReadOnlySpan<byte> VaultHeaderAad => "noqaro.vault.v1.header-aad"u8;
    public static ReadOnlySpan<byte> PinEnvelopeAad => "noqaro.vault.v1.pin-aad"u8;
    public static ReadOnlySpan<byte> CatalogAad => "noqaro.vault.v1.catalog-aad"u8;
    public static ReadOnlySpan<byte> CatalogFileNameContext => "noqaro.vault.v1.catalog-name"u8;

    public const string SecretDekInfoPrefix = "noqaro.vault.v1.secret-dek";

    public static UPath VaultDirectory { get; } = UPath.Root / DirectoryName;
    public static UPath VaultHeaderPath { get; } = VaultDirectory / VaultHeaderFileName;
    public static UPath PinEnvelopePath { get; } = VaultDirectory / PinEnvelopeFileName;

    public static UPath FormatCatalogPath(string hmacHex) =>
        VaultDirectory / $"{CatalogFilePrefix}{hmacHex}{CatalogFileExtension}";

    public static byte[] BuildSecretDekInfo(ExtensionId extensionId, SecretKey key) =>
        Encoding.UTF8.GetBytes($"{SecretDekInfoPrefix}:{extensionId.Value}:{key.LocalName}");

    public static bool IsValidAntiPhishingPhrase(string? phrase)
    {
        if (string.IsNullOrEmpty(phrase))
            return false;

        var trimmed = phrase.Trim();
        if (trimmed.Length != phrase.Length ||
            trimmed.Length < MinAntiPhishingPhraseLength ||
            trimmed.Length > MaxAntiPhishingPhraseLength)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            if (!char.IsLetterOrDigit(ch))
                return false;
        }

        return true;
    }
}

internal static class VaultCrypto
{
    public const int KeyBytes = 32;
    public const int SaltBytes = 32;
    public const int NonceBytes = 12;
    public const int TagBytes = 16;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static VaultHeaderRecord WrapRootKey(
        ReadOnlySpan<byte> rootKey,
        string secret,
        ReadOnlySpan<byte> aad,
        int iterations,
        string antiPhishingPhrase)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var tag = new byte[TagBytes];
        var ciphertext = new byte[rootKey.Length];

        using var kek = new SensitiveBuffer(DeriveKek(secret, salt, iterations));
        EncryptAesGcm(kek.Bytes, nonce, rootKey, ciphertext, tag, aad);

        return new VaultHeaderRecord(
            VaultSpec.FormatVersion,
            VaultSpec.KdfAlgorithmName,
            iterations,
            Convert.ToBase64String(salt),
            Convert.ToBase64String(nonce),
            Convert.ToBase64String(tag),
            Convert.ToBase64String(ciphertext),
            antiPhishingPhrase);
    }

    public static PinEnvelopeRecord WrapPinRootKey(ReadOnlySpan<byte> rootKey, string pin, int iterations)
    {
        var header = WrapRootKey(rootKey, pin, VaultSpec.PinEnvelopeAad, iterations, string.Empty);
        return new PinEnvelopeRecord(
            header.Version,
            header.Kdf,
            header.Iterations,
            header.SaltBase64,
            header.NonceBase64,
            header.TagBase64,
            header.WrappedRootKeyBase64,
            FailedAttempts: 0);
    }

    public static bool TryUnwrapRootKey(
        VaultHeaderRecord record,
        string secret,
        ReadOnlySpan<byte> aad,
        out byte[] rootKey)
    {
        rootKey = [];
        if (record.Version != VaultSpec.FormatVersion ||
            !string.Equals(record.Kdf, VaultSpec.KdfAlgorithmName, StringComparison.Ordinal) ||
            record.Iterations <= 0)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(record.SaltBase64);
            var nonce = Convert.FromBase64String(record.NonceBase64);
            var tag = Convert.FromBase64String(record.TagBase64);
            var ciphertext = Convert.FromBase64String(record.WrappedRootKeyBase64);

            using var kek = new SensitiveBuffer(DeriveKek(secret, salt, record.Iterations));
            rootKey = DecryptAesGcm(kek.Bytes, nonce, tag, ciphertext, aad);
            return rootKey.Length == KeyBytes;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return false;
        }
    }

    public static bool TryUnwrapPinRootKey(PinEnvelopeRecord record, string pin, out byte[] rootKey)
    {
        var header = new VaultHeaderRecord(
            record.Version,
            record.Kdf,
            record.Iterations,
            record.SaltBase64,
            record.NonceBase64,
            record.TagBase64,
            record.WrappedRootKeyBase64,
            string.Empty);
        return TryUnwrapRootKey(header, pin, VaultSpec.PinEnvelopeAad, out rootKey);
    }

    public static byte[] DeriveKek(string secret, byte[] salt, int iterations)
    {
        var secretBytes = Encoding.UTF8.GetBytes(secret);
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(secretBytes, salt, iterations, HashAlgorithmName.SHA512, KeyBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
        }
    }

    public static byte[] DeriveCatalogKey(byte[] rootKey) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA384, rootKey, KeyBytes, info: VaultSpec.CatalogAad.ToArray());

    public static byte[] DeriveEntryKey(byte[] rootKey, ExtensionId extensionId, SecretKey key) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA384, rootKey, KeyBytes, info: VaultSpec.BuildSecretDekInfo(extensionId, key));

    public static UPath ComputeBlindCatalogPath(ExtensionId extensionId, byte[] rootKey)
    {
        using var fileNameKey = new SensitiveBuffer(
            HKDF.DeriveKey(HashAlgorithmName.SHA384, rootKey, KeyBytes, info: VaultSpec.CatalogFileNameContext.ToArray()));
        var mac = HMACSHA384.HashData(fileNameKey.Bytes, Encoding.UTF8.GetBytes(extensionId.Value));
        return VaultSpec.FormatCatalogPath(Convert.ToHexStringLower(mac.AsSpan(0, 16)));
    }

    public static void EncryptAesGcm(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> plaintext,
        Span<byte> ciphertext,
        Span<byte> tag,
        ReadOnlySpan<byte> aad)
    {
        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
    }

    public static byte[] EncryptBlob(ReadOnlySpan<byte> key, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> aad)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagBytes];

        using (var aes = new AesGcm(key, TagBytes))
            aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);

        var blob = new byte[NonceBytes + TagBytes + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, blob, 0, NonceBytes);
        Buffer.BlockCopy(tag, 0, blob, NonceBytes, TagBytes);
        Buffer.BlockCopy(ciphertext, 0, blob, NonceBytes + TagBytes, ciphertext.Length);
        return blob;
    }

    public static byte[] DecryptAesGcm(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> tag,
        ReadOnlySpan<byte> ciphertext,
        ReadOnlySpan<byte> aad)
    {
        var plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(key, TagBytes);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
        return plaintext;
    }

    public sealed class SensitiveBuffer(byte[] bytes) : IDisposable
    {
        public byte[] Bytes => bytes;
        public void Dispose() => CryptographicOperations.ZeroMemory(bytes);
    }

    public sealed record VaultHeaderRecord(
        int Version,
        string Kdf,
        int Iterations,
        string SaltBase64,
        string NonceBase64,
        string TagBase64,
        string WrappedRootKeyBase64,
        string AntiPhishingPhrase);

    public sealed record PinEnvelopeRecord(
        int Version,
        string Kdf,
        int Iterations,
        string SaltBase64,
        string NonceBase64,
        string TagBase64,
        string WrappedRootKeyBase64,
        int FailedAttempts);

    public sealed record StoredSecretEntry(
        SecretMetadata Metadata,
        string NonceBase64,
        string TagBase64,
        string CiphertextBase64);

    public sealed class SecretCatalogFile
    {
        public string ExtensionId { get; set; } = string.Empty;
        public Dictionary<string, StoredSecretEntry> Entries { get; set; } = new(StringComparer.Ordinal);
    }
}
