using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using NuGet.Versioning;
using Noqaro.Extensibility;

namespace Noqaro.Kernel;

internal sealed class ScopedLocalizationKeyJsonConverter : JsonConverter<ScopedLocalizationKey>
{
    public override ScopedLocalizationKey Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString();
        return ScopedLocalizationKey.TryParse(raw, out var key)
            ? key
            : throw new JsonException($"Invalid scoped localization key '{raw}'. Expected '<owner>/<key>'.");
    }

    public override void Write(Utf8JsonWriter writer, ScopedLocalizationKey value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

[JsonConverter(typeof(ScopedLocalizationKeyJsonConverter))]
public readonly record struct ScopedLocalizationKey : IComparable<ScopedLocalizationKey>
{
    public ScopedLocalizationKey(ExtensionId owner, LocalizationKey key)
    {
        if (!owner.IsInitialized)
            throw new ArgumentException("ScopedLocalizationKey requires an initialized ExtensionId.", nameof(owner));
        if (!key.IsInitialized)
            throw new ArgumentException("ScopedLocalizationKey requires an initialized LocalizationKey.", nameof(key));

        Owner = owner;
        Key = key;
    }

    public ScopedLocalizationKey(ExtensionId owner, string localKey)
        : this(owner, new LocalizationKey(localKey))
    {
    }

    public ExtensionId Owner { get; }
    public LocalizationKey Key { get; }
    public bool IsInitialized => Owner.IsInitialized && Key.IsInitialized;

    public static ScopedLocalizationKey Parse(string value) =>
        TryParse(value, out var result)
            ? result
            : throw new FormatException($"Invalid scoped localization key '{value}'. Expected '<owner>/<key>'.");

    public static bool TryParse([NotNullWhen(true)] string? value, out ScopedLocalizationKey result)
    {
        if (!string.IsNullOrWhiteSpace(value) &&
            IdentifierGrammar.TrySplit(value, out var ownerText, out var localKey) &&
            ExtensionId.TryParse(ownerText, null, out var owner) &&
            LocalizationKey.TryCreate(localKey, out var key))
        {
            result = new ScopedLocalizationKey(owner, key);
            return true;
        }

        result = default;
        return false;
    }

    public int CompareTo(ScopedLocalizationKey other)
    {
        var c = Owner.CompareTo(other.Owner);
        return c != 0 ? c : Key.CompareTo(other.Key);
    }

    public override string ToString() => IsInitialized ? $"{Owner.Value}/{Key.Value}" : string.Empty;
}

public static class HostContract
{
    public const string ManifestFileName = SdkSymbolNames.ManifestFileName;
    public const string PackageFileExtension = SdkSymbolNames.PackageFileExtension;

    public const string ReservedOwnerPrefix = IdentifierGrammar.ReservedOwnerSegment;
    public const string WorkbenchOwnerId = "noqaro.workbench";
    public const string ApplicationOwnerId = "noqaro.application";
    public const string UnknownOwnerId = "noqaro.unknown";

    public static ExtensionId WorkbenchOwner { get; } = new(WorkbenchOwnerId);
    public static ExtensionId ApplicationOwner { get; } = new(ApplicationOwnerId);
    public static ExtensionId UnknownOwner { get; } = new(UnknownOwnerId);
    public static ScopedLocalizationKey WorkbenchDisplayName { get; } = new(WorkbenchOwner, "extension-name");

    public static NuGetVersion SdkVersion { get; } = new(HostContractVersion.SdkMajor, HostContractVersion.SdkMinor, HostContractVersion.SdkPatch);
    public static string DefaultSdkRange => HostContractVersion.DefaultSdkRange;

    public static string PortableRuntimeIdentifier { get; } = ComputePortableRuntimeIdentifier();

    private static string ComputePortableRuntimeIdentifier()
    {
        var os = OperatingSystem.IsWindows() ? "win"
            : OperatingSystem.IsMacOS() ? "osx"
            : OperatingSystem.IsLinux() ? "linux"
            : "unknown";
        var arch = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            var other => other.ToString().ToLowerInvariant()
        };
        return $"{os}-{arch}";
    }

    public static bool IsRuntimeIdentifierCompatible(
        string? requiredRid,
        string? hostPortableRid = null,
        string? hostExactRid = null)
    {
        if (string.IsNullOrWhiteSpace(requiredRid))
            return true;

        var portable = hostPortableRid ?? PortableRuntimeIdentifier;
        if (string.Equals(requiredRid, portable, StringComparison.OrdinalIgnoreCase))
            return true;

        var exact = hostExactRid ?? RuntimeInformation.RuntimeIdentifier;
        return !string.IsNullOrWhiteSpace(exact) &&
               string.Equals(requiredRid, exact, StringComparison.OrdinalIgnoreCase);
    }
}

public static class ProductIdentityExtensions
{
    public static ReadOnlySpan<byte> SingleInstanceAckFrame => "ACK1"u8;

    extension(ProductIdentity product)
    {
        public string WorkbenchDisplayName => $"{product.DisplayName} Workbench";
        public string HostDisplayName => product.DisplayName;
        public string LogFilePrefix => product.Slug;

        public string WindowsMutexPrefix => $@"Local\{product.Slug}.instance.v1.";
        public string WindowsPipePrefix => $"{product.Slug}.activation.v1.";
        public string UnixInstanceFilePrefix => $"{product.Slug}-act-v1-";

        public string ExtensionPackageProgId => $"{product.Slug}.extension-package";
        public string ExtensionPackageFriendlyName => $"{product.DisplayName} Extension Package";
        public string UriProtocolDescription => $"URL:{product.DisplayName} Protocol";

        public string LinuxDesktopFileName => $"{product.Slug}-url-handler.desktop";
        public string LinuxDesktopDisplayName => $"{product.DisplayName} URL Handler";
        public string LinuxExtensionMimeType => $"application/x-{product.Slug}-extension";

        public string VaultConsentDefaultPrompt => $"{product.DisplayName} Vault Authentication";
    }
}
