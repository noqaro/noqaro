using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Extensibility.Modules;
using Noqaro.Workbench.Shell;
using R3;
using Xunit;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class MemoryLeakCanaryTests
{
    private static void ForceFullGc()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsAlive<T>(WeakReference<T> weak) where T : class =>
        weak.TryGetTarget(out _);

    [Fact]
    public async Task OpenDocument_AndLiveDocument_AreCollectedAfterLastViewLeaseReleases()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fsRegistry = new FileSystemRegistry();
        var memFs = new MemoryFileSystemAsync();
        await memFs.CreateDirectoryAsync("/work", ct);
        await memFs.WriteAllTextAsync("/work/large.txt", new string('A', 64 * 1024), ct);
        fsRegistry.Register(ResourceScheme.File, memFs);

        using var storage = new ResourceStorage(fsRegistry, NullLogger<ResourceStorage>.Instance);
        using var watcher = new ResourceWatcher(fsRegistry);

        var owner = new ExtensionId("canary.ext");
        var builder = new ExtensionBuilder(owner);
        builder.AddDocument<CanaryDocument, CanaryFormat, string>("text", new DocumentOptions
        {
            DisplayName = new LocalizationKey("canary-doc")
        });

        var extServices = new ServiceCollection();
        builder.CopyServicesTo(extServices);
        using var sp = extServices.BuildServiceProvider();
        using var contributions = new ContributionRegistry(sp);
        var hostSets = ContributionRegistration.ConfigureAndBuildHostSets(
            new ServiceCollection(),
            [],
            typeof(MemoryLeakCanaryTests).Assembly,
            "noqaro");
        contributions.MountAll(hostSets);

        var docModel = builder.RegisteredDocuments[0];
        var modelId = docModel.Id;
        var modelName = new ScopedLocalizationKey(owner, docModel.DisplayName);
        var docItem = new DocumentContributionItem(
            new RegisteredDocumentModel(modelId, modelName, ContributionOrigin.Extension(owner), docModel.Adapter.CanCreateNew),
            typeof(CanaryDocument),
            typeof(CanaryFormat),
            typeof(string),
            docModel.Adapter,
            _ => new OpenDocumentFactory(docModel.Adapter, sp, storage, modelName));
        contributions.Mount(owner, ExtensionContributionSet.Empty(owner) with { Documents = [docItem] });

        await using var documentService = new DocumentService(
            fsRegistry,
            storage,
            watcher,
            NullLogger<DocumentService>.Instance,
            contributions: contributions);

        var (weakOpenDoc, weakLiveDoc) = RunOpenMutateAndReleaseIsolated(documentService, modelId, owner, ct);

        ForceFullGc();

        Assert.False(IsAlive(weakOpenDoc), "Closed OpenDocument leaked in memory after last view lease was released.");
        Assert.False(IsAlive(weakLiveDoc), "Closed IDocument buffer leaked in memory after document closure.");
        Assert.Empty(documentService.OpenDocuments.CurrentValue);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<OpenDocument> WeakOpenDoc, WeakReference<IDocument> WeakLiveDoc) RunOpenMutateAndReleaseIsolated(
        DocumentService documentService,
        DocumentModelId modelId,
        ExtensionId owner,
        CancellationToken ct) =>
        Task.Run(() => OpenMutateAndReleaseLeaseIsolatedAsync(documentService, modelId, owner, ct), ct)
            .GetAwaiter()
            .GetResult();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference<OpenDocument> WeakOpenDoc, WeakReference<IDocument> WeakLiveDoc)> OpenMutateAndReleaseLeaseIsolatedAsync(
        DocumentService documentService,
        DocumentModelId modelId,
        ExtensionId owner,
        CancellationToken ct)
    {
        var openRes = await documentService.OpenAsync<CanaryDocument>(ResourceUri.File("/work/large.txt"), ct);
        var openedId = Assert.IsType<DocumentOpened<CanaryDocument>>(openRes.Value).Id;

        var leaseRes = await documentService.TryReserveViewAsync(
            openedId,
            new EditorId("canary.ext/editor"),
            new ScopedLocalizationKey(owner, "editor"),
            modelId,
            supportsConcurrentEditors: true);
        var granted = Assert.IsType<ViewLeaseGranted>(leaseRes.Value);
        await granted.Lease.CommitAsync();

        ((CanaryDocument)granted.Document).Mutate("edited payload");
        var weakOpen = new WeakReference<OpenDocument>(granted.Lease.OpenDocument);
        var weakLive = new WeakReference<IDocument>(granted.Document);

        await granted.Lease.DisposeAsync();
        return (weakOpen, weakLive);
    }

    [Fact]
    public async Task ViewSlot_SeversControlDataContext_AndCollectsViewModelEvenIfControlRemainsReferenced()
    {
        var retainedControl = new Border();
        var weakVm = await MountAndDisposeViewSlotIsolatedAsync(retainedControl);

        ForceFullGc();

        Assert.Null(retainedControl.DataContext);
        Assert.False(weakVm.TryGetTarget(out _), "ViewModel leaked through retained Avalonia Control.DataContext after ViewSlot.DisposeAsync().");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference<CanarySessionViewModel>> MountAndDisposeViewSlotIsolatedAsync(Control retainedControl)
    {
        var vm = new CanarySessionViewModel(new byte[256 * 1024]);
        var activation = new ViewActivation(
            vm,
            () =>
            {
                retainedControl.DataContext = vm;
                return retainedControl;
            });

        using var cts = new CancellationTokenSource();
        var slot = new ViewSlot(
            activation,
            ownedCts: null,
            closedToken: cts.Token,
            ui: ImmediateUiDispatcher.Instance,
            onViewChanged: _ => { },
            slotId: "canary-slot");

        Assert.Same(vm, retainedControl.DataContext);
        var weakVm = new WeakReference<CanarySessionViewModel>(vm);

        await slot.DisposeAsync();
        return weakVm;
    }

    [Fact]
    public void Lifetime_DisposedChildrenAndSubscriptions_DoNotAccumulateOnLongLivedParent()
    {
        using var appLifetime = new LifetimeDefinition();
        using var stream = new Subject<int>();

        var weakPayloads = CreateAndDisposeTransientChildrenIsolated(appLifetime.Lifetime, stream);

        ForceFullGc();

        foreach (var weak in weakPayloads)
            Assert.False(weak.TryGetTarget(out _), "Disposed child lifetime retained transient closure payload on long-lived parent Lifetime.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<byte[]>[] CreateAndDisposeTransientChildrenIsolated(Lifetime parent, Observable<int> stream)
    {
        var canaries = new WeakReference<byte[]>[64];
        for (var i = 0; i < canaries.Length; i++)
        {
            var payload = new byte[32 * 1024];
            canaries[i] = new WeakReference<byte[]>(payload);

            var child = parent.CreateChild();
            stream.Subscribe(_ => GC.KeepAlive(payload)).AttachTo(child.Lifetime);
            child.Lifetime.OnTermination(() => GC.KeepAlive(payload));
            child.Dispose();
        }

        return canaries;
    }

    [Fact]
    public void RingBuffer_EvictedAndClearedElements_ReleaseManagedReferences()
    {
        var ring = new RingBuffer<byte[]>(capacity: 4);
        var (evictedWeak, retainedWeak) = PopulateAndOverflowRingIsolated(ring);

        ForceFullGc();
        Assert.False(IsAlive(evictedWeak), "Evicted RingBuffer slot still holds reference to overwritten item.");
        Assert.True(IsAlive(retainedWeak));

        ring.Clear();
        ForceFullGc();
        Assert.False(IsAlive(retainedWeak), "Cleared RingBuffer still holds reference to cleared item.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference<byte[]> Evicted, WeakReference<byte[]> Retained) PopulateAndOverflowRingIsolated(RingBuffer<byte[]> ring)
    {
        var first = new byte[16 * 1024];
        ring.Add(first);
        for (var i = 0; i < 3; i++)
            ring.Add(new byte[1024]);

        var fifth = new byte[16 * 1024];
        ring.Add(fifth);

        return (new WeakReference<byte[]>(first), new WeakReference<byte[]>(fifth));
    }

    private sealed class CanarySessionViewModel(byte[] buffer) : IDisposable
    {
        public byte[]? Buffer { get; private set; } = buffer;
        public void Dispose() => Buffer = null;
    }

    private sealed class CanaryFormat : IDocumentFormat<string>
    {
        public async Task<DocumentReadResult<string>> ReadAsync(ResourceUri resource, Stream input, CancellationToken cancellationToken = default)
        {
            using var reader = new StreamReader(input, leaveOpen: true);
            return new DocumentRead<string>(await reader.ReadToEndAsync(cancellationToken));
        }

        public async Task WriteAsync(string content, ResourceUri destination, Stream output, CancellationToken cancellationToken = default)
        {
            await using var writer = new StreamWriter(output, leaveOpen: true);
            await writer.WriteAsync(content.AsMemory(), cancellationToken);
        }
    }

    private sealed class CanaryDocument(IDocumentContext<string> context) : IDocument<string>
    {
        private readonly ReactiveProperty<ContentVersion> _version = new(ContentVersion.Next());
        private readonly ReactiveProperty<bool> _flag = new(false);
        private string _text = context.InitialContent;

        public ReadOnlyReactiveProperty<ContentVersion> Version => _version;
        public ReadOnlyReactiveProperty<bool> CanUndo => _flag;
        public ReadOnlyReactiveProperty<bool> CanRedo => _flag;

        public void Mutate(string next)
        {
            _text = next;
            _version.Value = ContentVersion.Next();
        }

        public string ExportContent() => _text;

        public ValueTask DisposeAsync()
        {
            _flag.Dispose();
            _version.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
