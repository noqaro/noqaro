using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Noqaro.Extensibility;
using Zio;

namespace Noqaro.Workbench.Secrets;

internal static class VaultCryptoEngine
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
            VaultFormatSpec.FormatVersion,
            VaultFormatSpec.KdfAlgorithmName,
            iterations,
            Convert.ToBase64String(salt),
            Convert.ToBase64String(nonce),
            Convert.ToBase64String(tag),
            Convert.ToBase64String(ciphertext),
            antiPhishingPhrase);
    }

    public static PinEnvelopeRecord WrapPinRootKey(
        ReadOnlySpan<byte> rootKey,
        string pin,
        int iterations)
    {
        var header = WrapRootKey(rootKey, pin, VaultFormatSpec.PinEnvelopeAad, iterations, string.Empty);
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
        if (record.Version != VaultFormatSpec.FormatVersion ||
            !string.Equals(record.Kdf, VaultFormatSpec.KdfAlgorithmName, StringComparison.Ordinal) ||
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

    public static bool TryUnwrapPinRootKey(
        PinEnvelopeRecord record,
        string pin,
        out byte[] rootKey)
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
        return TryUnwrapRootKey(header, pin, VaultFormatSpec.PinEnvelopeAad, out rootKey);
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
        HKDF.DeriveKey(HashAlgorithmName.SHA384, rootKey, KeyBytes, info: VaultFormatSpec.CatalogAad.ToArray());

    public static byte[] DeriveEntryKey(byte[] rootKey, ExtensionId extensionId, SecretKey key) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA384, rootKey, KeyBytes, info: VaultFormatSpec.BuildSecretDekInfo(extensionId, key));

    public static UPath ComputeBlindCatalogPath(ExtensionId extensionId, byte[] rootKey)
    {
        using var fileNameKey = new SensitiveBuffer(
            HKDF.DeriveKey(HashAlgorithmName.SHA384, rootKey, KeyBytes, info: VaultFormatSpec.CatalogFileNameContext.ToArray()));
        var mac = HMACSHA384.HashData(fileNameKey.Bytes, Encoding.UTF8.GetBytes(extensionId.Value));
        return VaultFormatSpec.FormatCatalogPath(Convert.ToHexStringLower(mac.AsSpan(0, 16)));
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

    public static byte[] EncryptBlob(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> aad)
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
