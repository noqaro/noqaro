using System.Runtime.InteropServices;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Features.About;

internal sealed record AboutDetailRow(string Label, string Value, bool IsMonospace = false);

internal sealed class AboutViewModel : ViewModelBase
{
    internal AboutViewModel(WorkbenchProductInfoProvider info, ILocalization localization)
    {
        ProductName = info.ProductName;
        UseNoqaroBrandLockup = string.Equals(info.ProductName, "Noqaro", StringComparison.OrdinalIgnoreCase);
        VersionBadge = $"v{info.Version}";
        CopyrightNotice = info.CopyrightNotice;
        LicenseText = info.LicenseText;
        NoticesText = info.NoticesText;

        OverviewRows =
        [
            new AboutDetailRow(localization[L10n.AboutLabelVersion], info.Version, IsMonospace: true),
            new AboutDetailRow(localization[L10n.AboutLabelLicense], info.LicenseIdentifier, IsMonospace: true),
            new AboutDetailRow(localization[L10n.AboutLabelSdk], HostContract.SdkVersion.ToString(), IsMonospace: true),
            new AboutDetailRow(localization[L10n.AboutLabelRuntime], RuntimeInformation.FrameworkDescription),
            new AboutDetailRow(localization[L10n.AboutLabelOs], RuntimeInformation.OSDescription)
        ];
    }

    public string ProductName { get; }
    public bool UseNoqaroBrandLockup { get; }
    public string VersionBadge { get; }
    public string CopyrightNotice { get; }
    public IReadOnlyList<AboutDetailRow> OverviewRows { get; }
    public string LicenseText { get; }
    public string NoticesText { get; }

    public string FormatDiagnosticSummary() =>
        string.Join(Environment.NewLine, OverviewRows.Select(r => $"{r.Label}: {r.Value}"));
}
