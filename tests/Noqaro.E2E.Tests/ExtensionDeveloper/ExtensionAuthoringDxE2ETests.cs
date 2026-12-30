using Microsoft.CodeAnalysis;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Runtime;
using Xunit;

namespace Noqaro.E2E.Tests.ExtensionDeveloper;

public sealed class ExtensionAuthoringDxE2ETests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"noqaro-dx-{Guid.NewGuid():N}");

    [Fact]
    public async Task ExtensionBuilder_EnforcesContractsViaCSharpCompiler_AndDetectsL10nDesync()
    {
        var ct = TestContext.Current.CancellationToken;
        const string badSource = """
            using Noqaro.Extensibility;

            namespace BadPlugin;

            public sealed class NotAView;

            [Extension("bad.plugin", L10n.Keys.ExtName, Publisher = "Acme", License = "MIT", Support = "support@acme.example")]
            public sealed class BadExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder)
                {
                    // C# generic constraint rejects NotAView (not a Control) at compile time
                    builder.AddViewTab<NotAView, NotAView>("dash", new() { Title = L10n.ExtName });
                    _ = L10n.MissingKey;
                }
            }
            """;

        var result = await ExtensionTestCompiler.CompileAsync(
            "BadPlugin",
            badSource,
            Path.Combine(_tempDir, "bad"),
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en-US.ftl"] = "ext-name = Bad Plugin"
            },
            ct: ct);

        Assert.False(result.Succeeded);
        var errors = result.CompilationDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Contains(errors, d => d.Id == "CS0311"); // Generic constraint violation on Control
        Assert.Contains(errors, d => d.Id == "CS0117"); // Missing strongly-typed L10n key
    }

    [Fact]
    public async Task Extension_WithStronglyTypedL10nComplianceMetadataAndTerms_CompilesAndPacksCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        const string validSource = """
            using System.Threading;
            using System.Threading.Tasks;
            using Avalonia.Controls;
            using CommunityToolkit.Mvvm.Input;
            using Microsoft.Extensions.Options;
            using Noqaro.Extensibility;
            using Zio.FileSystems;

            namespace GoodPlugin;

            public sealed class AcmeOptions
            {
                public string Greeting { get; set; } = "Hello";
            }

            [Extension(
                "acme.dx",
                L10n.Keys.ExtName,
                Publisher = "Acme",
                License = "MIT",
                Support = "https://acme.example/issues",
                HomepageUrl = "https://acme.example",
                ReadmePath = "README.md",
                TermsPath = "TERMS.md")]
            public sealed class GoodExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder)
                {
                    builder.AddSettingsOptions<AcmeOptions>("prefs");
                    builder.Commands.Add<PingCommands>(commands =>
                    {
                        commands.Add("ping", static c => c.PingCommand, new() { Title = L10n.CmdPing });
                    });
                    builder
                        .AddViewTab<AcmeHomeViewModel, AcmeHomeView>("home", new() { Title = L10n.TabHome, Icon = IntellijIcons.General.Home })
                        .AddToolWindow<AcmeInspectorViewModel, AcmeInspectorView>("inspector", new()
                        {
                            Title = L10n.TwInspector,
                            Location = ToolWindowLocation.Left,
                            Description = L10n.TwInspectorDescription
                        })
                        .AddFileSystem<MemoryFileSystemAsync>("acme", new() { DisplayName = L10n.FsAcme });
                }
            }

            public sealed partial class PingCommands(ILocalization loc, IWritableOptions<AcmeOptions> options)
            {
                [RelayCommand]
                private void Ping()
                {
                    _ = options.CurrentValue.Greeting;
                    _ = loc.GreetingMessage("World");
                }
            }

            public sealed class AcmeHomeViewModel : IViewTab
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }
            public sealed class AcmeHomeView : TextBlock { public AcmeHomeView() => Text = "Home"; }

            public sealed class AcmeInspectorViewModel : IToolWindow;
            public sealed class AcmeInspectorView : TextBlock { public AcmeInspectorView() => Text = "Inspector"; }
            """;

        var result = await ExtensionTestCompiler.CompileAsync(
            "GoodPlugin",
            validSource,
            Path.Combine(_tempDir, "good"),
            pack: true,
            version: "1.2.3",
            extraFiles: new Dictionary<string, string>
            {
                ["README.md"] = "# Acme DX",
                ["TERMS.md"] = "# Terms of Use\n\nNo telemetry collected.",
                ["locales/en-US.ftl"] = """
                    ext-name = Acme DX
                    cmd-ping = Ping
                    greeting-message = Hello, { $name }!
                    tab-home = Acme Home
                    tw-inspector = Acme Inspector
                        .description = Inspect live extension state
                    fs-acme = Acme FS
                    setting-greeting = Greeting
                    secret-api-key = API Key
                    """
            },
            ct: ct);

        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.CompilationDiagnostics));
        Assert.NotNull(result.PackagePath);
        Assert.True(File.Exists(result.PackagePath));

        var manifest = ExtensionPackageBuilder.ReadManifestFromDirectory(Path.Combine(_tempDir, "good"));
        Assert.Equal(new Extensibility.ExtensionId("acme.dx"), manifest.Id);
        Assert.Equal("1.2.3", manifest.Version);
        Assert.Equal("Acme", manifest.Publisher);
        Assert.Equal("MIT", manifest.License);
        Assert.Equal("https://acme.example/issues", manifest.Support);
        Assert.Equal("https://acme.example", manifest.HomepageUrl);
        Assert.Equal("README.md", manifest.ReadmeRelativePath);
        Assert.Equal("TERMS.md", manifest.TermsRelativePath);
    }

    [Fact]
    public async Task ExtensionPacker_RejectsMissingComplianceMetadataAndMissingDeclaredTermsFile()
    {
        var ct = TestContext.Current.CancellationToken;
        const string missingComplianceSource = """
            using Noqaro.Extensibility;

            namespace IncompletePlugin;

            [Extension("acme.incomplete", L10n.Keys.ExtName, Publisher = "Acme")]
            public sealed class IncompleteExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder) { }
            }
            """;

        await Assert.ThrowsAsync<InvalidDataException>(() => ExtensionTestCompiler.CompileAsync(
            "IncompletePlugin",
            missingComplianceSource,
            Path.Combine(_tempDir, "incomplete"),
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en.ftl"] = "ext-name = Incomplete"
            },
            ct: ct));

        var invalidCompliance = ExtensionArchivePacker.Prepare(Path.Combine(_tempDir, "incomplete"));
        var diag1 = Assert.IsType<ExtensionLayoutInvalid>(invalidCompliance.Value);
        Assert.Contains(diag1.Diagnostics, d => d.Code == "NQSDK2004" && d.Message.Contains("License", StringComparison.Ordinal));
        Assert.Contains(diag1.Diagnostics, d => d.Code == "NQSDK2004" && d.Message.Contains("Support", StringComparison.Ordinal));

        const string missingTermsSource = """
            using Noqaro.Extensibility;

            namespace MissingTermsPlugin;

            [Extension(
                "acme.missing-terms",
                L10n.Keys.ExtName,
                Publisher = "Acme",
                License = "MIT",
                Support = "support@acme.example",
                TermsPath = "TERMS.md")]
            public sealed class MissingTermsExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder) { }
            }
            """;

        await Assert.ThrowsAsync<InvalidDataException>(() => ExtensionTestCompiler.CompileAsync(
            "MissingTermsPlugin",
            missingTermsSource,
            Path.Combine(_tempDir, "missing-terms"),
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en.ftl"] = "ext-name = Missing Terms"
            },
            ct: ct));

        var invalidTerms = ExtensionArchivePacker.Prepare(Path.Combine(_tempDir, "missing-terms"));
        var diag2 = Assert.IsType<ExtensionLayoutInvalid>(invalidTerms.Value);
        Assert.Contains(diag2.Diagnostics, d => d.Code == "NQSDK2005" && d.Message.Contains("TERMS.md", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExtensionPacker_ExtractsDependenciesRecommendationsSvgIconChangelogRid_AndWarnsOnSingleNativeRid()
    {
        var ct = TestContext.Current.CancellationToken;
        const string source = """
            using Noqaro.Extensibility;

            namespace MarketplacePlugin;

            [Extension(
                "acme.market",
                L10n.Keys.ExtName,
                Description = L10n.Keys.ExtDesc,
                Publisher = "Acme",
                License = "MIT",
                Support = "https://acme.example/support",
                IconPath = "icon.svg",
                ReadmePath = "README.md",
                ChangelogPath = "CHANGELOG.md")]
            [ExtensionDependency("acme.core", L10n.Keys.DepCore)]
            [ExtensionRecommendation("acme.mermaid", L10n.Keys.RecMermaid)]
            public sealed class MarketExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder) { }
            }
            """;

        var outDir = Path.Combine(_tempDir, "market-win");
        var result = await ExtensionTestCompiler.CompileAsync(
            "MarketplacePlugin",
            source,
            outDir,
            pack: true,
            version: "2.1.0",
            runtimeIdentifier: "win-x64",
            extraFiles: new Dictionary<string, string>
            {
                ["icon.svg"] = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16"><circle cx="8" cy="8" r="6" fill="#4C9AFF"/></svg>""",
                ["README.md"] = "# Market",
                ["CHANGELOG.md"] = "## 2.1.0\n- Added marketplace support",
                ["locales/en.ftl"] = """
                    ext-name = Acme Market
                    ext-desc = Marketplace sample
                    dep-core = Needs Acme Core RPC
                    rec-mermaid = Renders Mermaid diagrams
                    """
            },
            ct: ct);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.PackagePath);
        Assert.EndsWith("acme.market-2.1.0-win-x64.noqaro-ext", result.PackagePath!, StringComparison.Ordinal);

        var manifest = ExtensionPackageBuilder.ReadManifestFromDirectory(outDir);
        Assert.Equal("win-x64", manifest.RuntimeIdentifier);
        Assert.Equal("icon.svg", manifest.IconRelativePath);
        Assert.Equal("CHANGELOG.md", manifest.ChangelogRelativePath);
        var dep = Assert.Single(manifest.Dependencies);
        Assert.Equal(new Extensibility.ExtensionId("acme.core"), dep.Id);
        Assert.Equal("acme.market/dep-core", dep.Reason.ToString());
        var rec = Assert.Single(manifest.Recommendations);
        Assert.Equal(new Extensibility.ExtensionId("acme.mermaid"), rec.Id);
        Assert.Equal("acme.market/rec-mermaid", rec.Reason.ToString());

        // Single-platform native asset without RuntimeIdentifier produces NQSDK2006 warning
        var singleNativeDir = Path.Combine(outDir, "runtimes", "win-x64", "native");
        Directory.CreateDirectory(singleNativeDir);
        await File.WriteAllTextAsync(Path.Combine(singleNativeDir, "custom_native.dll"), "stub", ct);

        var universalPrep = ExtensionArchivePacker.Prepare(outDir, runtimeIdentifier: null);
        var prepared = Assert.IsType<ExtensionLayoutPrepared>(universalPrep.Value).Layout;
        Assert.Contains(prepared.Warnings, w => w.Code == "NQSDK2006" && w.Message.Contains("win-x64", StringComparison.Ordinal));

        // Self-dependency and raster-in-SVG icon are rejected with NQSDK2004 / NQSDK2005
        const string badRelSource = """
            using Noqaro.Extensibility;

            namespace BadRelPlugin;

            [Extension(
                "acme.selfdep",
                L10n.Keys.ExtName,
                Publisher = "Acme",
                License = "MIT",
                Support = "https://acme.example/support",
                IconPath = "bad.svg")]
            [ExtensionDependency("acme.selfdep", L10n.Keys.ExtName)]
            public sealed class SelfDepExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder) { }
            }
            """;

        var badDir = Path.Combine(_tempDir, "bad-rel");
        await Assert.ThrowsAsync<InvalidDataException>(() => ExtensionTestCompiler.CompileAsync(
            "BadRelPlugin",
            badRelSource,
            badDir,
            extraFiles: new Dictionary<string, string>
            {
                ["bad.svg"] = """<svg xmlns="http://www.w3.org/2000/svg"><image href="data:image/png;base64,AAAA"/></svg>""",
                ["locales/en.ftl"] = "ext-name = Self Dep"
            },
            ct: ct));

        var badPrep = ExtensionArchivePacker.Prepare(badDir);
        var badDiags = Assert.IsType<ExtensionLayoutInvalid>(badPrep.Value).Diagnostics;
        Assert.Contains(badDiags, d => d.Code == "NQSDK2004" && d.Message.Contains("itself", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }
}
