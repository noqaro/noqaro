using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Noqaro.E2E.Tests.Harness;
using Noqaro.Extensibility;
using Noqaro.Jewel.Controls;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.Diagnostics;
using Noqaro.Workbench.Shell.Windowing;
using Xunit;

namespace Noqaro.E2E.Tests.ExtensionDeveloper;

public sealed class CrossExtensionCompositionE2ETests : IDisposable
{
    private readonly string _sandboxRoot = Path.Combine(Path.GetTempPath(), $"noqaro-cross-{Guid.NewGuid():N}");

    [AvaloniaFact]
    public async Task CrossExtension_ServiceBrokerRpcAndStreams_WorkAcrossIsolatedAlcs_And_ServicesViewInspectsAndInvokesLive()
    {
        var ct = TestContext.Current.CancellationToken;
        var producerBuildDir = Path.Combine(_sandboxRoot, "build-producer");
        var consumerBuildDir = Path.Combine(_sandboxRoot, "build-consumer");

        const string producerSource = """
            using System;
            using System.Collections.Generic;
            using System.ComponentModel;
            using System.Runtime.CompilerServices;
            using System.Threading;
            using System.Threading.Tasks;
            using Microsoft.Extensions.DependencyInjection;
            using Noqaro.Extensibility;
            using PolyType;
            using StreamJsonRpc;

            namespace Acme.Producer;

            [GenerateShape]
            public sealed partial record BuildReport(string Project, int Warnings, string InternalNote);

            [GenerateShape]
            public sealed partial record PingResponse(string Reply);

            [JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
            public partial interface IProducerRpc
            {
                [Description("Returns the latest build report.")]
                Task<BuildReport> GetReportAsync(CancellationToken ct = default);

                [Description("Pings the producer extension.")]
                Task<PingResponse> PingAsync(string from, CancellationToken ct = default);

                IAsyncEnumerable<string> StreamStepsAsync(CancellationToken ct = default);
            }

            public sealed class ProducerRpcService(IServiceProvider services) : IProducerRpc
            {
                public Task<BuildReport> GetReportAsync(CancellationToken ct = default)
                {
                    var hostVaultType = Type.GetType("Noqaro.Workbench.Secrets.EnvelopeSecretVault, Noqaro.Workbench", throwOnError: true)!;
                    if (services.GetService(hostVaultType) is not null)
                        throw new InvalidOperationException("Host internal vault leaked into extension container.");

                    return Task.FromResult(new BuildReport("Noqaro", 0, "producer-only-field"));
                }

                public Task<PingResponse> PingAsync(string from, CancellationToken ct = default) =>
                    Task.FromResult(new PingResponse($"pong:{from}"));

                public async IAsyncEnumerable<string> StreamStepsAsync([EnumeratorCancellation] CancellationToken ct = default)
                {
                    yield return "compile";
                    await Task.Yield();
                    ct.ThrowIfCancellationRequested();
                    yield return "pack";
                }
            }

            [Noqaro.Extensibility.Extension("acme.producer", L10n.Keys.ExtName, Publisher = "Acme", License = "MIT", Support = "support@acme.example")]
            public sealed class ProducerExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder)
                {
                    builder.AddBrokeredService<IProducerRpc, ProducerRpcService>("rpc", new BrokeredServiceOptions
                    {
                        Version = new Version(1, 0),
                        Description = "Producer build diagnostics RPC"
                    });
                }
            }
            """;

        var producerCompiled = await ExtensionTestCompiler.CompileAsync(
            "Acme.Producer",
            producerSource,
            producerBuildDir,
            pack: true,
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en-US.ftl"] = "ext-name = Acme Producer"
            },
            ct: ct);
        Assert.True(producerCompiled.Succeeded, string.Join(Environment.NewLine, producerCompiled.CompilationDiagnostics));

        const string consumerSource = """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using CommunityToolkit.Mvvm.Input;
            using Noqaro.Extensibility;
            using PolyType;
            using StreamJsonRpc;
            using Zio;

            namespace Acme.Consumer;

            [GenerateShape]
            public sealed partial record ConsumerReport(string Project, int Warnings);

            [GenerateShape]
            public sealed partial record ConsumerPingResp(string Reply);

            [JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
            public partial interface IConsumerProducerClient
            {
                Task<ConsumerReport> GetReportAsync(CancellationToken ct = default);
                Task<ConsumerPingResp> PingAsync(string from, CancellationToken ct = default);
                IAsyncEnumerable<string> StreamStepsAsync(CancellationToken ct = default);
            }

            [Extension("acme.consumer", L10n.Keys.ExtName, Publisher = "Acme", License = "MIT", Support = "support@acme.example")]
            public sealed class ConsumerExtension : NoqaroExtension
            {
                public override void Configure(IExtensionApplicationBuilder builder)
                {
                    builder.AddBrokeredClient<IConsumerProducerClient>(new ServiceMoniker("acme.producer/rpc", new Version(1, 0)));
                    builder.Commands.Add<VerifyCrossCommands>(commands =>
                    {
                        commands.Add("verify-cross", static c => c.VerifyCrossCommand, new() { Title = L10n.ExtName });
                    });
                }
            }

            public sealed partial class VerifyCrossCommands(IConsumerProducerClient client, IExtensionInfo info)
            {
                [RelayCommand]
                private async Task VerifyCrossAsync(CancellationToken ct)
                {
                    var report = await client.GetReportAsync(ct);
                    var ping = await client.PingAsync("consumer", ct);
                    var steps = new List<string>();
                    await foreach (var step in client.StreamStepsAsync(ct))
                        steps.Add(step);

                    await info.Storage.Data.WriteAllTextAsync(
                        "/verify-result.txt",
                        $"{report.Project}:{report.Warnings}|{ping.Reply}|{string.Join(",", steps)}",
                        ct);
                }
            }
            """;

        var consumerCompiled = await ExtensionTestCompiler.CompileAsync(
            "Acme.Consumer",
            consumerSource,
            consumerBuildDir,
            pack: true,
            extraFiles: new Dictionary<string, string>
            {
                ["locales/en-US.ftl"] = "ext-name = Acme Consumer"
            },
            ct: ct);
        Assert.True(consumerCompiled.Succeeded, string.Join(Environment.NewLine, consumerCompiled.CompilationDiagnostics));

        var homeDir = Path.Combine(_sandboxRoot, "home");
        Assert.IsType<ExtensionStaged>((await NoqaroTestWorkbench.InstallPackageAsync(homeDir, producerCompiled.PackagePath!, ct)).Value);
        Assert.IsType<ExtensionStaged>((await NoqaroTestWorkbench.InstallPackageAsync(homeDir, consumerCompiled.PackagePath!, ct)).Value);

        await using var wb = await NoqaroTestWorkbench.StartAsync(_sandboxRoot, homeDir, showWindow: true, ct: ct);
        var commands = wb.Get<CommandService>();

        var result = await commands.ExecuteAsync(new CommandId("acme.consumer/verify-cross"), ct);
        Assert.IsType<CommandSucceeded>(result.Value);

        var resultPath = Path.Combine(homeDir, "data", "extensions", "acme.consumer", "verify-result.txt");
        Assert.True(File.Exists(resultPath));
        Assert.Equal("Noqaro:0|pong:consumer|compile,pack", await File.ReadAllTextAsync(resultPath, ct));

        // Open the built-in Services ViewTab and verify live introspection, C# / OpenRPC specs, and dynamic invocation
        var openServicesResult = await commands.ExecuteAsync(KnownWorkbenchIds.Commands.OpenServices, ct);
        Assert.IsType<CommandSucceeded>(openServicesResult.Value);
        wb.RunJobs();

        var servicesView = wb.Window.GetVisualDescendants().OfType<ServicesView>().FirstOrDefault();
        Assert.NotNull(servicesView);
        Assert.NotNull(servicesView!.FindDescendantOfType<TreeDataGrid>());

        var servicesVm = Assert.IsType<ServicesViewModel>(servicesView.DataContext);
        var producerNode = Assert.Single(servicesVm.RootNodes, static n => n.Name == "acme.producer/rpc");
        var pingNode = Assert.Single(producerNode.Children, static n => n.Name == "PingAsync");
        servicesVm.SelectedNode = pingNode;
        wb.RunJobs();

        var currentRope = servicesVm.RequestEditorSession.Document.Current.Text;
        var change = Noqaro.Workbench.Features.TextEditor.TextEditorSession.ComputeMinimalChangeSet(
            currentRope,
            Noqaro.Text.Rope.FromChars("""{ "from": "inspector" }"""));
        servicesVm.RequestEditorSession.Document.Edit(change);
        await servicesVm.InvokeCommand.ExecuteAsync(null);
        wb.RunJobs();

        Assert.Equal(ServiceRunStatus.Ok, servicesVm.RunStatus);
        var responseJson = servicesVm.ResponseEditorSession.Document.Current.Text.ToString();
        Assert.Contains("pong:inspector", responseJson, StringComparison.Ordinal);

        // Switch to C# contract mode and OpenRPC mode
        servicesVm.ModeIndex = 1;
        var csharpSpec = servicesVm.SpecEditorSession.Document.Current.Text.ToString();
        Assert.Contains("public partial interface IProducerRpc", csharpSpec, StringComparison.Ordinal);

        servicesVm.ModeIndex = 2;
        var openRpcSpec = servicesVm.SpecEditorSession.Document.Current.Text.ToString();
        Assert.Contains("\"openrpc\": \"1.3.2\"", openRpcSpec, StringComparison.Ordinal);
        Assert.Contains("\"acme.producer/rpc\"", openRpcSpec, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            try { Directory.Delete(_sandboxRoot, recursive: true); } catch { }
        }
    }
}
