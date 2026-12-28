using System.Text;
using Noqaro.Extensibility;
using Zio;

namespace Noqaro.Workbench.Secrets;

public enum VaultAutoLockTimeout
{
    OnExit = 0,
    Minutes5 = 5,
    Minutes15 = 15,
    Minutes60 = 60
}

public static class VaultFormatSpec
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
