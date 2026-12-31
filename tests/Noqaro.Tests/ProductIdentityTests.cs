using Noqaro.Kernel.Activation;
using System.Text.RegularExpressions;

using Noqaro.Tests.Common;
using Noqaro.Workbench.Features.Localization;
using Xunit;

namespace Noqaro.Tests;

public sealed partial class ProductIdentityTests
{
    [Fact]
    public void CustomProductIdentity_DerivesIsolatedOsAndStorageIdentifiers()
    {
        var acme = new ProductIdentity(
            Slug: "acme-studio",
            DisplayName: "Acme Studio",
            UriScheme: "acmestudio",
            WorkspaceFileExtension: ".acme-ws",
            CopyrightNotice: "Copyright © 2026 Acme Corp.",
            LicenseIdentifier: "MIT");

        Assert.Equal("acme-studio", acme.Slug);
        Assert.Equal("Acme Studio", acme.DisplayName);
        Assert.Equal("Acme Studio Workbench", acme.WorkbenchDisplayName);
        Assert.Equal("Acme Studio", acme.HostDisplayName);
        Assert.Equal("ACME_STUDIO_HOME", acme.HomeEnvironmentVariable);
        Assert.Equal("Acme Studio", acme.AppDataDirectoryName);
        Assert.Equal("Acme Studio", acme.ExecutableBaseName);
        Assert.Equal("acme-studio", acme.LogFilePrefix);

        Assert.NotEqual(TestProduct.Default.WindowsMutexPrefix, acme.WindowsMutexPrefix);
        Assert.NotEqual(TestProduct.Default.WindowsPipePrefix, acme.WindowsPipePrefix);
        Assert.NotEqual(TestProduct.Default.UnixInstanceFilePrefix, acme.UnixInstanceFilePrefix);
        Assert.NotEqual(TestProduct.Default.ExtensionPackageProgId, acme.ExtensionPackageProgId);
        Assert.NotEqual(TestProduct.Default.LinuxDesktopFileName, acme.LinuxDesktopFileName);
        Assert.NotEqual(TestProduct.Default.LinuxExtensionMimeType, acme.LinuxExtensionMimeType);
    }

    [Theory]
    [InlineData("", "Acme", "acme", ".acme-ws")]
    [InlineData("-bad", "Acme", "acme", ".acme-ws")]
    [InlineData("bad_slug", "Acme", "acme", ".acme-ws")]
    [InlineData("acme", " ", "acme", ".acme-ws")]
    [InlineData("acme", "Acme", "1bad", ".acme-ws")]
    [InlineData("acme", "Acme", "acme", "no-dot")]
    [InlineData("acme", "Acme", "acme", ".")]
    public void InvalidProductIdentity_ThrowsArgumentException(
        string slug,
        string displayName,
        string uriScheme,
        string workspaceExt)
    {
        Assert.Throws<ArgumentException>(() => new ProductIdentity(
            Slug: slug,
            DisplayName: displayName,
            UriScheme: uriScheme,
            WorkspaceFileExtension: workspaceExt,
            CopyrightNotice: "Copyright",
            LicenseIdentifier: "MIT"));
    }

    [Fact]
    public void AppUriParser_UsesProductUriScheme_AndKeepsUniversalExtensionPackageFormat()
    {
        var parsed = Noqaro.Kernel.Activation.UriParser.Parse("acmestudio://extensions/install?uri=file:/tmp/sample.noqaro-ext", "acmestudio");
        Assert.IsType<UriParsed>(parsed.Value);

        var wrongScheme = Noqaro.Kernel.Activation.UriParser.Parse("noqaro://extensions", "acmestudio");
        var rejected = Assert.IsType<UriParseRejected>(wrongScheme.Value);
        Assert.Contains("acmestudio", rejected.Reason, StringComparison.OrdinalIgnoreCase);

        var badRoute = Noqaro.Kernel.Activation.UriParser.Parse("acmestudio://extensions/unlink", "acmestudio");
        var routeRejected = Assert.IsType<UriParseRejected>(badRoute.Value);
        Assert.Contains("acmestudio://extensions/unlink", routeRejected.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("noqaro://", routeRejected.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WorkbenchLocales_InjectsCustomBrandTermsAcrossAllLocales()
    {
        var acme = new ProductIdentity(
            Slug: "acme-studio",
            DisplayName: "Acme Studio",
            UriScheme: "acmestudio",
            WorkspaceFileExtension: ".acme-ws",
            CopyrightNotice: "Copyright © 2026 Acme Corp.",
            LicenseIdentifier: "MIT");

        var ftlMap = WorkbenchLocales.LoadEmbeddedFtlMap(acme);
        Assert.NotEmpty(ftlMap);

        foreach (var (locale, content) in ftlMap)
        {
            Assert.Contains("-brand = Acme Studio", content, StringComparison.Ordinal);
            Assert.Contains("-uri-scheme = acmestudio", content, StringComparison.Ordinal);
            Assert.Contains("-ws-ext = .acme-ws", content, StringComparison.Ordinal);
            Assert.Contains($"-ext-pkg-ext = {HostContract.PackageFileExtension}", content, StringComparison.Ordinal);
            Assert.DoesNotContain("-brand = Noqaro", content, StringComparison.Ordinal);
            Assert.DoesNotContain(".noqaro-ws", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("noqaro://", content, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void SourceTree_ContainsNoHardcodedBrandLiteralsOutsideAllowedFiles()
    {
        var repoRoot = FindRepoRoot();
        string[] roots =
        [
            Path.Combine(repoRoot, "src", "Noqaro.Kernel"),
            Path.Combine(repoRoot, "src", "Noqaro.Workbench"),
        ];

        var violations = new List<string>();
        foreach (var root in roots)
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                    file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var ext = Path.GetExtension(file);
                if (ext is not (".cs" or ".axaml" or ".ftl"))
                    continue;

                var rel = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i].Trim();
                    if (line.StartsWith("//", StringComparison.Ordinal) ||
                        line.StartsWith("///", StringComparison.Ordinal) ||
                        line.StartsWith('#'))
                    {
                        continue;
                    }

                    if (ext == ".ftl")
                    {
                        if (line.Contains("Noqaro", StringComparison.OrdinalIgnoreCase))
                            violations.Add($"{rel}:{i + 1}: {line}");
                        continue;
                    }

                    if (HardcodedBrandPattern().IsMatch(line))
                        violations.Add($"{rel}:{i + 1}: {line}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Found hardcoded brand literals that should come from ProductIdentity:\n" + string.Join('\n', violations));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Noqaro.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing Noqaro.slnx.");
    }

    [GeneratedRegex(@"""[^""]*(?:noqaro://|\.noqaro-ws|NOQARO_HOME|Invalid Noqaro|restart Noqaro|Noqaro Vault|Noqaro Workbench|Noqaro \(Built-in\)|Noqaro Extension Package|URL:Noqaro|Noqaro URL Handler)[^""]*""|Title=""Noqaro""|Text=""Noqaro""", RegexOptions.IgnoreCase)]
    private static partial Regex HardcodedBrandPattern();
}
