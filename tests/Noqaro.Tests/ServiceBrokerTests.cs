using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Jewel.Icons;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Features.Diagnostics;
using Noqaro.Workbench.Localization;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Localization;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Shell.Windowing;
using PolyType;
using R3;
using StreamJsonRpc;
using Xunit;

namespace Noqaro.Tests;

[GenerateShape]
public sealed partial record ServerReportDto(string Project, int Warnings, string ProducerOnlySecret);

[GenerateShape]
public sealed partial record ConsumerReportDto(string Project, int Warnings);

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface ITestMathServerRpc
{
    [Description("Adds two 32-bit integers.")]
    Task<int> AddAsync([Description("First addend.")] int a, int b = 5, CancellationToken ct = default);

    [Description("Fetches the server report.")]
    Task<ServerReportDto?> GetReportAsync(string project, CancellationToken ct = default);

    [Description("Streams multiples of 10.")]
    IAsyncEnumerable<int> StreamSequenceAsync(int count, CancellationToken ct = default);

    [Description("Streams indefinitely until canceled.")]
    IAsyncEnumerable<int> WatchForeverAsync(CancellationToken ct = default);

    ValueTask ResetAsync(CancellationToken ct = default);
}

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface ITestMathClientRpc
{
    Task<int> AddAsync(int a, int b = 5, CancellationToken ct = default);
    Task<ConsumerReportDto?> GetReportAsync(string project, CancellationToken ct = default);
    IAsyncEnumerable<int> StreamSequenceAsync(int count, CancellationToken ct = default);
    ValueTask ResetAsync(CancellationToken ct = default);
}

#pragma warning disable StreamJsonRpc0008
[JsonRpcContract, GenerateShape]
public partial interface IMissingMethodShapesRpc
{
    Task<int> PingAsync(CancellationToken ct = default);
}
#pragma warning restore StreamJsonRpc0008

public sealed class ServiceBrokerTests
{
    private static readonly ExtensionId MathOwner = new("acme.math");
    private static readonly BrokeredServiceId MathServiceId = new("acme.math/calc");

    private sealed class TestMathServer : ITestMathServerRpc, IDisposable
    {
        public bool WasDisposed { get; private set; }
        public int ResetCount { get; private set; }

        public Task<int> AddAsync(int a, int b = 5, CancellationToken ct = default) =>
            Task.FromResult(a + b);

        public Task<ServerReportDto?> GetReportAsync(string project, CancellationToken ct = default) =>
            Task.FromResult<ServerReportDto?>(
                string.IsNullOrEmpty(project) ? null : new ServerReportDto(project, 2, "internal-only"));

        public async IAsyncEnumerable<int> StreamSequenceAsync(
            int count,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            for (var i = 1; i <= count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return i * 10;
            }
        }

        public async IAsyncEnumerable<int> WatchForeverAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return 1;
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }

        public ValueTask ResetAsync(CancellationToken ct = default)
        {
            ResetCount++;
            return ValueTask.CompletedTask;
        }

        public void Dispose() => WasDisposed = true;
    }

    private sealed class MissingMethodShapesImpl : IMissingMethodShapesRpc
    {
        public Task<int> PingAsync(CancellationToken ct = default) => Task.FromResult(1);
    }

    [Fact]
    public async Task RentAsync_SameAlcSameContract_ShortCircuitsDirectlyWithoutDisposingSingleton()
    {
        var ct = TestContext.Current.CancellationToken;
        using var broker = new WorkbenchServiceBroker();
        var server = new TestMathServer();
        var moniker = new ServiceMoniker(MathServiceId, new Version(1, 0));
        broker.Register<ITestMathServerRpc, TestMathServer>(MathOwner, moniker, server);

        var rentResult = await broker.RentAsync<ITestMathServerRpc>(moniker, ct);
        var rented = Assert.IsType<ServiceRented<ITestMathServerRpc>>(rentResult.Value);
        await using (var lease = rented.Lease)
        {
            Assert.Same(server, lease.Client);
            Assert.Equal(7, await lease.Client.AddAsync(3, 4, ct));
        }

        Assert.False(server.WasDisposed);
    }

    [Fact]
    public async Task RentAsync_MultiMajorVersionsOnSameServiceId_CoexistAndRouteByMajorVersion()
    {
        var ct = TestContext.Current.CancellationToken;
        using var broker = new WorkbenchServiceBroker { ForceRpcPipe = true };

        var v1Server = new TestMathServer();
        var v2Server = new TestMathServer();

        broker.Register<ITestMathServerRpc, TestMathServer>(
            MathOwner,
            new ServiceMoniker(MathServiceId, new Version(1, 2)),
            v1Server);
        broker.Register<ITestMathServerRpc, TestMathServer>(
            MathOwner,
            new ServiceMoniker(MathServiceId, new Version(2, 0)),
            v2Server);

        // Duplicate registration on the same major version is rejected
        Assert.Throws<InvalidOperationException>(() =>
            broker.Register<ITestMathServerRpc, TestMathServer>(
                MathOwner,
                new ServiceMoniker(MathServiceId, new Version(1, 5)),
                new TestMathServer()));

        Assert.Equal(2, broker.GetServices().Count);

        // v1.0 client routes to v1.2 server
        var v1Rent = Assert.IsType<ServiceRented<ITestMathClientRpc>>(
            (await broker.RentAsync<ITestMathClientRpc>(new ServiceMoniker(MathServiceId, new Version(1, 0)), ct)).Value);
        await using (var lease1 = v1Rent.Lease)
            await lease1.Client.ResetAsync(ct);
        Assert.Equal(1, v1Server.ResetCount);
        Assert.Equal(0, v2Server.ResetCount);

        // v2.0 client routes to v2.0 server
        var v2Rent = Assert.IsType<ServiceRented<ITestMathClientRpc>>(
            (await broker.RentAsync<ITestMathClientRpc>(new ServiceMoniker(MathServiceId, new Version(2, 0)), ct)).Value);
        await using (var lease2 = v2Rent.Lease)
            await lease2.Client.ResetAsync(ct);
        Assert.Equal(1, v1Server.ResetCount);
        Assert.Equal(1, v2Server.ResetCount);

        // Unversioned client routes to highest version (v2.0)
        var latestRent = Assert.IsType<ServiceRented<ITestMathClientRpc>>(
            (await broker.RentAsync<ITestMathClientRpc>(new ServiceMoniker(MathServiceId), ct)).Value);
        await using (var leaseLatest = latestRent.Lease)
            await leaseLatest.Client.ResetAsync(ct);
        Assert.Equal(2, v2Server.ResetCount);

        // Higher minor within v1 (1.5 > 1.2) reports 1.2 as incompatible; unknown major 3.0 reports 2.0
        var incompV1 = Assert.IsType<ServiceVersionIncompatible>(
            (await broker.RentAsync<ITestMathClientRpc>(new ServiceMoniker(MathServiceId, new Version(1, 5)), ct)).Value);
        Assert.Equal(new Version(1, 2), incompV1.Offered);

        var incompV3 = Assert.IsType<ServiceVersionIncompatible>(
            (await broker.RentAsync<ITestMathClientRpc>(new ServiceMoniker(MathServiceId, new Version(3, 0)), ct)).Value);
        Assert.Equal(new Version(2, 0), incompV3.Offered);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RentAsync_CrossPipeRpc_SupportsSubsetDtosAndAsyncEnumerableStreams(bool debugJson)
    {
        var ct = TestContext.Current.CancellationToken;
        using var broker = new WorkbenchServiceBroker(inspectPayloadsAsJson: () => debugJson)
        {
            ForceRpcPipe = true
        };

        var server = new TestMathServer();
        broker.Register<ITestMathServerRpc, TestMathServer>(
            MathOwner,
            new ServiceMoniker(MathServiceId, new Version(1, 2)),
            server);

        var rentResult = await broker.RentAsync<ITestMathClientRpc>(new ServiceMoniker(MathServiceId, new Version(1, 0)), ct);
        var rented = Assert.IsType<ServiceRented<ITestMathClientRpc>>(rentResult.Value);
        await using var lease = rented.Lease;

        Assert.Equal(42, await lease.Client.AddAsync(19, 23, ct));

        var report = await lease.Client.GetReportAsync("Noqaro", ct);
        Assert.Equal(new ConsumerReportDto("Noqaro", 2), report);

        var streamed = new List<int>();
        await foreach (var item in lease.Client.StreamSequenceAsync(4, ct))
            streamed.Add(item);
        Assert.Equal([10, 20, 30, 40], streamed);

        await lease.Client.ResetAsync(ct);
        Assert.Equal(1, server.ResetCount);

        Assert.IsType<ServiceVersionIncompatible>((await broker.RentAsync<ITestMathClientRpc>(new ServiceMoniker(MathServiceId, new Version(2, 0)), ct)).Value);
        Assert.IsType<ServiceVersionIncompatible>((await broker.RentAsync<ITestMathClientRpc>(new ServiceMoniker(MathServiceId, new Version(1, 5)), ct)).Value);
        Assert.IsType<ServiceUnavailable>((await broker.RentAsync<ITestMathClientRpc>(new ServiceMoniker("acme.math/missing"), ct)).Value);
    }

    [Fact]
    public async Task Introspection_OpenRpcExport_CSharpGeneration_And_DynamicJsonRpcPipe_WorkEndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        using var broker = new WorkbenchServiceBroker();
        var server = new TestMathServer();
        var moniker = new ServiceMoniker(MathServiceId, new Version(1, 2));
        broker.Register<ITestMathServerRpc, TestMathServer>(MathOwner, moniker, server, description: "Math RPC service");

        var services = broker.GetServices();
        var svc = Assert.Single(services);
        Assert.Equal(MathServiceId, svc.Id);
        Assert.Equal(MathOwner, svc.Owner);
        Assert.Equal(new Version(1, 2), svc.Version);
        Assert.Equal("Math RPC service", svc.Description);
        Assert.Equal(5, svc.Methods.Length);

        var addMethod = Assert.Single(svc.Methods, static m => m.Name == "AddAsync");
        Assert.Equal(BrokeredMethodKind.Call, addMethod.Kind);
        Assert.Equal("Adds two 32-bit integers.", addMethod.Description);
        Assert.Equal(2, addMethod.Parameters.Length);
        Assert.Equal("First addend.", addMethod.Parameters[0].Description);
        Assert.True(addMethod.Parameters[0].IsRequired);
        Assert.False(addMethod.Parameters[1].IsRequired);
        Assert.Equal(5, addMethod.Parameters[1].DefaultValue!.GetValue<int>());

        var streamMethod = Assert.Single(svc.Methods, static m => m.Name == "StreamSequenceAsync");
        Assert.Equal(BrokeredMethodKind.Stream, streamMethod.Kind);
        Assert.Equal("int", streamMethod.ReturnTypeDisplayName);

        var resetMethod = Assert.Single(svc.Methods, static m => m.Name == "ResetAsync");
        Assert.Equal(BrokeredMethodKind.Void, resetMethod.Kind);

        var openRpc = broker.ExportOpenRpcDocument(MathServiceId);
        Assert.NotNull(openRpc);
        Assert.Equal("1.3.2", openRpc!["openrpc"]?.GetValue<string>());
        Assert.Equal("acme.math/calc", openRpc["info"]?["title"]?.GetValue<string>());
        Assert.Equal("1.2", openRpc["info"]?["version"]?.GetValue<string>());
        Assert.NotNull(openRpc["$defs"]?["ServerReportDto"]);

        var csharp = broker.GenerateCSharpContractSource(MathServiceId);
        Assert.NotNull(csharp);
        Assert.Contains("public sealed partial record ServerReportDto", csharp!, StringComparison.Ordinal);
        Assert.Contains("public partial interface ITestMathServerRpc", csharp, StringComparison.Ordinal);
        Assert.Contains("IAsyncEnumerable<int> StreamSequenceAsync(int count, CancellationToken ct = default);", csharp, StringComparison.Ordinal);

        // Dynamic JSON-RPC pipe invocation without compile-time contract type
        var jsonRent = await broker.RentJsonRpcAsync(new ServiceMoniker(MathServiceId, new Version(1, 0)), ct);
        var rentedJson = Assert.IsType<ServiceRented<JsonRpc>>(jsonRent.Value);
        await using var jsonLease = rentedJson.Lease;

        var addArgs = BrokeredContractIntrospector.BindJsonArguments(addMethod, """{ "a": 37 }""");
        var sumElement = await jsonLease.Client.InvokeWithCancellationAsync<JsonElement>("AddAsync", addArgs, ct);
        Assert.Equal(42, sumElement.GetInt32());

        var reportArgs = BrokeredContractIntrospector.BindJsonArguments(
            Assert.Single(svc.Methods, static m => m.Name == "GetReportAsync"),
            """{ "project": "Noqaro" }""");
        var reportElement = await jsonLease.Client.InvokeWithCancellationAsync<JsonElement>("GetReportAsync", reportArgs, ct);
        Assert.Equal("Noqaro", reportElement.GetProperty("Project").GetString());
        Assert.Equal(2, reportElement.GetProperty("Warnings").GetInt32());

        var streamArgs = BrokeredContractIntrospector.BindJsonArguments(streamMethod, """{ "count": 3 }""");
        var jsonStream = await jsonLease.Client.InvokeWithCancellationAsync<IAsyncEnumerable<JsonElement>>(
            "StreamSequenceAsync",
            streamArgs,
            ct);
        var streamedNumbers = new List<int>();
        await foreach (var elem in jsonStream.WithCancellation(ct))
            streamedNumbers.Add(elem.GetInt32());
        Assert.Equal([10, 20, 30], streamedNumbers);
    }

    [Fact]
    public void RegistrationValidation_RejectsCrossOwnerSpoofing_And_MissingMethodShapes()
    {
        using var broker = new WorkbenchServiceBroker();
        Assert.Throws<InvalidOperationException>(() =>
            broker.Register<ITestMathServerRpc, TestMathServer>(
                new ExtensionId("acme.impostor"),
                new ServiceMoniker(MathServiceId),
                new TestMathServer()));

        var builder = new ExtensionBuilder(MathOwner, new ServiceCollection());
        var ex = Assert.Throws<InvalidOperationException>(() =>
            builder.AddBrokeredService<IMissingMethodShapesRpc, MissingMethodShapesImpl>("broken"));
        Assert.Contains("IncludeMethods = MethodShapeFlags.PublicInstance", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnregisterOwner_RemovesServicesFromBroker()
    {
        var ct = TestContext.Current.CancellationToken;
        using var broker = new WorkbenchServiceBroker();
        broker.Register<ITestMathServerRpc, TestMathServer>(MathOwner, new ServiceMoniker(MathServiceId), new TestMathServer());

        Assert.Equal(1, broker.RegisteredServiceCount);
        broker.UnregisterOwner(MathOwner);
        Assert.Equal(0, broker.RegisteredServiceCount);
        Assert.Empty(broker.GetServices());
        Assert.IsType<ServiceUnavailable>((await broker.RentAsync<ITestMathServerRpc>(new ServiceMoniker(MathServiceId), ct)).Value);
    }

    [Fact]
    public async Task ServicesViewModel_Grouping_KindFilter_ServiceOverview_FormSync_And_ForcePipe_WorkEndToEnd()
    {
        using var broker = new WorkbenchServiceBroker();
        var server = new TestMathServer();
        broker.Register<ITestMathServerRpc, TestMathServer>(
            MathOwner,
            new ServiceMoniker(MathServiceId, new Version(1, 2)),
            server,
            description: "Math RPC service");

        using var l10n = new LocalizationService(
            new FixedLocaleSettings(),
            AppearanceSettings.Language,
            NullLogger<LocalizationService>.Instance);
        l10n.Initialize();
        l10n.MountResources(
            Noqaro.Workbench.Primitives.HostContract.WorkbenchOwner,
            WorkbenchLocales.LoadEmbeddedFtlMap(Noqaro.Tests.Common.TestProduct.Default));

        using var vm = new ServicesViewModel(broker, new ImmediateUiDispatcher(), l10n);

        // Flat tree by default; Stream method uses Lightning icon while Call/Void use Method icon
        var svcNode = Assert.Single(vm.RootNodes);
        Assert.Equal("acme.math/calc", svcNode.Name);
        Assert.Equal("1.2", svcNode.TrailingText);
        Assert.Equal(AllIconsKeys.Nodes.Services, svcNode.IconKey);
        Assert.Contains(svcNode.Children, static m => m.Name == "StreamSequenceAsync" && m.IconKey == AllIconsKeys.Actions.Lightning);
        Assert.Contains(svcNode.Children, static m => m.Name == "AddAsync" && m.IconKey == AllIconsKeys.Nodes.Method);

        // Group by owner toggle
        vm.IsGroupedByOwner = true;
        var ownerNode = Assert.Single(vm.RootNodes);
        Assert.Equal("acme.math", ownerNode.Name);
        Assert.Equal(AllIconsKeys.Nodes.Plugin, ownerNode.IconKey);
        var groupedSvcNode = Assert.Single(ownerNode.Children);
        Assert.Equal("calc", groupedSvcNode.Name);

        // Selecting Service node displays concise Service Overview instead of hijacking to a method
        vm.SelectedNode = groupedSvcNode;
        Assert.True(vm.IsServiceOverviewView);
        Assert.False(vm.HasActiveMethod);
        Assert.Equal(5, vm.ServiceOverviewMethods.Count);
        Assert.Equal("Math RPC service", vm.DocSummaryText);

        // Clicking an entry in Service Overview jumps to that method
        var resetEntry = Assert.Single(vm.ServiceOverviewMethods, static e => e.Name == "ResetAsync");
        vm.SelectOverviewMethodCommand.Execute(resetEntry);
        Assert.True(vm.IsMethodInvokeView);
        Assert.Equal("ResetAsync", vm.ActiveMethod?.Name);
        Assert.False(vm.HasActiveParameters);

        await vm.InvokeCommand.ExecuteAsync(null);
        Assert.Equal(ServiceRunStatus.Ok, vm.RunStatus);
        Assert.True(vm.ShowVoidSuccessHint);
        Assert.Equal(1, server.ResetCount);

        // Kind filter + ClearFilters
        vm.SelectKindFilter(BrokeredMethodKind.Stream);
        Assert.True(vm.HasActiveFilters);
        Assert.Equal(BrokeredMethodKind.Stream, vm.ActiveMethod?.Kind);
        vm.ClearFiltersCommand.Execute(null);
        Assert.False(vm.HasActiveFilters);

        // Documentation introspection: parameter descriptions + return DTO members + service footer
        vm.IsGroupedByOwner = false;
        var reportNode = Assert.Single(vm.RootNodes[0].Children, static m => m.Name == "GetReportAsync");
        vm.SelectedNode = reportNode;
        Assert.Equal("Fetches the server report.", vm.DocSummaryText);
        Assert.Equal("ServerReportDto?", vm.DocReturnTypeText);
        Assert.Equal(["Project", "Warnings", "ProducerOnlySecret"], vm.DocReturnMembers.Select(static m => m.Name).ToArray());
        Assert.Equal("Math RPC service", vm.ActiveServiceDescription);

        // Form <-> JSON bidirectional sync and invocation
        var addNode = Assert.Single(vm.RootNodes[0].Children, static m => m.Name == "AddAsync");
        vm.SelectedNode = addNode;
        Assert.True(vm.HasActiveParameters);
        Assert.Equal("First addend.", vm.DocParameters[0].Description);
        vm.SetFormInputModeCommand.Execute(null);
        Assert.True(vm.IsFormInputMode);
        Assert.Equal(2, vm.ParameterFields.Count);

        vm.ParameterFields[0].TextValue = "17";
        vm.ParameterFields[1].TextValue = "25";
        await vm.InvokeCommand.ExecuteAsync(null);
        Assert.Equal(ServiceRunStatus.Ok, vm.RunStatus);
        Assert.Equal("42", vm.ResponseEditorSession.Current.Text.ToString().Trim());

        // Live streaming Stop button (InvokeCancelCommand) stays enabled while InvokeCommand is running and cancels cleanly
        var watchNode = Assert.Single(vm.RootNodes[0].Children, static m => m.Name == "WatchForeverAsync");
        vm.SelectedNode = watchNode;
        var runningStreamTask = vm.InvokeCommand.ExecuteAsync(null);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (vm.RunStatus != ServiceRunStatus.Streaming && DateTime.UtcNow < deadline)
            await Task.Delay(15, TestContext.Current.CancellationToken);

        Assert.True(vm.IsRunning);
        Assert.True(vm.ShowStopButton);
        Assert.True(vm.InvokeCancelCommand.CanExecute(null));

        vm.InvokeCancelCommand.Execute(null);
        await runningStreamTask;

        Assert.False(vm.IsRunning);
        Assert.Equal(ServiceRunStatus.Canceled, vm.RunStatus);

        // ForceRpcPipe syncs with broker
        Assert.False(broker.ForceRpcPipe);
        vm.ForceRpcPipe = true;
        Assert.True(broker.ForceRpcPipe);
        Assert.True(vm.ShowPipeBadge);
    }

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
        public void Post(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());
        public Task InvokeAsync(Func<Task> func) => func();
        public Task<T> InvokeAsync<T>(Func<Task<T>> func) => func();
    }

    private sealed class FixedLocaleSettings : ISettings
    {
        private readonly ReactiveProperty<LocalePreference> _lang = new(new LocalePreference("en"));
        public T Get<T>(Setting<T> setting) where T : notnull =>
            Equals(setting, AppearanceSettings.Language) ? (T)(object)_lang.CurrentValue : setting.DefaultValue;
        public Task SetAsync<T>(Setting<T> setting, T value, CancellationToken cancellationToken = default) where T : notnull =>
            Task.CompletedTask;
        public Task ResetAsync<T>(Setting<T> setting, CancellationToken cancellationToken = default) where T : notnull =>
            Task.CompletedTask;
        public ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull =>
            Equals(setting, AppearanceSettings.Language)
                ? (ReadOnlyReactiveProperty<T>)(object)_lang
                : new ReactiveProperty<T>(setting.DefaultValue);
    }
}
