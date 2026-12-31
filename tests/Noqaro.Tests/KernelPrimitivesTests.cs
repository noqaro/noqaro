using CsCheck;
using Noqaro.Extensibility;
using Noqaro.Tests.Common;
using R3;
using Xunit;

namespace Noqaro.Tests;

public sealed class KernelPrimitivesTests
{
    [Fact]
    public async Task SignalStream_ConcurrentEmitAndDispose_NeverThrowsOrDeadlocks()
    {
        var ct = TestContext.Current.CancellationToken;
        for (var round = 0; round < 48; round++)
        {
            var stream = new SignalStream<int>();
            var subscriberGate = new Lock();
            var received = 0;

            using var sub = stream.AsObservable().Subscribe(v =>
            {
                lock (subscriberGate)
                    received += v;
            });

            using var startGate = new ManualResetEventSlim(false);
            var emitters = Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
            {
                startGate.Wait(ct);
                for (var i = 0; i < 64; i++)
                    stream.Emit(1);
            }, ct)).ToArray();

            var disposer = Task.Run(() =>
            {
                startGate.Wait(ct);
                Thread.SpinWait(64);
                lock (subscriberGate)
                    stream.Dispose();
            }, ct);

            startGate.Set();
            await Task.WhenAll([.. emitters, disposer]);

            Assert.True(stream.IsDisposed);
            Assert.False(stream.Emit(1));
            Assert.True(received >= 0);
        }
    }

    [Fact]
    public async Task KernelHost_StartsHeadlessWithStrictDag_AndExecutesPhasedShutdownCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempHome = Path.Combine(Path.GetTempPath(), $"noqaro-kernel-dag-{Guid.NewGuid():N}");
        try
        {
            await using (var host = await KernelHost.StartAsync(
                tempHome,
                new KernelOptions(TestProduct.Default),
                ct))
            {
                Assert.Same(host.ExtensionRegistry, host.Extensions.Registry);
                Assert.NotNull(host.Knowledge);
                Assert.NotNull(host.UriRouter);
                Assert.NotNull(host.Secrets);
                Assert.NotNull(host.Accounts);
                Assert.NotNull(host.Workspaces);

                var ws = await host.Workspaces.CreateWorkspaceAsync("HeadlessDag", activate: true, ct);
                Assert.Equal(ws.Id, host.Workspaces.Current.Id);
            }
        }
        finally
        {
            if (Directory.Exists(tempHome))
            {
                try { Directory.Delete(tempHome, recursive: true); } catch { }
            }
        }
    }
    [Fact]
    public void Lifetime_TerminatesInLifoOrder_RunsLateCallbacksInline_AndPropagatesToChildren()
    {
        var order = new List<int>();
        var root = new LifetimeDefinition();
        root.Lifetime.OnTermination(() => order.Add(1));
        root.Lifetime.OnTermination(() => order.Add(2));

        var child = root.Lifetime.CreateChild();
        child.Lifetime.OnTermination(() => order.Add(3));

        Assert.False(root.Lifetime.IsTerminated);
        Assert.False(child.Lifetime.IsTerminated);

        root.Terminate();

        Assert.True(root.Lifetime.IsTerminated);
        Assert.True(child.Lifetime.IsTerminated);
        Assert.True(root.Lifetime.Token.IsCancellationRequested);
        Assert.Equal([3, 2, 1], order);

        var ranLate = false;
        root.Lifetime.OnTermination(() => ranLate = true);
        Assert.True(ranLate);
    }

    [Fact]
    public async Task AsyncLock_EnforcesMutualExclusion_SupportsCancellation_AndThrowsAfterDispose()
    {
        var ct = TestContext.Current.CancellationToken;
        var asyncLock = new AsyncLock();
        var activeCount = 0;
        var maxObserved = 0;

        var workers = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            using (await asyncLock.AcquireAsync(ct))
            {
                var current = Interlocked.Increment(ref activeCount);
                Interlocked.Exchange(ref maxObserved, Math.Max(Volatile.Read(ref maxObserved), current));
                await Task.Yield();
                Interlocked.Decrement(ref activeCount);
            }
        }, ct));

        await Task.WhenAll(workers);
        Assert.Equal(1, maxObserved);

        using (var held = await asyncLock.AcquireAsync(ct))
        {
            using var canceledCts = new CancellationTokenSource();
            var waiterTask = asyncLock.AcquireAsync(canceledCts.Token).AsTask();
            canceledCts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiterTask);
        }

        using (await asyncLock.AcquireAsync(ct))
        {
        }

        asyncLock.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => asyncLock.AcquireAsync(ct).AsTask());
    }

    [Fact]
    public void RingBuffer_MaintainsBoundedChronologicalWindow_UnderArbitraryPushes()
    {
        Gen.Select(Gen.Int[1, 16], Gen.Int[0, 100].Array[0, 80]).Sample((capacity, items) =>
        {
            var ring = new RingBuffer<int>(capacity);
            var expected = new Queue<int>();

            foreach (var item in items)
            {
                var didEvict = ring.Add(item, out var evicted);
                if (expected.Count == capacity)
                {
                    var expectedEvicted = expected.Dequeue();
                    Assert.True(didEvict);
                    Assert.Equal(expectedEvicted, evicted);
                }
                else
                {
                    Assert.False(didEvict);
                }

                expected.Enqueue(item);
                Assert.Equal(expected.Count, ring.Count);
                Assert.Equal(expected.ToArray(), ring.ToImmutableArray());
            }

            ring.Clear();
            Assert.Equal(0, ring.Count);
            Assert.Empty(ring.ToImmutableArray());
        }, iter: 150);
    }

    [Fact]
    public void DiagnosticService_EnforcesPerResourceAndPerSourceQuotas_AndClearsOwner()
    {
        using var diagnostics = new DiagnosticService();
        var ownerA = new ExtensionId("acme.linter");
        var ownerB = new ExtensionId("acme.security");
        var srcA = new DiagnosticSourceId("acme.linter/main");
        var srcB = new DiagnosticSourceId("acme.security/audit");
        var file = ResourceUri.File("/src/Program.cs");

        var oversizedBatch = Enumerable.Range(0, DiagnosticService.DefaultMaxDiagnosticsPerResource + 120)
            .Select(i => new Diagnostic($"L{i:D4}", DiagnosticSeverity.Warning, $"Issue {i}", file))
            .ToArray();

        diagnostics.Publish(srcA, file, [.. oversizedBatch]);
        Assert.Equal(DiagnosticService.DefaultMaxDiagnosticsPerResource, diagnostics.GetForResource(file).Length);

        diagnostics.Publish(srcB, file, [new Diagnostic("SEC01", DiagnosticSeverity.Error, "Critical", file)]);
        Assert.Equal(DiagnosticService.DefaultMaxDiagnosticsPerResource + 1, diagnostics.All.CurrentValue.Length);

        diagnostics.ClearOwner(ownerA);
        var remaining = Assert.Single(diagnostics.All.CurrentValue);
        Assert.Equal(ownerB, remaining.SourceId.Owner);
    }
}
