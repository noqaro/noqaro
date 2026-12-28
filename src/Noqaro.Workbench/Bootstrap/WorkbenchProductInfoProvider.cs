using System.Reflection;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Shell.Windowing;

internal sealed class WorkbenchProductInfoProvider
{
    private readonly ProductIdentity _product;
    private readonly Lazy<string> _licenseText;
    private readonly Lazy<string> _noticesText;

    public WorkbenchProductInfoProvider(
        ProductIdentity product,
        Func<string>? licenseTextProvider = null,
        Func<string>? noticesTextProvider = null,
        Assembly? versionSourceAssembly = null)
    {
        _product = product;
        _licenseText = new Lazy<string>(() => licenseTextProvider?.Invoke() ?? string.Empty);
        _noticesText = new Lazy<string>(() => noticesTextProvider?.Invoke() ?? string.Empty);

        var assembly = versionSourceAssembly ?? Assembly.GetEntryAssembly() ?? typeof(WorkbenchProductInfoProvider).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Version = string.IsNullOrWhiteSpace(informational)
            ? assembly.GetName().Version?.ToString(3) ?? HostContract.SdkVersion.ToString()
            : informational.Split('+')[0];
    }

    public string ProductName => _product.DisplayName;
    public string Version { get; }
    public string LicenseIdentifier => _product.LicenseIdentifier;
    public string CopyrightNotice => _product.CopyrightNotice;
    public string LicenseText => _licenseText.Value;
    public string NoticesText => _noticesText.Value;
}
