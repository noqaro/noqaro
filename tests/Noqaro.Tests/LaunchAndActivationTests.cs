using System.Collections.Immutable;
using CsCheck;
using Noqaro.Extensibility;
using Noqaro.Workbench.Bootstrap;
using Noqaro.Workbench.Platform.Activation;
using Xunit;

namespace Noqaro.Tests;

public sealed class LaunchAndActivationTests
{
    private static readonly ProductIdentity Product = new(
        Slug: "noqaro",
        DisplayName: "Noqaro",
        UriScheme: "noqaro",
        WorkspaceFileExtension: ".noqaro-ws",
        CopyrightNotice: "Copyright © Noqaro",
        LicenseIdentifier: "Apache-2.0");

    [Fact]
    public void LaunchArgs_Parse_SeparatesPersistentHomeFromOneShotTargets()
    {
        var parsed = LaunchArgs.Parse(
        [
            "--home",
            "D:\\NoqaroDevHome",
            "--renderer-flag",
            "C:\\Packages\\acme.hello-1.0.0.noqaro-ext",
            "noqaro://extensions",
            "--",
            "--literal-file.txt"
        ]);

        Assert.Equal("D:\\NoqaroDevHome", parsed.HomePath);
        Assert.Equal(
            [
                "C:\\Packages\\acme.hello-1.0.0.noqaro-ext",
                "noqaro://extensions",
                "--literal-file.txt"
            ],
            parsed.Targets);
        Assert.Equal(["--home", "D:\\NoqaroDevHome"], parsed.ToRestartArgs());
    }

    [Fact]
    public void LaunchArgs_Parse_SupportsInlineEqualsHomeSyntax()
    {
        var parsed = LaunchArgs.Parse(["--home=/tmp/noqaro-dev", "/tmp/demo.noqaro-ext"]);

        Assert.Equal("/tmp/noqaro-dev", parsed.HomePath);
        Assert.Equal(["/tmp/demo.noqaro-ext"], parsed.Targets);
        Assert.Equal(["--home", "/tmp/noqaro-dev"], parsed.ToRestartArgs());
    }

    [Fact]
    public void LaunchArgs_ArbitraryCliTokens_RestartArgsPreserveHomeAndNeverReplayTargets()
    {
        var tokenGen = Gen.OneOf(
            Gen.Const("--home"),
            Gen.Const("--home=/tmp/custom-home"),
            Gen.Const("--unknown-switch"),
            Gen.Const("--"),
            Gen.Const("plugin.noqaro-ext"),
            Gen.Const("project.noqaro-ws"),
            Gen.Const("noqaro://extensions/install?uri=file:/mnt/c/plugin.noqaro-ext"),
            Gen.Const("notes.txt"),
            Gen.Const("   "));

        tokenGen.Array[0, 12].Sample(tokens =>
        {
            var initial = LaunchArgs.Parse(tokens);
            var restarted = LaunchArgs.Parse(initial.ToRestartArgs().AsSpan());

            Assert.Empty(restarted.Targets);
            Assert.Equal(initial.HomePath, restarted.HomePath);
        });
    }

    [Fact]
    public void WorkbenchStartup_ResolveExit_StripsExtensionInstallTargetOnApprovedRestart()
    {
        var options = new WorkbenchLaunchOptions { Product = Product };
        var launchArgs = LaunchArgs.Parse(["--home", "/tmp/dev-home", "/tmp/sample.noqaro-ext"]);

        var normalStartup = new WorkbenchStartup(options, "/tmp/dev-home", launchArgs);
        var normalExit = Assert.IsType<NormalExit>(normalStartup.ResolveExit(0).Value);
        Assert.Equal(0, normalExit.ExitCode);

        var restartStartup = new WorkbenchStartup(options, "/tmp/dev-home", launchArgs);
        Assert.Equal(["/tmp/sample.noqaro-ext"], restartStartup.InitialTargets);
        restartStartup.ApproveRestart();

        var restartExit = Assert.IsType<RestartExit>(restartStartup.ResolveExit(0).Value);
        Assert.Equal(["--home", "/tmp/dev-home"], restartExit.Args);
    }

    [Fact]
    public void ActivationTarget_Classify_ExhaustivelyDistinguishesAllSupportedInputs()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "noqaro-classify-test");
        var pkgPath = Path.Combine(tempRoot, "hello.noqaro-ext");
        var wsPath = Path.Combine(tempRoot, "demo.noqaro-ws");
        var docPath = Path.Combine(tempRoot, "readme.txt");
        var missingPath = Path.Combine(tempRoot, "missing.noqaro-ext");

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.GetFullPath(pkgPath),
            Path.GetFullPath(wsPath),
            Path.GetFullPath(docPath)
        };

        bool Exists(string path) => existing.Contains(path);

        var uriTarget = Assert.IsType<ActivationTarget.AppUri>(
            ActivationTarget.Classify("NOQARO://extensions", Product, Exists));
        Assert.Equal("NOQARO://extensions", uriTarget.RawUri);

        var pkgTarget = Assert.IsType<ActivationTarget.ExtensionPackage>(
            ActivationTarget.Classify(pkgPath, Product, Exists));
        Assert.Equal(ResourceUri.FromLocalPath(pkgPath), pkgTarget.PackageUri);

        var wsTarget = Assert.IsType<ActivationTarget.WorkspaceManifest>(
            ActivationTarget.Classify(wsPath, Product, Exists));
        Assert.Equal(ResourceUri.FromLocalPath(wsPath), wsTarget.ManifestUri);

        var docTarget = Assert.IsType<ActivationTarget.Document>(
            ActivationTarget.Classify(docPath, Product, Exists));
        Assert.Equal(ResourceUri.FromLocalPath(docPath), docTarget.FileUri);

        Assert.IsType<ActivationTarget.Ignored>(ActivationTarget.Classify(missingPath, Product, Exists));
        Assert.IsType<ActivationTarget.Ignored>(ActivationTarget.Classify("   ", Product, Exists));
    }

    [Fact]
    public void SingleInstanceActivationBridge_FrameCodec_RoundTripsFocusAndMultiTargetFrames()
    {
        var emptyBytes = SingleInstanceActivationBridge.EncodeTargetsFrame([]);
        Assert.Empty(emptyBytes);
        Assert.Same(ActivationMessage.FocusWindow.Instance, SingleInstanceActivationBridge.DecodeTargetsFrame(emptyBytes));

        ImmutableArray<string> targets = ["a.noqaro-ext", "b.txt", "noqaro://kb/noqaro.workbench/welcome"];
        var encoded = SingleInstanceActivationBridge.EncodeTargetsFrame(targets);
        var decoded = Assert.IsType<ActivationMessage.OpenTargets>(
            SingleInstanceActivationBridge.DecodeTargetsFrame(encoded));
        Assert.Equal(targets, decoded.Targets);

        Assert.Throws<ArgumentException>(() =>
            SingleInstanceActivationBridge.EncodeTargetsFrame(["bad\0target"]));
    }
}
