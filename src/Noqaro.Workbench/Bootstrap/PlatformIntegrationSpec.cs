using Noqaro.Extensibility;

namespace Noqaro.Workbench.Platform;

internal static class PlatformIntegrationSpec
{
    public static ReadOnlySpan<byte> SingleInstanceAckFrame => "ACK1"u8;

    extension(ProductIdentity product)
    {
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
